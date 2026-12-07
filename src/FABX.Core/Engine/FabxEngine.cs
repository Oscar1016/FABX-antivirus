using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Fabx.Core.Config;
using Fabx.Core.Identity;
using Fabx.Core.Oplocks;
using Fabx.Core.Processes;
using Fabx.Core.Rules;
using Fabx.Core.State;
using Fabx.Core.Watching;

namespace Fabx.Core.Engine
{
    /// <param name="FileSessionName">ETW session for file opens (tests use their own).</param>
    /// <param name="ProcessSessionName">ETW session for process starts and ends.</param>
    /// <param name="Profiles">The user profiles whose paths are protected.</param>
    /// <param name="ConfigError">What went wrong loading the configuration, reported at start.</param>
    public sealed record EngineOptions(string FileSessionName, string ProcessSessionName, IReadOnlyList<UserProfile> Profiles, string? ConfigError = null);

    /// <summary>
    /// Joins everything: watchers report, <see cref="DecisionEngine"/> decides, <see cref="IEngineActions"/>
    /// acts, the state is saved. Decoy events are handled at once on the watcher's thread (an oplock is
    /// holding the reader, every millisecond counts); guarded-file and process events go through a queue.
    /// </summary>
    public sealed class FabxEngine : IDisposable
    {
        private const int FreezeRank = 4;
        private const int MaxRemembered = 4096;
        private static readonly int OwnPid = Process.GetCurrentProcess().Id;
        private static readonly TimeSpan WatcherErrorInterval = TimeSpan.FromMinutes(1);

        private readonly FabxConfig _config;
        private readonly StateStore _store;
        private readonly IEngineActions _actions;
        private readonly EngineOptions _options;
        private readonly DecisionEngine _decisions;
        private readonly FabxState _state;
        private readonly object _gate = new();
        private readonly Dictionary<(int Pid, DateTime Start), int> _acted = new();
        private readonly Dictionary<(int Pid, DateTime Start), ProcessIdentity> _identities = new();
        private readonly HashSet<(int Pid, DateTime Start)> _quarantined = new();
        private readonly BlockingCollection<SecurityEvent> _queue = new();
        private readonly Dictionary<string, string> _decoys = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, GuardedFileSpec> _guarded = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DecoySignal> _decoySignals = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<OplockGuard> _guards = new();
        private ProcessStartWatcher? _processes;
        private FileOpenWatcher? _files;
        private Thread? _worker;
        private bool _started;
        private bool _disposed;
        private DateTime _lastWatcherError = DateTime.MinValue;

        public FabxEngine(FabxConfig config, StateStore store, IEngineActions actions, EngineOptions options)
        {
            _config = config;
            _store = store;
            _actions = actions;
            _options = options;
            _state = store.Load();
            _decisions = new DecisionEngine(config, OwnPid);
        }

        internal ProcessTree Tree { get; } = new();

        internal FabxState CurrentState => _state;

        /// <summary>Starts the watchers and the oplock guards on the decoys that exist. Needs administrator rights.</summary>
        public void Start()
        {
            lock (_gate)
            {
                if (_started || _disposed) return;
                _started = true;
            }

            List<string> realFiles;
            lock (_gate)
            {
                var resolved = ResolveDecoys(_config, _options.Profiles, _state);
                foreach (var pair in resolved.Decoys) _decoys[pair.Key] = pair.Value;
                realFiles = resolved.RealFiles;
            }
            foreach (var path in realFiles)
                SafeAlert(new EngineAlert(Verdict.LogOnly, $"hay un archivo real donde iría un cebo; no se vigila como cebo: {path}", null, path, DateTime.UtcNow));
            foreach (var spec in _config.GuardedFiles)
                foreach (var path in PathPattern.ExpandForAll(spec.Path, _options.Profiles))
                    if (!_decoys.ContainsKey(path)) _guarded[path] = spec;
            foreach (var path in _decoys.Keys) _decoySignals[path] = new DecoySignal();

            _worker = new Thread(Work) { IsBackground = true, Name = "FABX engine" };
            _worker.Start();

            _processes = new ProcessStartWatcher(_options.ProcessSessionName);
            _processes.ProcessStarted += e =>
            {
                Tree.Started(e.Pid, e.ParentPid, e.StartedUtc);
                Enqueue(new ProcessStarted(e.Pid, e.ReceivedUtc, e.ParentPid));
            };
            _processes.ProcessStopped += e => { Tree.Stopped(e.Pid); Forget(e.Pid); };
            _processes.Error += OnWatcherError;

            _files = new FileOpenWatcher(_options.FileSessionName);
            _files.SetWatched(_decoys.Keys.Concat(_guarded.Keys));
            _files.FileOpened += OnFileOpened;
            _files.Error += OnWatcherError;

            _processes.Start();
            _files.Start();

            // Creating the decoys is Plan 3: guard the ones that are already there.
            var hold = TimeSpan.FromMilliseconds(_config.HoldTimeoutMs);
            foreach (var path in _decoys.Keys.Where(File.Exists))
            {
                var guard = new OplockGuard(path, hold, OnDecoyBreak);
                _guards.Add(guard);
                guard.Arm();
            }

            ReportStartupProblems();
        }

