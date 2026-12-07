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
    /// acts, the state is saved.
    /// <list type="bullet">
    /// <item>Decoy events are handled at once on the watcher's thread: an oplock holds the reader, so it is
    /// frozen first and identified afterwards (thawed again if the decision says it may go on). Identifying a
    /// padded 1 GB program can take longer than the hold.</item>
    /// <item>Guarded-file and process events go through two queues, guarded files first. Their process is
    /// snapshotted when the event arrives, so a reader that exits at once is still identified.</item>
    /// </list>
    /// No file is hashed while <c>_gate</c> is held.
    /// </summary>
    public sealed class FabxEngine : IDisposable
    {
        private const int FreezeRank = 4;
        private const int MaxRemembered = 4096;
        private static readonly int OwnPid = Process.GetCurrentProcess().Id;
        private static readonly TimeSpan WatcherErrorInterval = TimeSpan.FromMinutes(1);
        private static readonly TimeSpan SameStartTolerance = TimeSpan.FromSeconds(1);

        private readonly FabxConfig _config;
        private readonly StateStore _store;
        private readonly IEngineActions _actions;
        private readonly EngineOptions _options;
        private readonly DecisionEngine _decisions;
        private readonly FabxState _state;
        private readonly object _gate = new();
        // Per process (PID + start time): strongest of LogOnly(1) / AlertOnly(2) / Freeze(4) already acted on.
        private readonly Dictionary<(int Pid, DateTime Start), int> _acted = new();
        private readonly Dictionary<(int Pid, DateTime Start), ProcessIdentity> _identities = new();
        private readonly HashSet<(int Pid, DateTime Start)> _quarantined = new();
        private readonly HashSet<(int Pid, DateTime Start)> _frozen = new();
        private readonly BlockingCollection<QueuedEvent> _fileQueue = new();
        private readonly BlockingCollection<QueuedEvent> _processQueue = new();
        private readonly CancellationTokenSource _stop = new();
        private readonly Dictionary<string, string> _decoys = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DecoySignal> _decoySignals = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<OplockGuard> _guards = new();
        private GuardedFiles _guarded = new();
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

        /// <summary>Starts the watchers and the oplock guards on the decoys FABX created. Needs administrator rights.</summary>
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
            _guarded = ResolveGuarded(_config, _options.Profiles, _decoys);
            foreach (var path in _decoys.Keys) _decoySignals[path] = new DecoySignal();

            _worker = new Thread(Work) { IsBackground = true, Name = "FABX engine" };
            _worker.Start();

            _processes = new ProcessStartWatcher(_options.ProcessSessionName);
            _processes.ProcessStarted += e =>
            {
                Tree.Started(e.Pid, e.ParentPid, e.StartedUtc);
                Enqueue(_processQueue, new QueuedEvent(new ProcessStarted(e.Pid, e.ReceivedUtc, e.ParentPid), null));
            };
            _processes.ProcessStopped += e => { Tree.Stopped(e.Pid); Forget(e.Pid); };
            _processes.Error += OnWatcherError;

            _files = new FileOpenWatcher(_options.FileSessionName);
            _files.SetWatched(_decoys.Keys.Concat(_guarded.Paths), _guarded.Folders);
            _files.FileOpened += OnFileOpened;
            _files.Error += OnWatcherError;

            // Each watcher on its own: if one cannot start (ETW session limit...), the others still protect.
            var processesStarted = TryStart(_processes.Start, "el vigilante de procesos (capa 3)");
            var filesStarted = TryStart(_files.Start, "el vigilante de archivos (capas 1 y 2)");
            if (!processesStarted && !filesStarted)
                throw new InvalidOperationException("No arrancó ningún vigilante de FABX: revisa el historial.");

            // Creating the decoys is Plan 3: guard the ones FABX already created. Without the file watcher
            // nobody would identify the reader, so the oplocks would only delay it.
            var hold = TimeSpan.FromMilliseconds(_config.HoldTimeoutMs);
            foreach (var path in filesStarted ? _decoys.Keys.Where(File.Exists) : Enumerable.Empty<string>())
            {
                var guard = new OplockGuard(path, hold, OnDecoyBreak);
                _guards.Add(guard);
                guard.Arm();
            }

            ReportStartupProblems();
        }

        private bool TryStart(Action start, string what)
        {
            try
            {
                start();
                return true;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                SafeAlert(new EngineAlert(Verdict.AlertOnly, $"no arrancó {what}: {e.Message}", null, null, DateTime.UtcNow));
                return false;
            }
        }

        /// <summary>Decides on one event and acts. <paramref name="who"/> null: the engine identifies the process itself.</summary>
        public void Handle(SecurityEvent e, ProcessIdentity? who) => Handle(e, who, null);

        /// <param name="snapshot">What was read about the process when the event arrived, used if it has exited since.</param>
        internal void Handle(SecurityEvent e, ProcessIdentity? who, ProcessSnapshot? snapshot)
        {
            if (e.Pid == OwnPid) return;
            var preFrozen = false;
            var gone = false;
            var identity = who;
            if (identity is null)
            {
                var live = ProcessIdentity.Peek(e.Pid);
                if (live is not null && live.StartTimeUtc <= e.TimeUtc)
                {
                    lock (_gate)
                        if (_acted.TryGetValue((live.Pid, live.StartTimeUtc), out var done) && done >= FreezeRank) return;
                    if (e is DecoyOpened && ShouldFreezeBeforeIdentifying(live)) preFrozen = SafeFreeze(new[] { live.Pid });
                    identity = Identify(live, e.TimeUtc);
                    if (identity is null && preFrozen) { SafeResume(live.Pid); preFrozen = false; }
                    snapshot = live;
                }
                if (identity is null && snapshot is not null && snapshot.StartTimeUtc <= e.TimeUtc && e is not ProcessStarted)
                {
                    // The reader already exited (cmd /c copy...): identify it from its image file.
                    identity = IdentifyFromImage(snapshot);
                    gone = true;
                }
                if (identity is null)
                {
                    ReportUnidentified(e);
                    return;
                }
            }

            var isStart = e is ProcessStarted;
            var parentQuarantined = isStart && ProcessRules.IsScriptHost(_config, identity) && IsParentQuarantined(identity);
            var parentFrozen = isStart && IsParentFrozen(identity);

            lock (_gate)
            {
                var key = (identity.Pid, identity.StartTimeUtc);
                _acted.TryGetValue(key, out var done);
                if (done >= FreezeRank)
                {
                    if (preFrozen) SafeResume(identity.Pid);   // frozen meanwhile by another event: undo our extra suspend
                    return;
                }

                var decision = _decisions.Decide(e, identity, _state, DateTime.UtcNow, parentQuarantined);
                if (parentFrozen && !IsNeverFreeze(identity))
                    decision = new Decision(Verdict.Freeze, "hijo de un proceso congelado");
                if (gone) decision = AfterExit(decision);

                if (decision.Verdict == Verdict.Ignore)
                {
                    if (preFrozen) SafeResume(identity.Pid);
                    return;
                }
                if (decision.Verdict == Verdict.QuarantineNetwork)
                {
                    if (preFrozen) SafeResume(identity.Pid);
                    if (_quarantined.Contains(key)) return;
                    Quarantine(e, decision, identity);
                    return;
                }

                // One action and one alert per process and level: a burst of 50 decoy opens is one freeze.
                var rank = RankOf(decision.Verdict);
                if (done >= rank)
                {
                    if (preFrozen) SafeResume(identity.Pid);
                    return;
                }
                if (_acted.Count > MaxRemembered) _acted.Clear();
                _acted[key] = rank;
                if (rank == FreezeRank) Freeze(e, decision, identity, preFrozen);
                else
                {
                    if (preFrozen) SafeResume(identity.Pid);
                    SafeAlert(new EngineAlert(decision.Verdict, decision.Reason, identity, ResourceOf(e), DateTime.UtcNow));
                }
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
                    var created = state.Inventory.FirstOrDefault(i => i is not null && string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));
                    var hash = ProcessIdentity.Sha256Of(path);
                    if (created is not null && hash.Length > 0 && string.Equals(created.Sha256, hash, StringComparison.OrdinalIgnoreCase))
                        decoys[path] = decoy.Label;
                    else realFiles.Add(path);
                }
            }
            return (decoys, realFiles);
        }

        internal static GuardedFiles ResolveGuarded(FabxConfig config, IReadOnlyList<UserProfile> profiles, IReadOnlyDictionary<string, string> decoys) =>
            GuardedFiles.Resolve(config, profiles, decoys);

        /// <summary>Tells the user when the configuration or the saved state could not be used.</summary>
        internal void ReportStartupProblems()
        {
            if (_options.ConfigError is { } config)
                SafeAlert(new EngineAlert(Verdict.AlertOnly, $"Problema con la configuración; se usa la mínima segura (sin cebos): {config}", null, null, DateTime.UtcNow));
            if (_store.LastLoadError is { } state)
                SafeAlert(new EngineAlert(Verdict.AlertOnly, state, null, null, DateTime.UtcNow));
        }

        /// <summary>Idempotent. Frozen processes stay frozen; events still queued are dropped.</summary>
        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
            }
            _stop.Cancel();
            foreach (var guard in _guards) guard.Dispose();
            _files?.Dispose();
            _processes?.Dispose();
            _worker?.Join(TimeSpan.FromSeconds(2));
            lock (_gate) Save();
        }

        // ---- events ----------------------------------------------------------------------

        private void OnFileOpened(FileOpenEvent e)
        {
            if (_decoys.TryGetValue(e.Path, out var label))
            {
                try { Handle(new DecoyOpened(e.Pid, e.ReceivedUtc, e.Path, label), null, null); }
                finally { Signal(e.Path); }
                return;
            }
            var spec = _guarded.Match(e.Path);
            if (spec is not null)
                Enqueue(_fileQueue, new QueuedEvent(new GuardedFileOpened(e.Pid, e.ReceivedUtc, e.Path, spec), ProcessIdentity.Peek(e.Pid)));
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

        private void Enqueue(BlockingCollection<QueuedEvent> queue, QueuedEvent item)
        {
            if (_stop.IsCancellationRequested) return;
            try { queue.Add(item); }
            catch (InvalidOperationException) { /* stopping */ }
        }

        private void Work()
        {
            // TakeFromAny tries the queues in order: guarded files before process starts.
            var queues = new[] { _fileQueue, _processQueue };
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    BlockingCollection<QueuedEvent>.TakeFromAny(queues, out var item, _stop.Token);
                    Handle(item.Event, null, item.Snapshot);
                }
                catch (OperationCanceledException) { break; }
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

        private void ReportUnidentified(SecurityEvent e)
        {
            // Gone before anything could be read, or its PID now belongs to a newer process.
            switch (e)
            {
                case DecoyOpened d:
                    SafeAlert(new EngineAlert(Verdict.AlertOnly, $"un proceso ya terminado (PID {e.Pid}) abrió un cebo: {d.Label}", null, d.Path, DateTime.UtcNow));
                    break;
                case GuardedFileOpened g:
                    SafeAlert(new EngineAlert(Verdict.LogOnly, $"un proceso ya terminado (PID {e.Pid}) abrió: {g.Spec.Label}", null, g.Path, DateTime.UtcNow));
                    break;
            }
        }

        // ---- identity (never under _gate: hashing a big file takes time) -----------------

        private ProcessIdentity? Identify(ProcessSnapshot live, DateTime eventTimeUtc)
        {
            lock (_gate)
                if (_identities.TryGetValue((live.Pid, live.StartTimeUtc), out var known)) return known;
            var identity = ProcessIdentity.Capture(live.Pid, notStartedAfterUtc: eventTimeUtc);
            if (identity is null) return null;
            Remember(identity);
            return identity;
        }

        private ProcessIdentity IdentifyFromImage(ProcessSnapshot snapshot)
        {
            lock (_gate)
                if (_identities.TryGetValue((snapshot.Pid, snapshot.StartTimeUtc), out var known)) return known;
            var identity = ProcessIdentity.FromImage(snapshot);
            Remember(identity);
            return identity;
        }

        private void Remember(ProcessIdentity identity)
        {
            lock (_gate)
            {
                if (_identities.Count > MaxRemembered) _identities.Clear();
                _identities[(identity.Pid, identity.StartTimeUtc)] = identity;
            }
        }

        private void Forget(int pid)
        {
            lock (_gate)
            {
                foreach (var key in _identities.Keys.Where(k => k.Pid == pid).ToList()) _identities.Remove(key);
                foreach (var key in _acted.Keys.Where(k => k.Pid == pid).ToList()) _acted.Remove(key);
                _quarantined.RemoveWhere(k => k.Pid == pid);
                _frozen.RemoveWhere(k => k.Pid == pid);
            }
        }

        private bool IsParentQuarantined(ProcessIdentity who)
        {
            var parent = ProcessIdentity.Peek(who.ParentPid);
            if (parent is null || parent.StartTimeUtc > who.StartTimeUtc) return false;   // gone, or the PID was reused
            bool inQuarantine;
            lock (_gate) inQuarantine = _quarantined.Contains((parent.Pid, parent.StartTimeUtc));
            var identity = Identify(parent, who.StartTimeUtc);
            if (identity is null) return inQuarantine;
            lock (_gate)
            {
                // Given internet since: its shells are no longer suspect.
                if (Approvals.IsApproved(_state, ApprovalKind.Network, identity, null)) return false;
                // After a restart the in-memory set is empty: fall back to the saved hashes.
                return inQuarantine || (identity.Sha256.Length > 0 && _state.QuarantinedNetwork.Contains(identity.Sha256, StringComparer.OrdinalIgnoreCase));
            }
        }

        private bool IsParentFrozen(ProcessIdentity who)
        {
            var parent = ProcessIdentity.Peek(who.ParentPid);
            if (parent is null || parent.StartTimeUtc > who.StartTimeUtc) return false;
            lock (_gate) return _frozen.Contains((parent.Pid, parent.StartTimeUtc));
        }

        // A NeverFreeze name in a folder only administrators can write to is not frozen, even before its
        // signature is checked: freezing a Windows service host for the time a check takes is not harmless.
        private bool ShouldFreezeBeforeIdentifying(ProcessSnapshot live) => !IsNeverFreezeImage(live.ImagePath);

        private bool IsNeverFreeze(ProcessIdentity who) =>
            _config.NeverFreeze.Any(m => ProcessRules.Matches(m, who)) || IsNeverFreezeImage(who.ImagePath);

        private bool IsNeverFreezeImage(string imagePath)
        {
            if (string.IsNullOrEmpty(imagePath) || !PathRules.IsProtectedWindowsPath(imagePath)) return false;
            string exe;
            try { exe = Path.GetFileName(imagePath); }
            catch (ArgumentException) { return false; }
            return _config.NeverFreeze.Any(m => string.Equals(m.ExeName, exe, StringComparison.OrdinalIgnoreCase));
        }

        // ---- actions (called under _gate) ------------------------------------------------

        private void Freeze(SecurityEvent e, Decision decision, ProcessIdentity who, bool preFrozen)
        {
            var now = DateTime.UtcNow;
            var key = (who.Pid, who.StartTimeUtc);
            var culpritFrozen = preFrozen || _frozen.Contains(key) || SafeFreeze(new[] { who.Pid });
            if (!culpritFrozen)
            {
                // Refused (explorer, a critical process) or gone: its children are left alone too.
                SafeAlert(new EngineAlert(decision.Verdict, decision.Reason + " (no se pudo congelar)", who, ResourceOf(e), now));
                return;
            }
            _frozen.Add(key);
            AddPending(who.Pid, who.StartTimeUtc, who.ImagePath, decision.Reason, now);

            if (!Tree.TryGetParent(who.Pid, out _)) Tree.Started(who.Pid, who.ParentPid, who.StartTimeUtc);
            foreach (var pid in Tree.Descendants(who.Pid))
            {
                // Only the process the tree saw start: a child that exited may have left its PID to another.
                if (!Tree.TryGetStart(pid, out var treeStart) || ProcessIdentity.Peek(pid) is not { } child) continue;
                if ((child.StartTimeUtc - treeStart).Duration() > SameStartTolerance) continue;
                if (IsNeverFreezeImage(child.ImagePath) || _frozen.Contains((pid, child.StartTimeUtc))) continue;
                if (!SafeFreeze(new[] { pid })) continue;
                _frozen.Add((pid, child.StartTimeUtc));
                _acted[(pid, child.StartTimeUtc)] = FreezeRank;
                AddPending(pid, child.StartTimeUtc, child.ImagePath, $"hijo del proceso {who.Pid}: {decision.Reason}", now);
            }
            Save();
            SafeAlert(new EngineAlert(decision.Verdict, decision.Reason, who, ResourceOf(e), now));

            // An unsigned program run as administrator also stays without internet (§5.4), even if the
            // user later trusts it to run.
            if (decision.Verdict == Verdict.FreezeAndWarnAdmin && PathRules.IsUserWritable(who.ImagePath)
                && !Approvals.IsApproved(_state, ApprovalKind.Network, who, null) && !_quarantined.Contains(key))
                Quarantine(e, new Decision(Verdict.QuarantineNetwork, "y además sin internet hasta que lo apruebes"), who);
        }

        private void Quarantine(SecurityEvent e, Decision decision, ProcessIdentity who)
        {
            _quarantined.Add((who.Pid, who.StartTimeUtc));
            if (who.Sha256.Length > 0 && !_state.QuarantinedNetwork.Contains(who.Sha256, StringComparer.OrdinalIgnoreCase))
            {
                _state.QuarantinedNetwork.Add(who.Sha256);
                Save();
            }
            try { _actions.QuarantineNetwork(who); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
            SafeAlert(new EngineAlert(Verdict.QuarantineNetwork, decision.Reason, who, ResourceOf(e), DateTime.UtcNow));
        }

        private void AddPending(int pid, DateTime start, string imagePath, string reason, DateTime now) =>
            _state.Pending.Add(new PendingFreeze { Pid = pid, StartTimeUtc = start, ImagePath = imagePath, Reason = reason, FrozenUtc = now });

        private bool SafeFreeze(IReadOnlyList<int> pids)
        {
            try { return _actions.Freeze(pids); }
            catch (Exception e) when (e is not OutOfMemoryException) { return false; }
        }

        private void SafeResume(int pid)
        {
            try { _actions.Resume(pid); }
            catch (Exception e) when (e is not OutOfMemoryException) { }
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

        // A process that already exited cannot be frozen or cut off: what would have been done is reported.
        private static Decision AfterExit(Decision d) => d.Verdict switch
        {
            Verdict.Freeze or Verdict.FreezeAndWarnAdmin => new Decision(Verdict.AlertOnly, d.Reason + " (el proceso ya había terminado; no se pudo congelar)"),
            Verdict.QuarantineNetwork => new Decision(Verdict.Ignore, d.Reason),
            _ => d,
        };

        private static int RankOf(Verdict v) => v switch
        {
            Verdict.LogOnly => 1,
            Verdict.AlertOnly => 2,
            Verdict.Freeze or Verdict.FreezeAndWarnAdmin => FreezeRank,
            _ => 0,
        };

        private static string? ResourceOf(SecurityEvent e) => e switch
        {
            DecoyOpened d => d.Path,
            GuardedFileOpened g => g.Path,
            _ => null,
        };

        private sealed record QueuedEvent(SecurityEvent Event, ProcessSnapshot? Snapshot);

        private sealed class DecoySignal
        {
            public long LastHandledTicks;
        }
    }
}