        /// <summary>Decides on one event and acts. <paramref name="who"/> null: the engine identifies the process itself.</summary>
        public void Handle(SecurityEvent e, ProcessIdentity? who)
        {
            if (e.Pid == OwnPid) return;
            var identity = who ?? Identify(e);
            if (identity is null)
            {
                // The process ended, or its PID now belongs to a newer process: nothing to freeze.
                if (e is not ProcessStarted)
                    SafeAlert(new EngineAlert(Verdict.LogOnly, $"proceso ya terminado (PID {e.Pid}) abrió: {ResourceOf(e)}", null, ResourceOf(e), DateTime.UtcNow));
                return;
            }

            lock (_gate)
            {
                var key = (identity.Pid, identity.StartTimeUtc);
                _acted.TryGetValue(key, out var done);
                if (done >= FreezeRank) return;

                var parentQuarantined = e is ProcessStarted && ProcessRules.IsScriptHost(_config, identity) && IsParentQuarantined(identity);
                var decision = _decisions.Decide(e, identity, _state, DateTime.UtcNow, parentQuarantined);
                if (decision.Verdict == Verdict.Ignore) return;

                // One action and one alert per process: a burst of 50 decoy opens is one freeze.
                var rank = RankOf(decision.Verdict);
                if (done >= rank) return;
                if (_acted.Count > MaxRemembered) _acted.Clear();
                _acted[key] = rank;
                Act(e, decision, identity);
            }
        }

        /// <summary>
        /// The decoy files to guard: only files FABX itself created (listed in the inventory with the same
        /// hash). A file at a decoy path that FABX did not create, or that changed since, is the user's real
        /// data (a real wallet): treating it as a decoy would freeze its own app, so it is only reported.
        /// Missing decoys are skipped (creating them is Plan 3).
        /// </summary>
        internal static (Dictionary<string, string> Decoys, List<string> RealFiles) ResolveDecoys(FabxConfig config, IReadOnlyList<UserProfile> profiles, FabxState state)
        {
            var decoys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var realFiles = new List<string>();
            foreach (var decoy in config.Decoys)
            {
                foreach (var path in PathPattern.ExpandForAll(decoy.Path, profiles))
                {
                    if (decoys.ContainsKey(path) || !File.Exists(path)) continue;
                    var created = state.Inventory.FirstOrDefault(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));
                    var hash = ProcessIdentity.Sha256Of(path);
                    if (created is not null && hash.Length > 0 && string.Equals(created.Sha256, hash, StringComparison.OrdinalIgnoreCase))
                        decoys[path] = decoy.Label;
                    else realFiles.Add(path);
                }
            }
            return (decoys, realFiles);
        }

        /// <summary>Tells the user when the configuration or the saved state could not be used.</summary>
        internal void ReportStartupProblems()
        {
            if (_options.ConfigError is { } config)
                SafeAlert(new EngineAlert(Verdict.AlertOnly, $"Problema con la configuración; se usa la mínima segura (sin cebos): {config}", null, null, DateTime.UtcNow));
            if (_store.LastLoadError is { } state)
                SafeAlert(new EngineAlert(Verdict.AlertOnly, state, null, null, DateTime.UtcNow));
        }

        /// <summary>Idempotent. Frozen processes stay frozen.</summary>
        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
            }
            foreach (var guard in _guards) guard.Dispose();
            _files?.Dispose();
            _processes?.Dispose();
            _queue.CompleteAdding();
            _worker?.Join(TimeSpan.FromSeconds(2));
            lock (_gate) Save();
        }

        // ---- events ----------------------------------------------------------------------

        private void OnFileOpened(FileOpenEvent e)
        {
            if (_decoys.TryGetValue(e.Path, out var label))
            {
                try { Handle(new DecoyOpened(e.Pid, e.ReceivedUtc, e.Path, label), null); }
                finally { Signal(e.Path); }
            }
            else if (_guarded.TryGetValue(e.Path, out var spec))
            {
                Enqueue(new GuardedFileOpened(e.Pid, e.ReceivedUtc, e.Path, spec));
            }
        }

        // The oplock holds whoever opened the decoy until this returns: wait until that open was handled
        // (and the reader frozen), or until the hold time runs out.
        private Task OnDecoyBreak(string path, CancellationToken cancel)
        {
            if (!_decoySignals.TryGetValue(path, out var signal)) return Task.CompletedTask;
            var breakAt = DateTime.UtcNow.Ticks;
            var wait = Math.Max(100, _config.HoldTimeoutMs - 100);
            var deadline = Environment.TickCount + wait;
            lock (signal)
            {
                while (signal.LastHandledTicks < breakAt && !cancel.IsCancellationRequested)
                {
                    var remaining = deadline - Environment.TickCount;
                    if (remaining <= 0) break;
                    Monitor.Wait(signal, Math.Min(remaining, 50));
                }
            }
            return Task.CompletedTask;
        }

        private void Signal(string path)
        {
            if (!_decoySignals.TryGetValue(path, out var signal)) return;
            lock (signal)
            {
                signal.LastHandledTicks = DateTime.UtcNow.Ticks;
                Monitor.PulseAll(signal);
            }
        }

        private void Enqueue(SecurityEvent e)
        {
            try { _queue.Add(e); }
            catch (InvalidOperationException) { /* stopping */ }
        }

        private void Work()
        {
            foreach (var e in _queue.GetConsumingEnumerable())
            {
                try { Handle(e, null); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { OnWatcherError(ex); }
            }
        }

        private void OnWatcherError(Exception e)
        {
            lock (_gate)
            {
                // A stopped ETW session fails every 20 ms: one line a minute is enough.
                if (DateTime.UtcNow - _lastWatcherError < WatcherErrorInterval) return;
                _lastWatcherError = DateTime.UtcNow;
            }
            SafeAlert(new EngineAlert(Verdict.LogOnly, $"error en un vigilante: {e.GetType().Name}: {e.Message}", null, null, DateTime.UtcNow));
        }

        // ---- identity --------------------------------------------------------------------

        private ProcessIdentity? Identify(SecurityEvent e)
        {
            var start = ProcessIdentity.StartTimeOf(e.Pid);
            if (start is null || start > e.TimeUtc) return null;
            lock (_gate)
                if (_identities.TryGetValue((e.Pid, start.Value), out var known)) return known;

            var identity = ProcessIdentity.Capture(e.Pid, notStartedAfterUtc: e.TimeUtc);
            if (identity is null) return null;
            lock (_gate)
            {
                if (_identities.Count > MaxRemembered) _identities.Clear();
                _identities[(identity.Pid, identity.StartTimeUtc)] = identity;
            }
            return identity;
        }

        private void Forget(int pid)
        {
            lock (_gate)
            {
                foreach (var key in _identities.Keys.Where(k => k.Pid == pid).ToList()) _identities.Remove(key);
                foreach (var key in _acted.Keys.Where(k => k.Pid == pid).ToList()) _acted.Remove(key);
                _quarantined.RemoveWhere(k => k.Pid == pid);
            }
        }

        private bool IsParentQuarantined(ProcessIdentity who)
        {
            var parentStart = ProcessIdentity.StartTimeOf(who.ParentPid);
            if (parentStart is null || parentStart > who.StartTimeUtc) return false;   // gone, or the PID was reused
            if (_quarantined.Contains((who.ParentPid, parentStart.Value))) return true;
            // After a restart the set is empty: fall back to the saved hashes.
            var parent = ProcessIdentity.Capture(who.ParentPid, notStartedAfterUtc: who.StartTimeUtc);
            return parent is not null && parent.Sha256.Length > 0
                && _state.QuarantinedNetwork.Contains(parent.Sha256, StringComparer.OrdinalIgnoreCase);
        }

        // ---- actions (called under _gate) ------------------------------------------------

        private void Act(SecurityEvent e, Decision decision, ProcessIdentity who)
        {
            var now = DateTime.UtcNow;
            var resource = ResourceOf(e);
            switch (decision.Verdict)
            {
                case Verdict.Freeze:
                case Verdict.FreezeAndWarnAdmin:
                {
                    if (!Tree.TryGetParent(who.Pid, out _)) Tree.Started(who.Pid, who.ParentPid, who.StartTimeUtc);
                    var pids = new List<int> { who.Pid };
                    pids.AddRange(Tree.Descendants(who.Pid));
                    var frozen = SafeFreeze(pids);
                    foreach (var pid in pids.Skip(1))
                        if (ProcessIdentity.StartTimeOf(pid) is { } start) _acted[(pid, start)] = FreezeRank;
                    if (frozen)
                    {
                        foreach (var pid in pids)
                        {
                            var isCulprit = pid == who.Pid;
                            _state.Pending.Add(new PendingFreeze
                            {
                                Pid = pid,
                                StartTimeUtc = isCulprit ? who.StartTimeUtc : ProcessIdentity.StartTimeOf(pid) ?? default,
                                ImagePath = isCulprit ? who.ImagePath : ProcessIdentity.ImagePathOf(pid) ?? "",
                                Reason = isCulprit ? decision.Reason : $"hijo del proceso {who.Pid}: {decision.Reason}",
                                FrozenUtc = now,
                            });
                        }
                        Save();
                    }
                    SafeAlert(new EngineAlert(decision.Verdict, frozen ? decision.Reason : decision.Reason + " (no se pudo congelar)", who, resource, now));
                    break;
                }
                case Verdict.QuarantineNetwork:
                    _quarantined.Add((who.Pid, who.StartTimeUtc));
                    if (who.Sha256.Length > 0 && !_state.QuarantinedNetwork.Contains(who.Sha256, StringComparer.OrdinalIgnoreCase))
                    {
                        _state.QuarantinedNetwork.Add(who.Sha256);
                        Save();
                    }
                    try { _actions.QuarantineNetwork(who); }
                    catch (Exception ex) when (ex is not OutOfMemoryException) { }
                    SafeAlert(new EngineAlert(decision.Verdict, decision.Reason, who, resource, now));
                    break;
                default:
                    SafeAlert(new EngineAlert(decision.Verdict, decision.Reason, who, resource, now));
                    break;
            }
        }

        private bool SafeFreeze(IReadOnlyList<int> pids)
        {
            try { return _actions.Freeze(pids); }
            catch (Exception e) when (e is not OutOfMemoryException) { return false; }
        }

        private void SafeAlert(EngineAlert alert)
        {
            try { _actions.Alert(alert); }
            catch (Exception e) when (e is not OutOfMemoryException) { }
        }

        private void Save()
        {
            try { _store.Save(_state); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                SafeAlert(new EngineAlert(Verdict.LogOnly, $"no se pudo guardar el estado: {e.Message}", null, null, DateTime.UtcNow));
            }
        }

        private static int RankOf(Verdict v) => v switch
        {
            Verdict.LogOnly => 1,
            Verdict.AlertOnly => 2,
            Verdict.QuarantineNetwork => 3,
            Verdict.Freeze or Verdict.FreezeAndWarnAdmin => FreezeRank,
            _ => 0,
        };

        private static string? ResourceOf(SecurityEvent e) => e switch
        {
            DecoyOpened d => d.Path,
            GuardedFileOpened g => g.Path,
            _ => null,
        };

        private sealed class DecoySignal
        {
            public long LastHandledTicks;
        }
    }
}
