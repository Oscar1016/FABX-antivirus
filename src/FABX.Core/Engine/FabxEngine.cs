using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Fabx.Core.Config;
using Fabx.Core.Decoys;
using Fabx.Core.Identity;
using Fabx.Core.Oplocks;
using Fabx.Core.Processes;
using Fabx.Core.Quarantine;
using Fabx.Core.Rules;
using Fabx.Core.State;
using Fabx.Core.Watching;

namespace Fabx.Core.Engine
{
    /// <param name="FileSessionName">ETW session for file opens (tests use their own).</param>
    /// <param name="ProcessSessionName">ETW session for process starts and ends.</param>
    /// <param name="Profiles">The user profiles whose paths are protected.</param>
    /// <param name="ConfigError">What went wrong loading the configuration, reported at start.</param>
    /// <param name="OnlyDescendantsOf">
    /// Tests only: act on nothing but the programs this process started (directly or through others), never on
    /// the process itself. A test's FABX watches the whole machine, and must not touch the user's own programs.
    /// </param>
    /// <param name="IsOwnProgram">True for FABX's own programs in its protected folder: their start is never frozen.</param>
    public sealed record EngineOptions(string FileSessionName, string ProcessSessionName, IReadOnlyList<UserProfile> Profiles, string? ConfigError = null,
        int? OnlyDescendantsOf = null, Func<string, bool>? IsOwnProgram = null);

    /// <summary>What became of "Permitir internet".</summary>
    public enum AllowOutcome
    {
        Done,
        /// <summary>No such notice, or the approval was refused (nothing was saved).</summary>
        Failed,
        /// <summary>The approval is saved, but a firewall rule could not be removed now: the self-check removes it later.</summary>
        RuleLeft,
        /// <summary>The notice is no longer the path the user was shown: nothing was approved.</summary>
        Changed,
    }

    /// <summary>What became of a decision on a group of frozen programs.</summary>
    public enum GroupOutcome
    {
        Done,
        /// <summary>No such group (already decided, or never there).</summary>
        NotFound,
        /// <summary>The group's subject is no longer the program the user was shown (or is gone): nothing was decided.</summary>
        Changed,
    }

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
    /// No program image is hashed while <c>_gate</c> is held; a decoy (1 MiB at most) only when it changed since FABX last saw it.
    /// </summary>
    public sealed class FabxEngine : IDisposable
    {
        private const int FreezeRank = 4;
        private const int MaxRemembered = 4096;
        private static readonly int OwnPid = Process.GetCurrentProcess().Id;
        private static readonly TimeSpan WatcherErrorInterval = TimeSpan.FromMinutes(1);
        private static readonly TimeSpan SameStartTolerance = Fabx.Core.Freezing.ProcessFreezer.SameStartTolerance;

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
        // The path each quarantined process was started from: its rule stays while it runs, even if the file goes.
        private readonly Dictionary<(int Pid, DateTime Start), string> _quarantinedImages = new();
        private readonly HashSet<(int Pid, DateTime Start)> _frozen = new();
        private readonly BlockingCollection<QueuedEvent> _fileQueue = new();
        private readonly BlockingCollection<QueuedEvent> _processQueue = new();
        private readonly CancellationTokenSource _stop = new();
        // Replaced whole, never changed in place: the ETW and oplock threads read it without the lock.
        private volatile IReadOnlyDictionary<string, PlantedDecoy> _decoys = new Dictionary<string, PlantedDecoy>(StringComparer.OrdinalIgnoreCase);
        // One per held file (decoys and real files): the oplock break waits until the open was handled.
        private readonly ConcurrentDictionary<string, DecoySignal> _holdSignals = new(StringComparer.OrdinalIgnoreCase);
        private volatile RealFileGuards? _realGuards;
        private Timer? _realGuardsTimer;
        private readonly HashSet<int> _ownerPids = new();
        private readonly Dictionary<int, DateTime> _notOwners = new();   // under the _ownerPids lock
        private readonly Dictionary<string, OplockGuard> _guards = new(StringComparer.OrdinalIgnoreCase);
        private volatile GuardedFiles _guarded = new();
        private bool _filesStarted;
        private volatile ProcessStartWatcher? _processes;
        private volatile FileOpenWatcher? _files;
        private readonly object _selfCheckGate = new();
        private Timer? _selfCheckTimer;
        private Thread? _worker;
        private bool _started;
        private bool _disposed;
        private DateTime _lastWatcherError = DateTime.MinValue;
        // Grows with every change the tray shows. Own monitor, never held together with _gate while waiting.
        private readonly object _changed = new();
        private long _version;
        private const int MaxRecentAlerts = 50;
        private const int MaxNotices = 500;
        private readonly object _recentGate = new();
        private readonly List<AlertView> _recent = new();
        private long _alertSeq;
        /// <summary>Made when the engine is built: the tray sees a new value after a service restart (alert numbers start again).</summary>
        private readonly string _engineId = Guid.NewGuid().ToString("N");

        public FabxEngine(FabxConfig config, StateStore store, IEngineActions actions, EngineOptions options)
        {
            _config = config;
            _store = store;
            _actions = actions;
            _options = options;
            _state = store.Load();
            _decisions = new DecisionEngine(config, OwnPid, options.IsOwnProgram);
            // State files from before the tray have approvals without an id: they get one now, and it is saved.
            var missing = false;
            foreach (var approval in _state.Approvals.Where(a => string.IsNullOrEmpty(a.Id)))
            {
                approval.Id = Approvals.NewId();
                missing = true;
            }
            if (missing) Save();
        }

        internal ProcessTree Tree { get; } = new();

        internal FabxState CurrentState => _state;

        /// <summary>
        /// The pendings of an earlier run: one whose PID is no longer the same process (start time within a second)
        /// is dropped; the others are remembered as frozen, so a new event does not freeze them a second time.
        /// </summary>
        internal void RecoverPending()
        {
            lock (_gate)
            {
                var removed = _state.Pending.RemoveAll(p =>
                    ProcessIdentity.StartTimeOf(p.Pid) is not { } live || (live - p.StartTimeUtc).Duration() > SameStartTolerance);
                foreach (var p in _state.Pending)
                {
                    _frozen.Add((p.Pid, p.StartTimeUtc));
                    _acted[(p.Pid, p.StartTimeUtc)] = FreezeRank;
                }
                if (removed > 0)
                {
                    Save();
                    Bump();
                }
            }
        }

        /// <summary>The decoys being watched now (FABX created them and they are intact).</summary>
        internal IReadOnlyCollection<string> DecoyPaths => _decoys.Keys.ToList();

        /// <summary>Starts the watchers and the oplock guards on the decoys FABX created. Needs administrator rights.</summary>
        public void Start()
        {
            lock (_gate)
            {
                if (_started || _disposed) return;
                _started = true;
            }

            RecoverPending();
            PrepareDecoys();
            _guarded = ResolveGuarded(_config, _options.Profiles, _decoys.Keys);
            BumpIfCountsChanged();

            _worker = new Thread(Work) { IsBackground = true, Name = "FABX engine" };
            _worker.Start();

            var processes = _processes = NewProcessWatcher();
            var files = _files = NewFileWatcher();

            // Each watcher on its own: if one cannot start (ETW session limit...), the others still protect.
            var processesStarted = TryStart(processes.Start, ProcessWatcherName);
            var filesStarted = TryStart(files.Start, FileWatcherName);
            if (!processesStarted && !filesStarted)
                throw new InvalidOperationException("No arrancó ningún vigilante de FABX: revisa el historial.");

            // Without the file watcher nobody would identify the reader, so the oplocks would only delay it.
            lock (_gate) _filesStarted = filesStarted;
            if (filesStarted)
            {
                GuardDecoys();
                UpdateRealGuards();
            }

            ReportStartupProblems();

            var interval = TimeSpan.FromMinutes(_config.SelfCheckMinutes);
            lock (_gate)
                if (!_disposed) _selfCheckTimer = new Timer(_ => SelfCheck(), null, interval, interval);
        }

        private const string ProcessWatcherName = "el vigilante de procesos (capa 3)";
        private const string FileWatcherName = "el vigilante de archivos (capas 1 y 2)";

        private ProcessStartWatcher NewProcessWatcher()
        {
            var watcher = new ProcessStartWatcher(_options.ProcessSessionName);
            watcher.ProcessStarted += e =>
            {
                Tree.Started(e.Pid, e.ParentPid, e.StartedUtc);
                OnOwnerMaybeStarted(e.Pid, e.ImageFileName);
                Enqueue(_processQueue, new QueuedEvent(new ProcessStarted(e.Pid, e.ReceivedUtc, e.ParentPid), null));
            };
            watcher.ProcessStopped += e =>
            {
                Tree.Stopped(e.Pid);
                Forget(e.Pid);
                OnOwnerMaybeStopped(e.Pid);
            };
            watcher.Error += OnWatcherError;
            return watcher;
        }

        private FileOpenWatcher NewFileWatcher()
        {
            var watcher = new FileOpenWatcher(_options.FileSessionName);
            watcher.SetWatched(_decoys.Keys.Concat(_guarded.Paths), _guarded.Folders);
            watcher.FileOpened += OnFileOpened;
            watcher.Error += OnWatcherError;
            return watcher;
        }

        // ---- real files held while their application is closed ----------------------------

        private static readonly TimeSpan OwnerExitDelay = TimeSpan.FromSeconds(5);

        /// <summary>Holds the real files whose application is closed (only with <see cref="FabxConfig.HoldRealFiles"/> and the file watcher running).</summary>
        private void UpdateRealGuards()
        {
            if (!_config.HoldRealFiles) return;
            RealFileGuards guards;
            var created = false;
            lock (_gate)
            {
                if (_disposed || !_filesStarted) return;
                if (_realGuards is null)
                {
                    _realGuards = new RealFileGuards(TimeSpan.FromMilliseconds(_config.HoldTimeoutMs), OnHeldFileBreak);
                    _realGuardsTimer = new Timer(_ => UpdateRealGuardsSafely(), null, Timeout.Infinite, Timeout.Infinite);
                    created = true;
                }
                guards = _realGuards;
            }
            if (created)
            {
                // Owners already running when FABX starts: their exit must hold the files again too.
                foreach (var p in System.Diagnostics.Process.GetProcesses())
                {
                    try { if (OwnerSpecs(p.ProcessName + ".exe").Count > 0) lock (_ownerPids) _ownerPids.Add(p.Id); }
                    catch (InvalidOperationException) { }
                    finally { p.Dispose(); }
                }
            }
            Dictionary<int, DateTime> notOwners;
            lock (_ownerPids) notOwners = new Dictionary<int, DateTime>(_notOwners);
            guards.Update(_guarded.Exact, notOwners);
        }

        private void UpdateRealGuardsSafely()
        {
            try { UpdateRealGuards(); }
            catch (Exception e) when (e is not OutOfMemoryException) { OnWatcherError(e); }
        }

        /// <summary>The specs whose application has this exe name.</summary>
        private List<GuardedFileSpec> OwnerSpecs(string exe) =>
            _guarded.Exact.Values.Distinct().Where(s => s.Owners.Any(o => string.Equals(o.ExeName, exe, StringComparison.OrdinalIgnoreCase))).ToList();

        // On the ETW thread, before identifying anything: the application must find its files free at once.
        private void OnOwnerMaybeStarted(int pid, string imageFileName)
        {
            if (_realGuards is not { } guards || string.IsNullOrEmpty(imageFileName)) return;
            var specs = OwnerSpecs(Path.GetFileName(imageFileName));
            if (specs.Count == 0) return;
            lock (_ownerPids) _ownerPids.Add(pid);
            foreach (var spec in specs) guards.Disarm(spec);
        }

        /// <summary>
        /// A program with an owner's exe name that is not that owner (an unsigned chrome.exe): it no longer counts as
        /// the application running, so the files it freed when it started are held again, before it is let go
        /// (a new program from a user folder is held while it is identified).
        /// </summary>
        private void NoteImpostor(ProcessIdentity who)
        {
            if (_realGuards is null || who.ImagePath.Length == 0) return;
            var specs = OwnerSpecs(ExeNameOf(who.ImagePath));
            if (specs.Count == 0 || specs.Any(s => ProcessRules.IsOwner(s, who))) return;
            lock (_ownerPids)
            {
                _ownerPids.Remove(who.Pid);
                if (_notOwners.Count > MaxRemembered) _notOwners.Clear();
                _notOwners[who.Pid] = who.StartTimeUtc;
            }
            UpdateRealGuardsSafely();
        }

        // A few seconds after an owner closes, its files are held again (one update for a burst of exits).
        private void OnOwnerMaybeStopped(int pid)
        {
            bool wasOwner;
            lock (_ownerPids)
            {
                _notOwners.Remove(pid);
                wasOwner = _ownerPids.Remove(pid);
            }
            if (!wasOwner) return;
            lock (_gate) _realGuardsTimer?.Change(OwnerExitDelay, Timeout.InfiniteTimeSpan);
        }

        /// <summary>
        /// Every <see cref="FabxConfig.SelfCheckMinutes"/> after <see cref="Start"/>: retires the decoys of real
        /// applications that appeared, plants missing decoys, picks up new guarded files (a new Chrome profile),
        /// re-arms the oplocks, restarts a watcher whose ETW session stopped, cleans up the actions (orphan
        /// firewall rules) and saves. Never runs twice at once; its errors go to the history.
        /// Without <see cref="Start"/> it leaves oplocks and watchers alone.
        /// </summary>
        internal void SelfCheck()
        {
            if (!Monitor.TryEnter(_selfCheckGate)) return;
            try
            {
                bool started;
                lock (_gate)
                {
                    if (_disposed) return;
                    started = _started;
                }

                RetireRealAppRoots();

                PlantReport report;
                lock (_gate) report = DecoyPlanter.Plant(_config, _options.Profiles, _state, DateTime.UtcNow);
                LoadDecoys();   // real files at decoy paths were reported at start; not again every few minutes
                foreach (var path in report.Created)
                    SafeAlert(new EngineAlert(Verdict.LogOnly, $"cebo creado: {(_decoys.TryGetValue(path, out var p) ? p.Spec.Label : path)}", null, path, DateTime.UtcNow));
                _guarded = ResolveGuarded(_config, _options.Profiles, _decoys.Keys);
                _files?.SetWatched(_decoys.Keys.Concat(_guarded.Paths), _guarded.Folders);
                BumpIfCountsChanged();

                if (started)
                {
                    RestartDeadWatchers();
                    RefreshGuards();
                    UpdateRealGuards();
                }

                try { ApplySelfCheck(_actions.SelfCheck(RunningQuarantinedImages())); }
                catch (Exception e) when (e is not OutOfMemoryException) { }
                try { RetryPendingUnblocks(); }
                catch (Exception e) when (e is not OutOfMemoryException) { }
                lock (_gate) Save();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                SafeAlert(new EngineAlert(Verdict.LogOnly, $"error en la autocomprobación: {e.GetType().Name}: {e.Message}", null, null, DateTime.UtcNow));
            }
            finally { Monitor.Exit(_selfCheckGate); }
        }

        /// <summary>FABX's decoy folders where the real application has appeared: their decoys go, the application's files stay.</summary>
        private void RetireRealAppRoots()
        {
            IReadOnlyList<string> roots;
            HashSet<string> orphans;
            lock (_gate)
            {
                roots = DecoyPlanter.RealAppRoots(_config, _options.Profiles, _state);
                orphans = DecoyPlanter.OrphanItems(_config, _options.Profiles, _state);
            }
            if (roots.Count == 0 && orphans.Count == 0) return;
            foreach (var planted in _decoys.Values.Where(d => d.Root is not null && roots.Contains(d.Root, StringComparer.OrdinalIgnoreCase)).ToList())
                RetireDecoyAt(planted.Path);
            // What is left there (a decoy deleted by hand, one that was in use) leaves the inventory too,
            // and what was left before because it was in use is tried again.
            lock (_gate)
            {
                DecoyPlanter.Retire(_state, i => orphans.Contains(i.Path) || roots.Any(r => DecoyPlanter.IsSameOrUnderFolder(i.Path, r)));
                Save();
            }
        }

        /// <summary>Oplocks on the decoys there are now: new ones held, retired ones and deleted ones let go.</summary>
        private void RefreshGuards()
        {
            bool filesStarted;
            lock (_gate)
            {
                foreach (var pair in _guards.ToList())
                {
                    if (_decoys.ContainsKey(pair.Key) && pair.Value.State is not (OplockGuardState.Gone or OplockGuardState.Disposed)) continue;
                    pair.Value.Dispose();
                    _guards.Remove(pair.Key);
                }
                filesStarted = _filesStarted;
            }
            if (filesStarted) GuardDecoys();
        }

        /// <summary>A watcher whose ETW session stopped (or never started) is replaced by a new one with the same session.</summary>
        private void RestartDeadWatchers()
        {
            if (_processes is { IsAlive: false } deadProcesses)
            {
                // The old one first: disposing it stops the session by name, which would be the new one's.
                deadProcesses.Dispose();
                var fresh = NewProcessWatcher();
                if (TryStart(fresh.Start, ProcessWatcherName))
                    SafeAlert(new EngineAlert(Verdict.LogOnly, "reiniciado " + ProcessWatcherName, null, null, DateTime.UtcNow));
                _processes = fresh;
            }
            if (_files is { IsAlive: false } deadFiles)
            {
                deadFiles.Dispose();
                var fresh = NewFileWatcher();
                var ok = TryStart(fresh.Start, FileWatcherName);
                _files = fresh;
                if (ok)
                {
                    lock (_gate) _filesStarted = true;
                    GuardDecoys();
                    SafeAlert(new EngineAlert(Verdict.LogOnly, "reiniciado " + FileWatcherName, null, null, DateTime.UtcNow));
                }
            }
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
            if (e.Pid == OwnPid || !InScope(e.Pid)) return;
            if (e is DecoyOpened { Spec: null } opened && _decoys.TryGetValue(opened.Path, out var planted))
                e = opened with { Spec = planted.Spec };
            // The real application already put its own files in the decoy's folder (one whose signer FABX
            // does not know, like a portable wallet): it is the one opening it, so the decoy goes, nobody freezes.
            if (e is DecoyOpened opening && RealAppTookOver(opening.Path))
            {
                RetireDecoyAt(opening.Path);
                return;
            }
            var preFrozen = false;
            var gone = false;
            var identity = who;
            // The real application of a decoy is starting: its decoys go before it can use them.
            if (who is not null && e is ProcessStarted) RetireForRealApp(who.ImagePath);
            if (identity is null)
            {
                var live = ProcessIdentity.Peek(e.Pid);
                if (live is not null && e is ProcessStarted && live.StartTimeUtc <= e.TimeUtc) RetireForRealApp(live.ImagePath);
                if (live is not null && live.StartTimeUtc <= e.TimeUtc)
                {
                    lock (_gate)
                        if (_acted.TryGetValue((live.Pid, live.StartTimeUtc), out var done) && done >= FreezeRank) return;
                    if (ShouldHoldWhileIdentifying(e, live)) preFrozen = SafeFreeze(new[] { live.Pid });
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
            var isBrowser = isStart && ProcessRules.IsBrowser(_config, identity);
            // How a browser was launched, and by whom, decides whether it is driven to steal cookies.
            if (isBrowser && e is ProcessStarted browserStart)
                e = browserStart with
                {
                    CommandLine = browserStart.CommandLine ?? ProcessIdentity.CommandLineOf(identity.Pid),
                    Parent = browserStart.Parent ?? IdentifyParent(identity),
                };
            if (isStart) NoteImpostor(identity);
            var parentQuarantined = isStart && (isBrowser || ProcessRules.IsScriptHost(_config, identity)) && IsParentQuarantined(identity);
            var parentFrozen = isStart && IsParentFrozen(identity);
            // The program without internet that started it: the alert names it, and its other shells join the same group.
            var quarantinedParent = parentQuarantined ? IdentifyParent(identity) : null;

            var (quarantine, quarantineHeld, retire, disarm) = DecideAndAct(e, identity, preFrozen, gone, parentQuarantined, parentFrozen, quarantinedParent);
            // The owner itself is reading its file: it is open now, so its files are no longer held.
            if (disarm is not null) _realGuards?.Disarm(disarm);
            // Slow actions run outside the lock: creating a firewall rule takes a while, and decoy readers wait on it.
            if (quarantine is not null) ApplyQuarantine(e, quarantine, identity, quarantineHeld);
            if (retire is not null) RetireDecoyAt(retire);
        }

        /// <returns>A network quarantine to apply, a decoy path to retire, and real files to let go of, once the lock is released.</returns>
        private (Decision? Quarantine, bool QuarantineHeld, string? Retire, GuardedFileSpec? Disarm) DecideAndAct(SecurityEvent e, ProcessIdentity identity, bool preFrozen, bool gone, bool parentQuarantined, bool parentFrozen, ProcessIdentity? quarantinedParent)
        {
            lock (_gate)
            {
                var key = (identity.Pid, identity.StartTimeUtc);
                _acted.TryGetValue(key, out var done);
                if (done >= FreezeRank)
                {
                    if (preFrozen) SafeResume(identity.Pid);   // frozen meanwhile by another event: undo our extra suspend
                    return (null, false, null, null);
                }

                var decision = _decisions.Decide(e, identity, _state, DateTime.UtcNow, parentQuarantined);
                PendingFreeze? joined = null;
                if (parentFrozen && !IsNeverFreeze(identity))
                {
                    decision = new Decision(Verdict.Freeze, "hijo de un proceso congelado");
                    joined = PendingOf(identity.ParentPid);
                }
                if (gone) decision = AfterExit(decision);
                // Every decoy the real application opens is retired, even when its alert is not repeated.
                var retire = decision.RetireDecoy && e is DecoyOpened opened ? opened.Path : null;
                var disarm = decision.Verdict == Verdict.Ignore && e is GuardedFileOpened g && ProcessRules.IsOwner(g.Spec, identity) ? g.Spec : null;

                if (decision.Verdict == Verdict.Ignore)
                {
                    if (preFrozen) SafeResume(identity.Pid);
                    if (e is ProcessStarted) RememberGood(identity.ImagePath);
                    return (null, false, retire, disarm);
                }
                if (decision.Verdict == Verdict.QuarantineNetwork)
                {
                    // Held since it was seen: it stays held until its rule exists (ApplyQuarantine thaws it).
                    if (MarkQuarantined(identity)) return (decision, preFrozen, retire, disarm);
                    if (preFrozen) SafeResume(identity.Pid);
                    return (null, false, retire, disarm);
                }

                // One action and one alert per process and level: a burst of 50 decoy opens is one freeze.
                var rank = RankOf(decision.Verdict);
                if (done >= rank)
                {
                    if (preFrozen) SafeResume(identity.Pid);
                    return (null, false, retire, disarm);
                }
                if (_acted.Count > MaxRemembered) _acted.Clear();
                _acted[key] = rank;
                if (rank == FreezeRank)
                    return (Freeze(e, decision, identity, preFrozen, joined, quarantinedParent) ? new Decision(Verdict.QuarantineNetwork, "y además sin internet hasta que lo apruebes") : null, false, retire, disarm);
                if (preFrozen) SafeResume(identity.Pid);
                SafeAlert(new EngineAlert(decision.Verdict, decision.Reason, identity, ResourceOf(e), DateTime.UtcNow));
                return (null, false, retire, disarm);
            }
        }

        /// <summary>
        /// The decoy files to guard: only files FABX itself created (listed in the inventory with the same
        /// hash). A file at a decoy path that FABX did not create, or that changed since, is the user's real
        /// data (a real wallet): treating it as a decoy would freeze its own app, so it is only reported.
        /// Missing decoys are skipped.
        /// </summary>
        internal static (Dictionary<string, DecoySpec> Decoys, List<string> RealFiles) ResolveDecoys(FabxConfig config, IReadOnlyList<UserProfile> profiles, FabxState state)
        {
            var decoys = new Dictionary<string, DecoySpec>(StringComparer.OrdinalIgnoreCase);
            var realFiles = new List<string>();
            // Left over in a folder the real application took over: being retired, never a decoy again.
            var orphans = DecoyPlanter.OrphanItems(config, profiles, state);
            foreach (var decoy in config.Decoys)
            {
                foreach (var path in PathPattern.ExpandForAll(decoy.Path, profiles))
                {
                    if (decoys.ContainsKey(path) || orphans.Contains(path) || !File.Exists(path)) continue;
                    if (DecoyPlanter.IsIntactDecoy(state, path)) decoys[path] = decoy;
                    else realFiles.Add(path);
                }
            }
            return (decoys, realFiles);
        }

        internal static GuardedFiles ResolveGuarded(FabxConfig config, IReadOnlyList<UserProfile> profiles, IEnumerable<string> decoyPaths) =>
            GuardedFiles.Resolve(config, profiles, decoyPaths);

        /// <summary>
        /// Creates the missing decoys (golden rule, <see cref="DecoyPlanter"/>), saves the inventory and starts
        /// treating every intact decoy as one. Called by <see cref="Start"/> before the watchers.
        /// </summary>
        internal void PrepareDecoys()
        {
            PlantReport report;
            lock (_gate)
            {
                report = DecoyPlanter.Plant(_config, _options.Profiles, _state, DateTime.UtcNow);
                if (report.Created.Count > 0) Save();
            }
            SafeAlert(new EngineAlert(Verdict.LogOnly, PlantSummary(report), null, null, DateTime.UtcNow));
            foreach (var path in LoadDecoys())
                SafeAlert(new EngineAlert(Verdict.LogOnly, $"hay un archivo real donde iría un cebo; no se vigila como cebo: {path}", null, path, DateTime.UtcNow));
        }

        internal static string PlantSummary(PlantReport report)
        {
            var text = $"cebos: {report.Created.Count} creados, {report.Skipped.Count} omitidos";
            if (report.Skipped.Count == 0) return text;
            return text + " (" + string.Join("; ", report.Skipped.GroupBy(s => s.Reason).Select(g => $"{g.Key}: {g.Count()}")) + ")";
        }

        /// <summary>Resolves the intact decoys and where their real application would live; returns the real files found at decoy paths.</summary>
        private List<string> LoadDecoys()
        {
            // All under the lock, published too: a decoy retired meanwhile must not come back from a stale map.
            lock (_gate) return LoadDecoysLocked();
        }

        private List<string> LoadDecoysLocked()
        {
            var resolved = ResolveDecoys(_config, _options.Profiles, _state);
            var planted = new Dictionary<string, PlantedDecoy>(StringComparer.OrdinalIgnoreCase);
            // Per profile: Ana's Exodus starting retires Ana's decoy, not Bea's.
            foreach (var profile in _options.Profiles)
            {
                foreach (var spec in _config.Decoys)
                {
                    foreach (var path in PathPattern.Expand(spec.Path, profile).Where(resolved.Decoys.ContainsKey))
                    {
                        if (planted.ContainsKey(path)) continue;
                        var folder = Path.GetDirectoryName(path) ?? "";
                        var root = spec.Root.Length == 0 || spec.Root.IndexOf('*') >= 0 ? null
                            : PathPattern.Expand(spec.Root, profile).FirstOrDefault(r => DecoyPlanter.IsSameOrUnderFolder(folder, r));
                        var prefixes = spec.RealAppMarkers.Where(m => m.IndexOf('*') < 0).SelectMany(m => PathPattern.Expand(m, profile)).ToList();
                        if (root is not null) prefixes.Add(root);
                        planted[path] = new PlantedDecoy(path, spec, root, prefixes);
                    }
                }
            }
            foreach (var path in planted.Keys) _holdSignals.GetOrAdd(path, _ => new DecoySignal());
            _decoys = planted;
            return resolved.RealFiles;
        }

        /// <summary>Holds every decoy with an oplock, so a reader waits until it is identified and frozen.</summary>
        private void GuardDecoys()
        {
            var hold = TimeSpan.FromMilliseconds(_config.HoldTimeoutMs);
            var toArm = new List<OplockGuard>();
            lock (_gate)
            {
                if (_disposed) return;
                foreach (var path in _decoys.Keys)
                {
                    if (_guards.ContainsKey(path) || !File.Exists(path)) continue;
                    var guard = new OplockGuard(path, hold, OnHeldFileBreak);
                    _guards[path] = guard;
                    toArm.Add(guard);
                }
            }
            foreach (var guard in toArm) guard.Arm();
        }

        private bool RealAppTookOver(string decoyPath)
        {
            if (!_decoys.TryGetValue(decoyPath, out var planted) || planted.Root is null) return false;
            lock (_gate) return DecoyPlanter.IsTakenOver(planted.Root, _state);
        }

        /// <summary>A process starting from inside a decoy's real-app folder retires that decoy first.</summary>
        private void RetireForRealApp(string imagePath)
        {
            if (string.IsNullOrEmpty(imagePath)) return;
            foreach (var planted in _decoys.Values.ToList())
                if (planted.RealAppPrefixes.Any(prefix => DecoyPlanter.IsSameOrUnderFolder(imagePath, prefix)))
                    RetireDecoyAt(planted.Path);
        }

        /// <summary>
        /// The real application appeared: stop treating the decoy as one, then delete it and FABX's folders
        /// above it (only what is still FABX's; see <see cref="DecoyPlanter.Retire"/>).
        /// </summary>
        private void RetireDecoyAt(string path, string? reason = null)
        {
            PlantedDecoy? planted;
            lock (_gate)
            {
                if (!_decoys.TryGetValue(path, out planted)) return;
                var remaining = new Dictionary<string, PlantedDecoy>(StringComparer.OrdinalIgnoreCase);
                foreach (var pair in _decoys)
                    if (!string.Equals(pair.Key, path, StringComparison.OrdinalIgnoreCase)) remaining[pair.Key] = pair.Value;
                _decoys = remaining;
                // Lets go of the decoy at once: a reader held by its oplock continues.
                if (_guards.TryGetValue(path, out var guard))
                {
                    guard.Dispose();
                    _guards.Remove(path);
                }
                // In the same lock: a self-check resolving decoys meanwhile must find it gone from the inventory.
                DecoyPlanter.Retire(_state, i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase)
                    || (i.Kind == CreatedKind.Folder && planted.Root is not null && DecoyPlanter.IsSameOrUnderFolder(i.Path, planted.Root)));
                Save();
            }
            _files?.SetWatched(_decoys.Keys.Concat(_guarded.Paths), _guarded.Folders);
            BumpIfCountsChanged();
            SafeAlert(new EngineAlert(Verdict.LogOnly, reason ?? $"apareció la aplicación real de {planted.Spec.Label}: cebo retirado", null, path, DateTime.UtcNow));
        }

        // ---- decisions on a frozen group (the tray's "Es mío" and "Cerrar y poner en cuarentena") --------

        private readonly HashSet<string> _deciding = new();   // groups being decided now, under _gate

        /// <summary>The file "Cerrar" would move (null: none), and why not when there is none.</summary>
        internal sealed record FileChoice(PendingFreeze? File, string WhyNot);

        /// <summary>
        /// The file "Cerrar" moves to the quarantine: the culprit's program for a decoy or a guarded file, the launcher
        /// for a browser driven through debugging. Never a program run as administrator, a script host's child, an
        /// interpreter (the threat is the script, not python.exe), anything outside the user's folders, nor one whose hash
        /// FABX does not have. The status view uses it too, so the button never promises a move that Close refuses.
        /// </summary>
        internal static FileChoice ChooseFile(FabxConfig config, IReadOnlyList<PendingFreeze> group)
        {
            if (group.Count == 0) return new FileChoice(null, "el grupo está vacío");
            var kind = group[0].Kind;
            MemberRole role;
            switch (kind)
            {
                case FreezeKind.Decoy:
                case FreezeKind.GuardedFile: role = MemberRole.Culprit; break;
                case FreezeKind.BrowserDebug: role = MemberRole.Launcher; break;
                default: return new FileChoice(null, "FABX no mueve archivos de este tipo de aviso");
            }
            var member = group.FirstOrDefault(p => p.Role == role);
            if (member is null)
                return new FileChoice(null, role == MemberRole.Launcher ? "no se encontró el programa que lanzó el navegador" : "no se encontró el programa que causó el aviso");
            if (member.ImagePath.Length == 0) return new FileChoice(null, "se desconoce la ruta del programa");
            if (!PathRules.IsUserWritable(member.ImagePath)) return new FileChoice(null, "el programa no está en una carpeta del usuario");
            // Strings only: ChooseFile runs under the engine's lock. The owner check reads the disk and runs outside it (ChooseFileChecked).
            if (FileQuarantine.IsProtectedByPath(member.ImagePath)) return new FileChoice(null, "el archivo está protegido por los administradores");
            // Only a validly signed interpreter (python.org, Node...): the threat is its script. A same-named file with no valid
            // signature (a stealer called cmd.exe in Downloads) is moved like any other culprit.
            if (member.SignatureState == nameof(SignatureState.Valid) && ProcessRules.IsScriptHost(config, IdentityOf(member)))
                return new FileChoice(null, "es un intérprete de scripts firmado: el peligro es el script, no el intérprete");
            if (!FileQuarantine.IsSha256Hex(member.Sha256)) return new FileChoice(null, "no se conoce la huella (SHA-256) del programa");
            return new FileChoice(member, "");
        }

        /// <summary>Whether the administrators own the file at this path (reads the disk). Tests replace it to see where it is called from.</summary>
        internal Func<string, bool> OwnerCheck { get; set; } = FileQuarantine.IsOwnedByAdmins;

        /// <summary>Tests only: the engine's lock, to check that disk access never happens while it is held.</summary>
        internal object GateForTests => _gate;

        /// <summary><see cref="ChooseFile"/> plus the owner rule of the file quarantine (disk access: never call it under <c>_gate</c>).</summary>
        private FileChoice ChooseFileChecked(FabxConfig config, IReadOnlyList<PendingFreeze> group)
        {
            var choice = ChooseFile(config, group);
            return choice.File is { } file && OwnerCheck(file.ImagePath)
                ? new FileChoice(null, "el archivo está protegido por los administradores") : choice;
        }

        internal static PendingFreeze? FileToQuarantine(FabxConfig config, IReadOnlyList<PendingFreeze> group) => ChooseFile(config, group).File;

        /// <summary>Whether the pending's PID is still the process FABX froze (same start time, within a second).</summary>
        private static bool IsSameProcess(PendingFreeze p) =>
            ProcessIdentity.StartTimeOf(p.Pid) is { } live && (live - p.StartTimeUtc).Duration() <= SameStartTolerance;

        /// <summary>Claims the group for one decision; null when there is none or another decision is running on it.</summary>
        private List<PendingFreeze>? ClaimGroup(string group)
        {
            lock (_gate)
            {
                var members = _state.Pending.Where(p => p.GroupKey == group).OrderBy(p => p.Role).ToList();
                if (members.Count == 0 || !_deciding.Add(group)) return null;
                return members;
            }
        }

        /// <summary>Removes the members that were dealt with and lets the group be decided again.</summary>
        private void FinishGroup(string group, IReadOnlyCollection<PendingFreeze> done)
        {
            lock (_gate)
            {
                foreach (var p in done) _state.Pending.Remove(p);
                foreach (var p in done)
                {
                    // A process frozen again into another group meanwhile keeps its entries.
                    if (_state.Pending.Any(o => o.Pid == p.Pid && o.StartTimeUtc == p.StartTimeUtc)) continue;
                    _frozen.Remove((p.Pid, p.StartTimeUtc));
                    _acted.Remove((p.Pid, p.StartTimeUtc));
                }
                _deciding.Remove(group);
                Save();
                Bump();
            }
        }

        private static string NameOf(PendingFreeze p) => Path.GetFileName(p.ImagePath) is { Length: > 0 } name ? name : $"proceso {p.Pid}";

        private static ProcessIdentity IdentityOf(PendingFreeze p) =>
            new(p.Pid, 0, p.ImagePath, p.Sha256,
                new SignatureInfo(Enum.TryParse<SignatureState>(p.SignatureState, out var state) ? state : SignatureState.Unsigned, p.Signer),
                p.StartTimeUtc);

        /// <summary>
        /// "Es mío": approves what the group did, thaws every member that is still the same process, and drops the group.
        /// A member that cannot be thawed stays pending (still frozen).
        /// </summary>
        internal GroupOutcome Release(string group) => Release(group, null);

        /// <summary>
        /// The subject of a group, exactly what the confirmation shows: the launcher of a browser driven through debugging, else the
        /// culprit. Null when the culprit's row is gone: no other member is ever taken in its place.
        /// </summary>
        internal static PendingFreeze? SubjectOf(IReadOnlyList<PendingFreeze> members)
        {
            var culprit = members.FirstOrDefault(p => p.Role == MemberRole.Culprit);
            if (culprit is null) return null;
            if (culprit.Kind == FreezeKind.BrowserDebug && members.FirstOrDefault(p => p.Role == MemberRole.Launcher) is { } launcher) return launcher;
            return culprit;
        }

        /// <summary>
        /// Same as <see cref="Release(string)"/>, but when <paramref name="expectedSubjectPath"/> is given (the program the confirmation
        /// showed) and the group's subject is not that path (case-insensitive) or is gone, nothing is decided: <see cref="GroupOutcome.Changed"/>.
        /// </summary>
        public GroupOutcome Release(string group, string? expectedSubjectPath)
        {
            var members = ClaimGroup(group);
            if (members is null) return GroupOutcome.NotFound;
            if (expectedSubjectPath != null && (SubjectOf(members) is not { } subject || !SamePath(subject.ImagePath, expectedSubjectPath)))
            {
                lock (_gate) _deciding.Remove(group);   // the claim goes back: the group can still be decided
                return GroupOutcome.Changed;
            }
            var done = new List<PendingFreeze>();
            try
            {
                var culprit = members.FirstOrDefault(p => p.Role == MemberRole.Culprit) ?? members[0];
                var notes = new List<string>();
                switch (culprit.Kind)
                {
                    case FreezeKind.Decoy:
                        if (culprit.Resource is { } decoy) RetireDecoyAt(decoy, $"el usuario dice que es suyo ({NameOf(culprit)}): cebo retirado");
                        break;
                    case FreezeKind.GuardedFile:
                        Approve(culprit, ApprovalKind.Resource, culprit.Resource);
                        break;
                    case FreezeKind.BrowserDebug:
                        if (members.FirstOrDefault(p => p.Role == MemberRole.Launcher) is { } launcher)
                            Approve(launcher, ApprovalKind.Resource, DecisionEngine.BrowserDebuggingResource);
                        else notes.Add("no había programa que lanzó el navegador: no se aprobó nada");
                        break;
                    case FreezeKind.AdminRun:
                        Approve(culprit, ApprovalKind.AdminRun, null);   // only that: it keeps its network quarantine
                        break;
                }

                var failed = 0;
                foreach (var p in members)
                {
                    if (!IsSameProcess(p)) { done.Add(p); continue; }   // a different or gone process is nothing to thaw
                    // Out of _frozen first: a child that starts from the thawed program must not join this group.
                    lock (_gate) _frozen.Remove((p.Pid, p.StartTimeUtc));
                    if (SafeResumeFully(p)) done.Add(p);
                    else if (!IsSameProcess(p)) done.Add(p);   // it ended meanwhile
                    else
                    {
                        lock (_gate) _frozen.Add((p.Pid, p.StartTimeUtc));
                        failed++;
                    }
                }
                SafeAlert(new EngineAlert(Verdict.LogOnly,
                    $"el usuario dice que es suyo: {NameOf(culprit)} reanudado ({members.Count - failed} de {members.Count} procesos)" + (notes.Count > 0 ? "; " + string.Join("; ", notes) : "")
                    + (failed > 0 ? $"; {failed} no se pudieron reanudar y siguen congelados" : ""),
                    IdentityOf(culprit), culprit.Resource, DateTime.UtcNow));

                void Approve(PendingFreeze who, ApprovalKind kind, string? resource)
                {
                    var identity = IdentityOf(who);
                    if (!Approvals.CanApprove(identity))
                    {
                        notes.Add($"no se pudo recordar la aprobación de {NameOf(who)} (sin firma válida ni huella)");
                        return;
                    }
                    lock (_gate)
                        if (!Approvals.IsApproved(_state, kind, identity, resource)) _state.Approvals.Add(Approvals.For(kind, identity, resource));
                }
            }
            finally { FinishGroup(group, done); }
            return GroupOutcome.Done;
        }

        /// <summary>
        /// "Cerrar y poner en cuarentena": ends every member that is still the same process (the culprit first), then moves
        /// the file chosen by <see cref="ChooseFile"/>, and writes the outcome to the history. A member that cannot be
        /// ended stays pending.
        /// </summary>
        public GroupOutcome Close(string group)
        {
            var members = ClaimGroup(group);
            if (members is null) return GroupOutcome.NotFound;
            var done = new List<PendingFreeze>();
            try
            {
                var culprit = members.FirstOrDefault(p => p.Role == MemberRole.Culprit) ?? members[0];
                var choice = ChooseFileChecked(_config, members);   // outside the lock: reads the file's owner
                var file = choice.File;
                var ended = new HashSet<PendingFreeze>();
                var alreadyGone = false;
                foreach (var p in members)
                {
                    if (!IsSameProcess(p)) { done.Add(p); ended.Add(p); alreadyGone |= p == file; }
                    else if (SafeKill(p) || !IsSameProcess(p)) { done.Add(p); ended.Add(p); }
                }
                string outcome;
                if (file is null) outcome = "el archivo no se movió: " + choice.WhyNot;
                else if (!ended.Contains(file)) outcome = "el archivo no se movió: no se pudo cerrar el programa";
                else
                {
                    var moved = SafeQuarantineFile(file.ImagePath, file.Sha256);
                    outcome = moved.Result switch
                    {
                        QuarantineFileResult.Moved => "movido a la cuarentena" + (alreadyGone ? " (el programa ya había terminado)" : ""),
                        QuarantineFileResult.NotUserWritable => "el archivo no se movió: no está en una carpeta del usuario",
                        QuarantineFileResult.Changed => "el archivo no se movió: ya no es el que se vio (cambió)",
                        QuarantineFileResult.NotARegularFile => "el archivo no se movió: no es un archivo normal (enlace o carpeta)",
                        QuarantineFileResult.Protected => "el archivo no se movió: protegido por los administradores",
                        QuarantineFileResult.Missing => "el archivo no se movió: ya no existe",
                        _ => "el archivo no se movió: no se pudo (sin acceso, en uso o cuarentena no disponible)",
                    };
                    if (moved.Result == QuarantineFileResult.Moved)
                        lock (_gate)
                            _state.QuarantinedFiles.Add(new QuarantinedFile { OriginalPath = file.ImagePath, Sha256 = file.Sha256, StoredAs = moved.StoredAs ?? "", TimeUtc = DateTime.UtcNow });
                }
                var left = members.Count - done.Count;
                outcome += CloseQuarantinedParent(members);
                SafeAlert(new EngineAlert(Verdict.LogOnly,
                    $"el usuario cerró {NameOf(culprit)} y su grupo ({done.Count} de {members.Count} procesos): {outcome}" + (left > 0 ? $"; {left} no se pudieron cerrar y siguen congelados" : ""),
                    IdentityOf(culprit), culprit.Resource, DateTime.UtcNow));
            }
            finally { FinishGroup(group, done); }
            return GroupOutcome.Done;
        }

        /// <summary>
        /// "Cerrar" on a group of shells a program without internet started: the program goes too, unless its PID is no longer the same
        /// process. Moves no file. Returns what to add to the history line ("" when the group has no such program).
        /// </summary>
        private string CloseQuarantinedParent(IReadOnlyList<PendingFreeze> members)
        {
            if (members.FirstOrDefault(m => m.Kind == FreezeKind.QuarantinedChild && m.HasParent) is not { } m) return "";
            var name = Path.GetFileName(m.ParentImagePath) is { Length: > 0 } n ? n : $"proceso {m.ParentPid}";
            if (ProcessIdentity.StartTimeOf(m.ParentPid) is not { } live || (live - m.ParentStartUtc).Duration() > SameStartTolerance)
                return $"; {name} ya había terminado";
            return SafeKill(m.ParentPid, m.ParentStartUtc) ? $"; {name} cerrado" : $"; no se pudo cerrar {name}";
        }

        // ---- programs without internet (the tray's "Permitir internet", "Mantener bloqueado" and "Cerrar") ------

        private const int MaxNoticePaths = 32;

        // What one status carries at most (it must fit in the pipe's 1 MiB message), the newest first kept; the rest is in the history.
        internal const int MaxStatusGroups = 100;
        internal const int MaxStatusNotices = 200;
        internal const int MaxStatusApprovals = 200;
        internal const int MaxStatusMembers = 50;
        /// <summary>Members listed across all the groups of one status (about 700 bytes each): with the other lists it stays well under the pipe's 1 MiB.</summary>
        internal const int MaxStatusTotalMembers = 600;

        /// <summary>
        /// For an administrator-run program FABX meant to cut off (a user folder, no network approval): true when its rule really applies
        /// (its notice is enforced), false when it keeps its internet (no rule, or the firewall does not apply it); null when not applicable.
        /// Under <c>_gate</c>.
        /// </summary>
        private bool? AdminBlock(PendingFreeze culprit)
        {
            if (culprit.Kind != FreezeKind.AdminRun || !PathRules.IsUserWritable(culprit.ImagePath)) return null;
            var identity = IdentityOf(culprit);
            if (Approvals.IsApproved(_state, ApprovalKind.Network, identity, null)) return null;
            return FindNotice(NoticeIdOf(identity)) is { Enforced: true };
        }

        /// <summary>Whether "Es mío" is remembered for the group's kind (the program it approves has a valid signer or a hash).</summary>
        private static bool CanRememberRelease(PendingFreeze culprit, PendingFreeze? launcher) => culprit.Kind switch
        {
            FreezeKind.GuardedFile or FreezeKind.AdminRun => Approvals.CanApprove(IdentityOf(culprit)),
            FreezeKind.BrowserDebug => launcher is not null && Approvals.CanApprove(IdentityOf(launcher)),
            _ => false,
        };

        private static readonly TimeSpan MaxWait = TimeSpan.FromDays(1);

        private static string NoticeIdOf(ProcessIdentity who) => who.Sha256.Length > 0 ? who.Sha256 : who.ImagePath.ToUpperInvariant();

        private static bool SamePath(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private NetworkNotice? FindNotice(string id) => _state.NetworkNotices.FirstOrDefault(n => SamePath(n.Id, id));

        /// <summary>Every path a notice's program was seen at (older notices only have the latest).</summary>
        private static List<string> PathsOf(NetworkNotice n) =>
            n.Paths.Concat(new[] { n.ImagePath }).Where(p => !string.IsNullOrEmpty(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        /// <summary>One notice per program: a program that starts ten times updates its notice, and keeps every path it ran from.</summary>
        /// <returns>False when the program is approved for internet by now (the user allowed it while its rule was being made):
        /// no notice is recorded and the rule just made is taken off again.</returns>
        private bool RecordNotice(ProcessIdentity who, bool enforced, string reason)
        {
            var id = NoticeIdOf(who);
            var session = SessionOf(who.Pid);
            // Past the path cap the paths that still have a firewall rule are the ones to keep (they must stay unblockable);
            // asking the firewall is slow, so only then.
            List<string>? blocked = null;
            lock (_gate)
                if (FindNotice(id) is { } known && PathsOf(known) is { } known2 && known2.Count >= MaxNoticePaths
                    && who.ImagePath.Length > 0 && !known2.Contains(who.ImagePath, StringComparer.OrdinalIgnoreCase)) blocked = new List<string>();
            if (blocked is not null) blocked = BlockedPathsNow() ?? new List<string>();
            bool approved;
            lock (_gate)
            {
                // The one place that decides: AllowNetwork saves its approval before it takes any rule off, so a rule made after
                // that is seen here, whatever path it is for.
                approved = Approvals.IsApproved(_state, ApprovalKind.Network, who, null);
                if (approved)
                {
                    _quarantined.Remove((who.Pid, who.StartTimeUtc));
                    _quarantinedImages.Remove((who.Pid, who.StartTimeUtc));
                }
                else RecordNoticeLocked(who, enforced, reason, id, session, blocked);
            }
            if (approved)
            {
                SafeUnblock(who.ImagePath);
                return false;
            }
            Bump();
            return true;
        }

        private void RecordNoticeLocked(ProcessIdentity who, bool enforced, string reason, string id, int session, List<string>? blocked)
        {
            var notice = FindNotice(id);
            var isNew = notice is null;
            notice ??= new NetworkNotice { Id = id };
            var paths = PathsOf(notice);
            if (who.ImagePath.Length > 0 && !paths.Contains(who.ImagePath, StringComparer.OrdinalIgnoreCase)) paths.Add(who.ImagePath);
            while (paths.Count > MaxNoticePaths)
            {
                // The oldest path without a rule goes first; the latest (last) never.
                var victim = paths.Take(paths.Count - 1).FirstOrDefault(p => blocked is null || !blocked.Contains(p, StringComparer.OrdinalIgnoreCase)) ?? paths[0];
                paths.Remove(victim);
            }
            notice.Paths = paths;
            notice.ImagePath = who.ImagePath;
            notice.Sha256 = who.Sha256;
            notice.Signer = who.Signature.Signer;
            notice.SignatureState = who.Signature.State.ToString();
            notice.Enforced = enforced;
            notice.Reason = reason;
            notice.TimeUtc = DateTime.UtcNow;
            notice.SessionId = session;
            if (isNew)
            {
                // Added only now, with its time set: another notice makes room, never this one. A dismissed one (the user
                // already decided) goes before an undecided one; among equals the oldest.
                _state.NetworkNotices.Add(notice);
                if (_state.NetworkNotices.Count > MaxNotices)
                    _state.NetworkNotices.Remove(_state.NetworkNotices.Where(n => !ReferenceEquals(n, notice)).OrderBy(n => n.Dismissed ? 0 : 1).ThenBy(n => n.TimeUtc).First());
            }
            Save();
        }

        private static int SessionOf(int pid) => Fabx.Core.Native.NativeMethods.ProcessIdToSessionId((uint)pid, out var session) ? (int)session : -1;

        private static string FolderOf(string imagePath)
        {
            try { return Path.GetDirectoryName(imagePath) ?? ""; }
            catch (Exception e) when (e is ArgumentException or PathTooLongException) { return ""; }
        }

        private static ProcessIdentity IdentityOf(NetworkNotice n) =>
            new(0, 0, n.ImagePath, n.Sha256,
                new SignatureInfo(Enum.TryParse<SignatureState>(n.SignatureState, out var state) ? state : SignatureState.Unsigned, n.Signer),
                DateTime.MinValue);

        /// <summary>The paths with a firewall rule; null when the firewall could not be asked ("unknown", never "no rules").</summary>
        private List<string>? BlockedPathsNow()
        {
            try { return _actions.BlockedPaths()?.ToList(); }
            catch (Exception e) when (e is not OutOfMemoryException) { return null; }
        }

        private bool SafeUnblock(string path)
        {
            try { return _actions.Unblock(path); }
            catch (Exception e) when (e is not OutOfMemoryException) { return false; }
        }

        /// <summary>
        /// "Permitir internet": approves the program (by hash, or signer and exe name when validly signed) or, with
        /// <paramref name="wholeFolder"/>, every program in its folder (only an application folder inside AppData, see
        /// <see cref="PathRules.IsFolderApprovable"/>), then takes the firewall rules off, for every path the program was seen at.
        /// False when there is no such notice, the approval was refused, or a rule could not be removed (the notice stays, so the
        /// user can try again, and the self-check takes the rule off later: see <see cref="AllowOutcome.RuleLeft"/>).
        /// </summary>
        internal bool AllowNetwork(string noticeId, bool wholeFolder) => AllowNetwork(noticeId, wholeFolder, null) == AllowOutcome.Done;

        /// <summary>
        /// Same, but when <paramref name="expectedImagePath"/> is given (what the confirmation showed) and the notice's path is not
        /// that one any more (case-insensitive), nothing is approved: <see cref="AllowOutcome.Changed"/>.
        /// </summary>
        public AllowOutcome AllowNetwork(string noticeId, bool wholeFolder, string? expectedImagePath)
        {
            string imagePath;
            List<string> paths;
            ProcessIdentity identity;
            string? folder = null;
            string approvalId;
            lock (_gate)
            {
                if (FindNotice(noticeId) is not { } notice) return AllowOutcome.Failed;
                if (expectedImagePath != null && !SamePath(notice.ImagePath, expectedImagePath)) return AllowOutcome.Changed;
                // Everything needed is copied here: the notice may change once the lock is released.
                imagePath = notice.ImagePath;
                paths = PathsOf(notice);
                identity = IdentityOf(notice);
                if (wholeFolder)
                {
                    folder = FolderOf(imagePath);
                    if (folder.Length == 0 || !PathRules.IsFolderApprovable(folder, _options.Profiles)) return AllowOutcome.Failed;
                    var folderApproval = _state.Approvals.FirstOrDefault(a => a.Kind == ApprovalKind.Network && SamePath(a.Folder, folder));
                    if (folderApproval is null)
                        _state.Approvals.Add(folderApproval = new Approval { Id = Approvals.NewId(), Kind = ApprovalKind.Network, Folder = folder, CreatedUtc = DateTime.UtcNow });
                    approvalId = folderApproval.Id ?? "";
                }
                else
                {
                    var approval = Approvals.Find(_state, ApprovalKind.Network, identity, null);
                    if (approval is null)
                    {
                        if (!Approvals.CanApprove(identity)) return AllowOutcome.Failed;
                        _state.Approvals.Add(approval = Approvals.For(ApprovalKind.Network, identity, null));
                    }
                    approvalId = approval.Id ?? "";
                }
                Save();
            }
            Bump();

            // The rules come off after the approval is saved, so a program that starts at once is not cut off again.
            var targets = new List<string>();
            if (folder is null) targets.AddRange(paths);
            else
            {
                targets.Add(imagePath);
                // If the firewall cannot be asked, the other programs of the folder cannot be found now: said below (never "done").
                if (BlockedPathsNow() is { } inFolder) targets.AddRange(inFolder.Where(p => PathRules.IsInsideFolder(p, folder)));
            }
            targets = targets.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var path in targets) SafeUnblock(path);
            var stillBlocked = BlockedPathsNow();
            // Unknown is not empty: when the firewall cannot be asked, nothing is called cleared.
            bool Cleared(string path) => stillBlocked != null && !stillBlocked.Contains(path, StringComparer.OrdinalIgnoreCase);
            bool InScope(string path) => folder is null ? paths.Contains(path, StringComparer.OrdinalIgnoreCase) : PathRules.IsInsideFolder(path, folder);

            lock (_gate)
            {
                foreach (var n in _state.NetworkNotices.ToList())
                {
                    if (folder is null && !SamePath(n.Id, noticeId)) continue;
                    var all = PathsOf(n);
                    var gone = all.Where(p => InScope(p) && Cleared(p)).ToList();
                    if (gone.Count == 0) continue;
                    var left = all.Where(p => !gone.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList();
                    if (left.Count == 0)
                    {
                        _state.NetworkNotices.Remove(n);
                        if (n.Sha256.Length > 0) _state.QuarantinedNetwork.RemoveAll(h => SamePath(h, n.Sha256));
                    }
                    else
                    {
                        n.Paths = left;
                        if (!left.Contains(n.ImagePath, StringComparer.OrdinalIgnoreCase)) n.ImagePath = left[left.Count - 1];
                    }
                }
                foreach (var key in _quarantinedImages.Where(q => InScope(q.Value) && Cleared(q.Value)).Select(q => q.Key).ToList())
                {
                    _quarantinedImages.Remove(key);
                    _quarantined.Remove(key);
                }
                // The rules that stay are exactly these paths: the self-check retries them, and nothing else.
                foreach (var path in targets.Where(p => !Cleared(p)))
                    if (!_state.PendingUnblocks.Any(u => u.ApprovalId == approvalId && SamePath(u.Path, path)))
                        _state.PendingUnblocks.Add(new PendingUnblock { ApprovalId = approvalId, Path = path });
                Save();
            }
            Bump();
            var done = stillBlocked != null && targets.All(Cleared);
            SafeAlert(new EngineAlert(Verdict.LogOnly,
                $"el usuario dio internet a {Path.GetFileName(imagePath)}" + (folder is null ? "" : $" y a todo lo que hay en {folder}")
                + (done ? "" : stillBlocked == null ? "; no se pudo consultar el firewall: la regla se quitará en la próxima comprobación" : "; no se pudo quitar alguna regla del firewall"),
                identity, null, DateTime.UtcNow));
            return done ? AllowOutcome.Done : AllowOutcome.RuleLeft;
        }

        /// <summary>
        /// The self-check's part of "Permitir internet": retries the rules that an approval meant to remove and could not (<see
        /// cref="FabxState.PendingUnblocks"/>), and nothing else. A path whose approval is gone, or that now belongs to a program nobody approved
        /// (a reused path, a new notice), stays blocked and leaves the list; a path that is done leaves it too.
        /// </summary>
        private void RetryPendingUnblocks()
        {
            List<PendingUnblock> work;
            lock (_gate) work = _state.PendingUnblocks.ToList();
            if (work.Count == 0) return;
            var attempted = new List<PendingUnblock>();
            var dropped = new List<PendingUnblock>();
            foreach (var item in work)
            {
                bool attempt;
                lock (_gate)
                {
                    attempt = _state.Approvals.Any(a => a.Id == item.ApprovalId) && !BelongsToUnapprovedProgram(item.Path);
                    if (!attempt) { _state.PendingUnblocks.Remove(item); dropped.Add(item); }   // kept blocked
                }
                if (!attempt) continue;
                SafeUnblock(item.Path);
                attempted.Add(item);
            }
            foreach (var item in dropped)
                SafeAlert(new EngineAlert(Verdict.LogOnly, $"autocomprobación: la regla de {Path.GetFileName(item.Path)} se queda; ya no corresponde a un programa aprobado", null, null, DateTime.UtcNow));
            // The firewall is asked once for the whole pass. If it cannot be asked the result is unknown: every entry stays for the next check.
            if (attempted.Count > 0 && BlockedPathsNow() is { } stillBlocked)
            {
                foreach (var item in attempted.Where(i => !stillBlocked.Contains(i.Path, StringComparer.OrdinalIgnoreCase)))
                {
                    lock (_gate)
                    {
                        _state.PendingUnblocks.Remove(item);
                        ClearPathLocked(item.Path);
                    }
                    SafeAlert(new EngineAlert(Verdict.LogOnly, $"autocomprobación: quitada la regla pendiente de {Path.GetFileName(item.Path)}", null, null, DateTime.UtcNow));
                }
            }
            lock (_gate) Save();
            Bump();
        }

        /// <summary>Under <c>_gate</c>: whether a notice, or a quarantined process, of that path belongs to a program that is not approved for internet.</summary>
        private bool BelongsToUnapprovedProgram(string path)
        {
            if (_state.NetworkNotices.Any(n => PathsOf(n).Contains(path, StringComparer.OrdinalIgnoreCase) && !Approvals.IsApproved(_state, ApprovalKind.Network, IdentityOf(n), null)))
                return true;
            foreach (var q in _quarantinedImages)
                // (A quarantined process always has its notice too, checked above; its identity is only known when FABX identified it itself.)
                if (SamePath(q.Value, path) && _identities.TryGetValue(q.Key, out var who) && !Approvals.IsApproved(_state, ApprovalKind.Network, who, null)) return true;
            return false;
        }

        /// <summary>Under <c>_gate</c>: the rule of this path is gone, so its notice (when nothing else is left of it) and its quarantine memory go too.</summary>
        private void ClearPathLocked(string path)
        {
            foreach (var n in _state.NetworkNotices.ToList())
            {
                var all = PathsOf(n);
                if (!all.Contains(path, StringComparer.OrdinalIgnoreCase)) continue;
                var left = all.Where(p => !SamePath(p, path)).ToList();
                if (left.Count == 0)
                {
                    _state.NetworkNotices.Remove(n);
                    if (n.Sha256.Length > 0) _state.QuarantinedNetwork.RemoveAll(h => SamePath(h, n.Sha256));
                }
                else
                {
                    n.Paths = left;
                    if (!left.Contains(n.ImagePath, StringComparer.OrdinalIgnoreCase)) n.ImagePath = left[left.Count - 1];
                }
            }
            foreach (var key in _quarantinedImages.Where(q => SamePath(q.Value, path)).Select(q => q.Key).ToList())
            {
                _quarantinedImages.Remove(key);
                _quarantined.Remove(key);
            }
        }

        /// <summary>
        /// "Mantener bloqueado": the rule stays and the notice is remembered as decided (listed, no new warning). False when it already was,
        /// there is no such notice, or, with a <paramref name="sessionId"/>, it belongs to another Windows session (one whose session
        /// is unknown, -1, is any session's); null is any session.
        /// </summary>
        public bool KeepBlocked(string noticeId, int? sessionId = null)
        {
            ProcessIdentity identity;
            lock (_gate)
            {
                if (FindNotice(noticeId) is not { } notice || notice.Dismissed) return false;
                if (sessionId is { } wanted && notice.SessionId != wanted && notice.SessionId != -1) return false;
                notice.Dismissed = true;
                identity = IdentityOf(notice);
                Save();
            }
            Bump();
            SafeAlert(new EngineAlert(Verdict.LogOnly, $"el usuario mantiene bloqueado {Path.GetFileName(identity.ImagePath)}", identity, null, DateTime.UtcNow));
            return true;
        }

        private static bool SameStart(DateTime a, DateTime b) => (a - b).Duration() <= SameStartTolerance;

        /// <summary>
        /// "Cerrar": ends the processes of that program: the quarantined ones FABX knows and, found by path (it also works
        /// after a restart), every running process whose image is one of the paths the program was seen at, with their
        /// descendants; each only if it is still the same process (start time). With a <paramref name="sessionId"/> only the
        /// processes of that Windows session (the tray's); null (the elevated helper) every session. Removes the notice. The
        /// file stays and so does the rule. A killed process leaves its frozen group unless that group still has a file to move
        /// (then "Cerrar y poner en cuarentena" can still do it).
        /// </summary>
        public bool CloseProgram(string noticeId, int? sessionId)
        {
            var roots = new List<(int Pid, DateTime Start)>();
            ProcessIdentity identity;
            List<string> paths;
            lock (_gate)
            {
                if (FindNotice(noticeId) is not { } notice) return false;
                identity = IdentityOf(notice);
                paths = PathsOf(notice);
                roots.AddRange(_quarantinedImages.Where(q => paths.Contains(q.Value, StringComparer.OrdinalIgnoreCase)).Select(q => q.Key));
            }
            // Enumerating and reading image paths is slow, so it is outside the lock; nothing is hashed.
            foreach (var live in RunningFrom(paths))
                if (!roots.Any(r => r.Pid == live.Pid && SameStart(r.Start, live.Start))) roots.Add(live);
            // Descendants follow their root. What runs in other sessions is not this client's to close: the notice stays for them.
            var elsewhere = 0;
            if (sessionId is { } wanted)
            {
                var mine = new List<(int Pid, DateTime Start)>();
                foreach (var r in roots)
                {
                    if (SessionOf(r.Pid) == wanted) mine.Add(r);
                    // Only a process that is still running counts as left in another session: an ended one has no session, and nothing to close.
                    else if (ProcessIdentity.StartTimeOf(r.Pid) is { } now && SameStart(now, r.Start)) elsewhere++;
                }
                roots = mine;
            }
            if (elsewhere == 0)
            {
                lock (_gate)
                {
                    if (FindNotice(noticeId) is { } notice) _state.NetworkNotices.Remove(notice);
                    Save();
                }
                Bump();
            }
            var targets = new List<(int Pid, DateTime Start)>();
            foreach (var root in roots)
            {
                targets.Add(root);
                // Its children only while the PID is still that process (a reused PID has other children), and only those
                // that started after it (with no tree node for the root, an older process of that parent PID may be listed).
                var same = Tree.TryGetStart(root.Pid, out var nodeStart) ? SameStart(nodeStart, root.Start)
                    : ProcessIdentity.StartTimeOf(root.Pid) is { } now && SameStart(now, root.Start);
                if (!same) continue;
                foreach (var pid in Tree.Descendants(root.Pid))
                    if (Tree.TryGetStart(pid, out var start) && start >= root.Start - SameStartTolerance) targets.Add((pid, start));
            }
            targets = targets.Distinct().ToList();
            var ended = targets.Where(t => SafeKill(t.Pid, t.Start)).ToList();
            if (ended.Count > 0)
            {
                // Which groups still have a file to move, by the same rule as Close (owner included): the owner is read before the lock.
                List<string> candidates;
                lock (_gate)
                    candidates = _state.Pending.GroupBy(p => p.GroupKey).Select(g => ChooseFile(_config, g.OrderBy(p => p.Role).ToList()).File?.ImagePath)
                        .Where(p => p != null).Select(p => p!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var adminOwned = new HashSet<string>(candidates.Where(OwnerCheck), StringComparer.OrdinalIgnoreCase);
                lock (_gate)
                {
                    var removed = 0;
                    var dropped = new List<PendingFreeze>();
                    foreach (var group in _state.Pending.GroupBy(p => p.GroupKey).ToList())
                    {
                        if (_deciding.Contains(group.Key)) continue;
                        var members = group.ToList();
                        // A group with a file to move stays whole: its culprit is gone, but "Cerrar" still moves the file.
                        if (ChooseFile(_config, members).File is { } movable && !adminOwned.Contains(movable.ImagePath)) continue;
                        foreach (var p in members.Where(p => ended.Any(t => t.Pid == p.Pid && SameStart(t.Start, p.StartTimeUtc))))
                            if (_state.Pending.Remove(p)) dropped.Add(p);
                    }
                    removed = dropped.Count;
                    foreach (var p in dropped)
                    {
                        // As FinishGroup does: unless the process is frozen again in another group, it is no longer remembered as frozen.
                        if (_state.Pending.Any(o => o.Pid == p.Pid && o.StartTimeUtc == p.StartTimeUtc)) continue;
                        _frozen.Remove((p.Pid, p.StartTimeUtc));
                        _acted.Remove((p.Pid, p.StartTimeUtc));
                    }
                    if (removed > 0) Save();
                }
                Bump();
            }
            var name = Path.GetFileName(identity.ImagePath);
            var others = elsewhere > 0 ? $"; quedan {elsewhere} en otras sesiones" : "";
            SafeAlert(new EngineAlert(Verdict.LogOnly,
                targets.Count == 0
                    ? (sessionId is null || elsewhere == 0
                        ? $"el usuario cerró {name}: no había ningún proceso en marcha de este programa"
                        : $"el usuario cerró {name}: no había ninguna copia en marcha en esta sesión{others}")
                    : $"el usuario cerró {name}: {ended.Count} de {targets.Count} procesos terminados{others}",
                identity, null, DateTime.UtcNow));
            return true;
        }

        /// <summary>The running processes (never FABX itself) whose image is one of <paramref name="paths"/>, each with its own start time.</summary>
        private static List<(int Pid, DateTime Start)> RunningFrom(IReadOnlyCollection<string> paths)
        {
            var found = new List<(int Pid, DateTime Start)>();
            if (paths.Count == 0) return found;
            Process[] all;
            try { all = Process.GetProcesses(); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return found; }
            foreach (var process in all)
            {
                try
                {
                    var pid = process.Id;
                    if (pid == OwnPid || pid <= 4) continue;
                    // Start time and image from the same handle: a reused PID cannot give one process's start with another's image.
                    if (ProcessIdentity.Peek(pid) is { } live && live.ImagePath.Length > 0 && paths.Contains(live.ImagePath, StringComparer.OrdinalIgnoreCase))
                        found.Add((live.Pid, live.StartTimeUtc));
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                finally { process.Dispose(); }
            }
            return found;
        }

        // ---- learning, approvals and the status snapshot -------------------------------------

        /// <summary>The user turned freezing on (the tray's proposal at the end of learning).</summary>
        public void EnableFreezing()
        {
            lock (_gate)
            {
                if (_state.FreezingEnabled) return;
                _state.FreezingEnabled = true;
                Save();
            }
            Bump();
            SafeAlert(new EngineAlert(Verdict.LogOnly, "el usuario activó el congelado de programas", null, null, DateTime.UtcNow));
        }

        /// <summary>Forgets an approval: the program is asked about again.</summary>
        public bool RemoveApproval(string id)
        {
            Approval? removed;
            lock (_gate)
            {
                removed = _state.Approvals.FirstOrDefault(a => a.Id == id && !string.IsNullOrEmpty(id));
                if (removed is null) return false;
                _state.Approvals.Remove(removed);
                Save();
            }
            Bump();
            var what = removed.Folder ?? removed.Signer ?? removed.Sha256 ?? removed.Resource ?? "";
            SafeAlert(new EngineAlert(Verdict.LogOnly, $"el usuario quitó una aprobación ({removed.Kind}): {removed.ExeName ?? what}", null, removed.Resource, DateTime.UtcNow));
            return true;
        }

        private (int Decoys, int GuardedFiles) _shownCounts;

        /// <summary>The decoys FABX treats as decoys and the guarded real files that exist now (what the status reports).</summary>
        private (int Decoys, int GuardedFiles) CurrentCounts() => (_decoys.Count, _guarded.Paths.Count(File.Exists));

        /// <summary>The tray shows these two numbers: when they changed, the status version moves on so long polls wake up.</summary>
        private void BumpIfCountsChanged()
        {
            var counts = CurrentCounts();
            bool changed;
            lock (_changed)
            {
                changed = counts != _shownCounts;
                _shownCounts = counts;
            }
            if (changed) Bump();
        }

        private void Bump()
        {
            lock (_changed)
            {
                _version++;
                Monitor.PulseAll(_changed);
            }
        }

        /// <summary>
        /// The self-check's report from the actions: its alerts go through the engine like any other (history, tray), and the
        /// notices say whether their rule really applies now (the rule exists and the firewall enforces it).
        /// </summary>
        private void ApplySelfCheck(SelfCheckResult result)
        {
            foreach (var alert in result.Alerts) SafeAlert(alert);
            if (result.Enforcing is not { } enforcing) return;
            if (BlockedPathsNow() is not { } blocked) return;   // unknown: the notices keep what they said
            var changed = false;
            lock (_gate)
            {
                foreach (var n in _state.NetworkNotices)
                {
                    var applies = enforcing && PathsOf(n).Any(p => blocked.Contains(p, StringComparer.OrdinalIgnoreCase));
                    if (n.Enforced == applies) continue;
                    n.Enforced = applies;
                    changed = true;
                }
                if (changed) Save();
            }
            if (changed) Bump();
        }

        /// <summary>
        /// Waits until the version is past <paramref name="afterVersion"/> (true) or the time runs out (false). A negative time
        /// is no wait; an infinite or longer than a day one is a day. Never holds the engine's lock while waiting; ends early,
        /// with false, when the engine is disposed.
        /// </summary>
        public bool WaitForChange(long afterVersion, TimeSpan timeout)
        {
            if (timeout == Timeout.InfiniteTimeSpan || timeout > MaxWait) timeout = MaxWait;
            else if (timeout < TimeSpan.Zero) timeout = TimeSpan.Zero;
            var watch = Stopwatch.StartNew();
            lock (_changed)
            {
                while (_version <= afterVersion)
                {
                    var left = timeout - watch.Elapsed;
                    if (left <= TimeSpan.Zero || _stop.IsCancellationRequested) return false;
                    Monitor.Wait(_changed, left);
                }
                return true;
            }
        }

        /// <summary>
        /// A copy of what the tray shows. With a <paramref name="sessionId"/> only the frozen groups, notices and alerts of that
        /// Windows session (or whose session is unknown, -1); with null, everything. The tray-level actions use the same
        /// visibility: an id that is not in <c>Status(session)</c> is not the client's to decide.
        /// </summary>
        /// <param name="capped">False: nothing is left out (the service looks up an id with it; the tray's copy is capped, see <see cref="MaxStatusGroups"/>).</param>
        public EngineStatus Status(int? sessionId, bool capped = true)
        {
            // The version first: what is read next is at least as new, so a change in between is simply seen twice.
            long version;
            lock (_changed) version = _version;
            var now = DateTime.UtcNow;
            var status = new EngineStatus { Version = version, EngineId = _engineId };
            (status.Decoys, status.GuardedFiles) = CurrentCounts();
            bool Visible(int session) => sessionId is not { } wanted || session == wanted || session == -1;
            var folders = new List<(NetworkNoticeView View, string Path)>();
            var moves = new Dictionary<FrozenGroupView, string>();
            lock (_gate)
            {
                status.Learning = DecisionEngine.InLearning(_state, _config, now);
                status.LearningEndsUtc = _state.InstalledUtc.AddDays(_config.LearningDays);
                status.FreezingEnabled = _state.FreezingEnabled;
                status.ProposeFreezing = !status.Learning && !_state.FreezingEnabled;
                foreach (var group in _state.Pending.GroupBy(p => p.GroupKey))
                {
                    var members = group.OrderBy(p => p.Role).ToList();
                    var culprit = members.FirstOrDefault(p => p.Role == MemberRole.Culprit) ?? members[0];
                    if (!Visible(culprit.SessionId)) continue;
                    var launcher = members.FirstOrDefault(p => p.Role == MemberRole.Launcher);
                    var choice = ChooseFile(_config, members);
                    var view = new FrozenGroupView
                    {
                        Group = group.Key,
                        Kind = culprit.Kind,
                        Culprit = ViewOf(culprit),
                        Launcher = launcher is null ? null : ViewOf(launcher),
                        Parent = culprit.Kind == FreezeKind.QuarantinedChild && members.FirstOrDefault(m => m.HasParent) is { } withParent ? ParentViewOf(withParent) : null,
                        Members = members.Take(MaxStatusMembers).Select(ViewOf).ToList(),
                        OmittedMembers = Math.Max(0, members.Count - MaxStatusMembers),
                        CanRemember = CanRememberRelease(culprit, launcher),
                        StaysWithoutInternet = AdminBlock(culprit) == true,
                        KeepsInternet = AdminBlock(culprit) == false,
                        Reason = culprit.Reason,
                        ResourceLabel = culprit.ResourceLabel,
                        FrozenUtc = culprit.FrozenUtc,
                        SessionId = culprit.SessionId,
                        QuarantinesFile = choice.File is not null,
                        SubjectMissing = SubjectOf(members) is null,
                    };
                    status.Frozen.Add(view);
                    if (choice.File is { } file) moves[view] = file.ImagePath;
                }
                status.Frozen.Sort((a, b) => a.FrozenUtc.CompareTo(b.FrozenUtc));
                if (capped && status.Frozen.Count > MaxStatusGroups)
                {
                    status.OmittedFrozen = status.Frozen.Count - MaxStatusGroups;
                    status.Frozen.RemoveRange(0, status.OmittedFrozen);   // oldest first in the list: the oldest go
                }
                if (capped)
                {
                    // A total budget on top of the per-group one: the newest groups first, the older ones left out, so a status always fits.
                    var total = 0;
                    var keepFrom = status.Frozen.Count;
                    while (keepFrom > 0 && total + status.Frozen[keepFrom - 1].Members.Count <= MaxStatusTotalMembers) total += status.Frozen[--keepFrom].Members.Count;
                    if (keepFrom > 0)
                    {
                        status.OmittedFrozen += keepFrom;
                        status.Frozen.RemoveRange(0, keepFrom);
                    }
                }
                var visibleNotices = _state.NetworkNotices.Where(n => Visible(n.SessionId)).OrderBy(n => n.TimeUtc).ToList();
                if (capped && visibleNotices.Count > MaxStatusNotices)
                {
                    status.OmittedNotices = visibleNotices.Count - MaxStatusNotices;
                    visibleNotices.RemoveRange(0, status.OmittedNotices);
                }
                foreach (var n in visibleNotices)
                {
                    var view = new NetworkNoticeView
                    {
                        Id = n.Id, ImagePath = n.ImagePath, Signer = n.Signer, Enforced = n.Enforced, Reason = n.Reason, TimeUtc = n.TimeUtc, SessionId = n.SessionId,
                        Dismissed = n.Dismissed, ProgramApprovable = Approvals.CanApprove(IdentityOf(n)), SignatureState = n.SignatureState, Sha256 = n.Sha256,
                    };
                    status.WithoutInternet.Add(view);
                    folders.Add((view, n.ImagePath));
                }
                var approvals = _state.Approvals.OrderBy(a => a.CreatedUtc).ToList();
                if (capped && approvals.Count > MaxStatusApprovals)
                {
                    status.OmittedApprovals = approvals.Count - MaxStatusApprovals;
                    approvals.RemoveRange(0, status.OmittedApprovals);
                }
                foreach (var a in approvals)
                    status.Approvals.Add(new ApprovalView
                    {
                        Id = a.Id ?? "", Kind = a.Kind, Signer = a.Signer, ExeName = a.ExeName, Sha256 = a.Sha256, Folder = a.Folder, Resource = a.Resource, CreatedUtc = a.CreatedUtc,
                    });
            }
            // Path work and disk access outside the lock.
            // Only for the groups that are shown.
            foreach (var view in status.Frozen)
                if (moves.TryGetValue(view, out var movePath) && OwnerCheck(movePath)) view.QuarantinesFile = false;
            foreach (var (view, path) in folders)
                view.FolderApprovable = FolderOf(path) is { Length: > 0 } folder && PathRules.IsFolderApprovable(folder, _options.Profiles);
            lock (_recentGate)
                status.RecentAlerts = _recent.Where(a => Visible(a.SessionId))
                    .Select(a => new AlertView { Seq = a.Seq, TimeUtc = a.TimeUtc, Reason = a.Reason, ImagePath = a.ImagePath, Resource = a.Resource, SessionId = a.SessionId }).ToList();
            return status;
        }

        private static MemberView ViewOf(PendingFreeze p) => new()
        {
            Pid = p.Pid, StartTimeUtc = p.StartTimeUtc, ImagePath = p.ImagePath, Sha256 = p.Sha256, Signer = p.Signer, SignatureState = p.SignatureState, Role = p.Role, Reason = p.Reason,
        };

        /// <summary>The program without internet that started a QuarantinedChild member, as the tray shows it.</summary>
        private static MemberView ParentViewOf(PendingFreeze p) => new()
        {
            Pid = p.ParentPid, StartTimeUtc = p.ParentStartUtc, ImagePath = p.ParentImagePath, Sha256 = p.ParentSha256, Signer = p.ParentSigner,
            SignatureState = p.ParentSignatureState, Role = MemberRole.Launcher,
        };

        private bool SafeResumeFully(PendingFreeze p)
        {
            try { return _actions.ResumeFully(p.Pid, p.StartTimeUtc); }
            catch (Exception e) when (e is not OutOfMemoryException) { return false; }
        }

        private bool SafeKill(PendingFreeze p) => SafeKill(p.Pid, p.StartTimeUtc);

        private bool SafeKill(int pid, DateTime startUtc)
        {
            try { return _actions.Kill(pid, startUtc); }
            catch (Exception e) when (e is not OutOfMemoryException) { return false; }
        }

        private FileQuarantineOutcome SafeQuarantineFile(string path, string sha256)
        {
            try { return _actions.QuarantineFile(path, sha256); }
            catch (Exception e) when (e is not OutOfMemoryException) { return new FileQuarantineOutcome(QuarantineFileResult.Failed); }
        }

        /// <summary>Tells the user when the configuration or the saved state could not be used.</summary>
        internal void ReportStartupProblems()
        {
            if (_options.ConfigError is { } config)
                SafeAlert(new EngineAlert(Verdict.AlertOnly, $"Problema con la configuración; se usa la mínima segura (sin cebos): {config}", null, null, DateTime.UtcNow));
            if (_store.LastLoadError is { } state)
                SafeAlert(new EngineAlert(Verdict.AlertOnly, state, null, null, DateTime.UtcNow));
        }

        /// <summary>True once <see cref="Dispose"/> has begun: <see cref="WaitForChange"/> then answers false at once, so a caller that loops must stop.</summary>
        public bool IsDisposed => _stop.IsCancellationRequested;

        /// <summary>Idempotent. Frozen processes stay frozen; events still queued are dropped.</summary>
        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
            }
            _stop.Cancel();
            lock (_changed) Monitor.PulseAll(_changed);   // whoever waits for a change stops waiting
            Timer? timer;
            lock (_gate) timer = _selfCheckTimer;
            timer?.Dispose();
            lock (_selfCheckGate) { }   // a self-check running now finishes before the watchers go
            List<OplockGuard> guards;
            RealFileGuards? realGuards;
            lock (_gate)
            {
                guards = _guards.Values.ToList();
                realGuards = _realGuards;
                _realGuardsTimer?.Dispose();
            }
            foreach (var guard in guards) guard.Dispose();
            realGuards?.Dispose();
            _files?.Dispose();
            _processes?.Dispose();
            _worker?.Join(TimeSpan.FromSeconds(2));
            lock (_gate) Save();
        }

        // ---- events ----------------------------------------------------------------------

        private void OnFileOpened(FileOpenEvent e)
        {
            if (_decoys.TryGetValue(e.Path, out var planted))
            {
                try { Handle(new DecoyOpened(e.Pid, e.ReceivedUtc, e.Path, planted.Spec.Label, planted.Spec), null, null); }
                finally { Signal(e.Path); }
                return;
            }
            var spec = _guarded.Match(e.Path);
            if (spec is null) return;
            if (_realGuards?.IsGuarded(e.Path) == true)
            {
                // Held by its oplock while its application is closed: decided at once, like a decoy, and frozen
                // while it is identified unless it has the name of the file's own application (which must not wait).
                try { Handle(new GuardedFileOpened(e.Pid, e.ReceivedUtc, e.Path, spec, Held: true), null, ProcessIdentity.Peek(e.Pid)); }
                finally { Signal(e.Path); }
                return;
            }
            Enqueue(_fileQueue, new QueuedEvent(new GuardedFileOpened(e.Pid, e.ReceivedUtc, e.Path, spec), ProcessIdentity.Peek(e.Pid)));
        }

        // The oplock holds whoever opened the file until this returns: wait until that open was handled
        // (and the reader frozen), or until the hold time runs out.
        private Task OnHeldFileBreak(string path, CancellationToken cancel)
        {
            var signal = _holdSignals.GetOrAdd(path, _ => new DecoySignal());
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
            if (!_holdSignals.TryGetValue(path, out var signal)) return;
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
                foreach (var key in _quarantinedImages.Keys.Where(k => k.Pid == pid).ToList()) _quarantinedImages.Remove(key);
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

        /// <summary>The live parent that started before <paramref name="who"/> (not a newer process with a reused PID), identified.</summary>
        private ProcessIdentity? IdentifyParent(ProcessIdentity who)
        {
            var parent = ProcessIdentity.Peek(who.ParentPid);
            return parent is null || parent.StartTimeUtc > who.StartTimeUtc ? null : Identify(parent, who.StartTimeUtc);
        }

        /// <summary>The pending of the live process with this PID (the same process, not a reused PID), if FABX froze it.</summary>
        private PendingFreeze? PendingOf(int pid)
        {
            if (ProcessIdentity.StartTimeOf(pid) is not { } start) return null;
            return _state.Pending.LastOrDefault(p => p.Pid == pid && (p.StartTimeUtc - start).Duration() <= SameStartTolerance);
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

        /// <summary>
        /// Frozen from the moment it is seen until the decision (thawed again if it may go on): identifying a
        /// program means hashing and checking its file, which takes seconds for a padded 1 GB exe.
        /// </summary>
        private bool ShouldHoldWhileIdentifying(SecurityEvent e, ProcessSnapshot live)
        {
            if (!ShouldFreezeBeforeIdentifying(live)) return false;
            return e switch
            {
                DecoyOpened => true,
                // Held by a real file's oplock: unless it is (by name) the file's own application, which must not wait.
                GuardedFileOpened { Held: true } g => !g.Spec.Owners.Any(o => string.Equals(o.ExeName, ExeNameOf(live.ImagePath), StringComparison.OrdinalIgnoreCase)),
                // A new program from a folder the user can write to, unless it turned out fine before and is unchanged.
                ProcessStarted => PathRules.IsUserWritable(live.ImagePath) && !IsKnownGood(live.ImagePath),
                _ => false,
            };
        }

        private static string ExeNameOf(string imagePath)
        {
            try { return Path.GetFileName(imagePath); }
            catch (ArgumentException) { return ""; }
        }

        // Programs whose start was decided as fine (signed, approved...), by size and write time: they are not
        // held again while unchanged. This only skips the hold; every start is still identified and decided.
        private readonly Dictionary<string, (long Length, DateTime LastWriteUtc)> _knownGood = new(StringComparer.OrdinalIgnoreCase);

        private bool IsKnownGood(string path)
        {
            var stamp = FileStamp(path);
            if (stamp is null) return false;
            lock (_gate) return _knownGood.TryGetValue(path, out var known) && known == stamp.Value;
        }

        private void RememberGood(string path)   // under _gate
        {
            if (FileStamp(path) is not { } stamp) return;
            if (_knownGood.Count > MaxRemembered) _knownGood.Clear();
            _knownGood[path] = stamp;
        }

        private static (long Length, DateTime LastWriteUtc)? FileStamp(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            try
            {
                var info = new FileInfo(path);
                return info.Exists ? (info.Length, info.LastWriteTimeUtc) : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
        }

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

        // ---- actions (called under _gate unless said otherwise) ---------------------------

        /// <returns>True when the process must also lose internet (an unsigned program run as administrator).</returns>
        /// <param name="joined">The pending of the frozen parent: the process joins its group instead of starting one.</param>
        /// <param name="quarantinedParent">The program without internet that started a shell or browser (a QuarantinedChild decision): recorded on the member, and every shell of the same parent joins one group.</param>
        private bool Freeze(SecurityEvent e, Decision decision, ProcessIdentity who, bool preFrozen, PendingFreeze? joined = null, ProcessIdentity? quarantinedParent = null)
        {
            var now = DateTime.UtcNow;
            var key = (who.Pid, who.StartTimeUtc);
            var culpritFrozen = preFrozen || _frozen.Contains(key) || SafeFreeze(new[] { who.Pid });
            if (!culpritFrozen)
            {
                // Refused (explorer, a critical process) or gone: its children are left alone too.
                SafeAlert(new EngineAlert(decision.Verdict, decision.Reason + " (no se pudo congelar)", who, ResourceOf(e), now));
                return false;
            }
            _frozen.Add(key);
            FreezeGroup group;
            MemberRole role;
            ProcessIdentity? parentOfShell = null;
            if (joined is not null)
            {
                group = new FreezeGroup(joined.GroupKey, joined.Kind, joined.Resource, joined.ResourceLabel);
                role = MemberRole.Child;
            }
            else if (decision.QuarantinedChild && decision.Verdict == Verdict.Freeze && quarantinedParent is not null)
            {
                // Every shell of one quarantined program is one group: 30 "cmd /c" are one alert, not 30 windows.
                var groupKey = QuarantinedGroupKey(quarantinedParent);
                group = new FreezeGroup(groupKey, FreezeKind.QuarantinedChild, null, null);
                // The first shell is the culprit; a later one only when the group has none left (its first shell is gone).
                role = _state.Pending.Any(p => p.GroupKey == groupKey && p.Role == MemberRole.Culprit) ? MemberRole.Child : MemberRole.Culprit;
                parentOfShell = quarantinedParent;
            }
            else
            {
                group = new FreezeGroup($"{who.Pid}-{who.StartTimeUtc.Ticks}", KindOf(e, decision), ResourceOf(e), LabelOf(e));
                role = MemberRole.Culprit;
            }
            AddPending(who.Pid, who.StartTimeUtc, who.ImagePath, decision.Reason, now, group, role, who, parentOfShell);

            if (!Tree.TryGetParent(who.Pid, out _)) Tree.Started(who.Pid, who.ParentPid, who.StartTimeUtc);
            FreezeDescendants(who.Pid, $"hijo del proceso {who.Pid}: {decision.Reason}", now, group);

            // The program that launched the browser to drive it is the real culprit (§5.3).
            if (decision.IncludeParent && e is ProcessStarted { Parent: { } parent } && CanFreezeParent(parent))
            {
                var parentKey = (parent.Pid, parent.StartTimeUtc);
                if (_frozen.Contains(parentKey) || SafeFreeze(new[] { parent.Pid }))
                {
                    if (_frozen.Add(parentKey))
                        AddPending(parent.Pid, parent.StartTimeUtc, parent.ImagePath, $"lanzó el proceso {who.Pid}: {decision.Reason}", now, group, MemberRole.Launcher, parent);
                    _acted[parentKey] = FreezeRank;
                    if (!Tree.TryGetParent(parent.Pid, out _)) Tree.Started(parent.Pid, parent.ParentPid, parent.StartTimeUtc);
                    FreezeDescendants(parent.Pid, $"hijo del proceso {parent.Pid}: {decision.Reason}", now, group);
                }
            }
            Save();
            Bump();
            SafeAlert(new EngineAlert(decision.Verdict, decision.Reason, who, ResourceOf(e), now));

            // An unsigned program run as administrator also stays without internet (§5.4), even if the
            // user later trusts it to run.
            return decision.Verdict == Verdict.FreezeAndWarnAdmin && PathRules.IsUserWritable(who.ImagePath)
                && !Approvals.IsApproved(_state, ApprovalKind.Network, who, null) && MarkQuarantined(who);
        }

        /// <summary>The group of every shell or browser a program without internet started: its pid and start time, so a reused PID is another group.</summary>
        internal static string QuarantinedGroupKey(ProcessIdentity parent) => $"q-{parent.Pid}-{parent.StartTimeUtc.Ticks}";

        // Every descendant the tree saw start, except Windows processes that are never frozen.
        private void FreezeDescendants(int rootPid, string reason, DateTime now, FreezeGroup group)
        {
            foreach (var pid in Tree.Descendants(rootPid))
            {
                // Only the process the tree saw start: a child that exited may have left its PID to another.
                if (!Tree.TryGetStart(pid, out var treeStart) || ProcessIdentity.Peek(pid) is not { } child) continue;
                if ((child.StartTimeUtc - treeStart).Duration() > SameStartTolerance) continue;
                if (IsNeverFreezeImage(child.ImagePath) || _frozen.Contains((pid, child.StartTimeUtc))) continue;
                if (!SafeFreeze(new[] { pid })) continue;
                _frozen.Add((pid, child.StartTimeUtc));
                _acted[(pid, child.StartTimeUtc)] = FreezeRank;
                AddPending(pid, child.StartTimeUtc, child.ImagePath, reason, now, group, MemberRole.Child, null);
            }
        }

        // Never FABX, explorer (the user opening a browser from the desktop) or another process that is never frozen;
        // and only the parent that is still the same process (its PID was not reused).
        private bool CanFreezeParent(ProcessIdentity parent) =>
            parent.Pid != OwnPid && parent.Pid > 4 && !IsNeverFreeze(parent) && InScope(parent.Pid)
            && ProcessIdentity.Peek(parent.Pid) is { } live && (live.StartTimeUtc - parent.StartTimeUtc).Duration() <= SameStartTolerance;

        private bool InScope(int pid) => _options.OnlyDescendantsOf is not { } root || IsDescendantOf(pid, root);

        /// <summary>
        /// Whether <paramref name="root"/> started <paramref name="pid"/>, directly or through others (the root
        /// itself does not count). Each link comes from the process watcher's tree or, for a start it has not
        /// reported yet, from the live process; every ancestor must have started before its child (PIDs get reused).
        /// </summary>
        private bool IsDescendantOf(int pid, int root)
        {
            var current = pid;
            DateTime? childStart = null;
            for (var depth = 0; depth < 64 && current > 4; depth++)
            {
                int parent;
                DateTime start;
                if (Tree.TryGetParent(current, out var treeParent) && Tree.TryGetStart(current, out var treeStart)) (parent, start) = (treeParent, treeStart);
                else if (ProcessIdentity.ParentOf(current) is { } live) (parent, start) = live;
                else return false;
                if (childStart is { } below && start > below + SameStartTolerance) return false;
                if (parent == root) return ProcessIdentity.StartTimeOf(root) is { } rootStart && rootStart <= start + SameStartTolerance;
                (current, childStart) = (parent, start);
            }
            return false;
        }

        /// <summary>Paths of quarantined processes that are still the same process and still running.</summary>
        private List<string> RunningQuarantinedImages()
        {
            lock (_gate)
                return _quarantinedImages
                    .Where(q => ProcessIdentity.Peek(q.Key.Pid) is { } live && (live.StartTimeUtc - q.Key.Start).Duration() <= SameStartTolerance)
                    .Select(q => q.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>Records the quarantine (in memory and, by hash, in the state). False if it already was.</summary>
        private bool MarkQuarantined(ProcessIdentity who)
        {
            if (!_quarantined.Add((who.Pid, who.StartTimeUtc))) return false;
            if (who.ImagePath.Length > 0) _quarantinedImages[(who.Pid, who.StartTimeUtc)] = who.ImagePath;
            if (who.Sha256.Length > 0 && !_state.QuarantinedNetwork.Contains(who.Sha256, StringComparer.OrdinalIgnoreCase))
            {
                _state.QuarantinedNetwork.Add(who.Sha256);
                Save();
            }
            return true;
        }

        /// <summary>
        /// Outside the lock. The program is frozen while its rule is created and thawed again (§5.4), so it
        /// cannot connect in its first milliseconds; one that was already frozen stays frozen.
        /// </summary>
        /// <param name="heldAlready">FABX froze it when it was seen, to identify it: no second freeze, but thawed after the rule.</param>
        private void ApplyQuarantine(SecurityEvent e, Decision decision, ProcessIdentity who, bool heldAlready)
        {
            bool alreadyFrozen;
            lock (_gate) alreadyFrozen = _frozen.Contains((who.Pid, who.StartTimeUtc));
            var frozenHere = heldAlready || (!alreadyFrozen && !IsNeverFreezeImage(who.ImagePath) && SafeFreeze(new[] { who.Pid }));
            NetworkQuarantineResult result;
            try { result = _actions.QuarantineNetwork(who); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { result = NetworkQuarantineResult.Failed; }
            if (frozenHere) SafeResume(who.Pid);
            // Only a rule that really applies may be called "sin internet" (Review Focus 3).
            var alert = result switch
            {
                NetworkQuarantineResult.Blocked => new EngineAlert(Verdict.QuarantineNetwork, decision.Reason, who, ResourceOf(e), DateTime.UtcNow),
                NetworkQuarantineResult.NotEnforcing => KeepsInternet("el firewall de Windows está apagado o lo controla otro programa (la regla queda creada)"),
                NetworkQuarantineResult.Failed => KeepsInternet("no se pudo crear la regla del firewall"),
                _ => KeepsInternet("cuarentena de red no disponible"),
            };
            // Approved while its rule was being made: RecordNotice took the rule off again, and there is nothing to warn about.
            if (result != NetworkQuarantineResult.Unavailable && !RecordNotice(who, result == NetworkQuarantineResult.Blocked, alert.Reason))
            {
                SafeAlert(new EngineAlert(Verdict.LogOnly, $"{Path.GetFileName(who.ImagePath)} ya estaba aprobado para internet: se quitó la regla que acababa de crearse", who, ResourceOf(e), DateTime.UtcNow));
                return;
            }
            SafeAlert(alert);

            EngineAlert KeepsInternet(string why) =>
                new(Verdict.AlertOnly, $"{why}: este programa sin firma sigue con internet", who, ResourceOf(e), DateTime.UtcNow);
        }

        /// <param name="identity">Who it is, when already identified; else what the engine remembers of it (no hashing under the lock).</param>
        /// <param name="quarantinedParent">For a QuarantinedChild member: the program without internet that started it.</param>
        private void AddPending(int pid, DateTime start, string imagePath, string reason, DateTime now, FreezeGroup group, MemberRole role, ProcessIdentity? identity,
            ProcessIdentity? quarantinedParent = null)
        {
            if (identity is null) _identities.TryGetValue((pid, start), out identity);
            _state.Pending.Add(new PendingFreeze
            {
                Pid = pid, StartTimeUtc = start, ImagePath = imagePath, Reason = reason, FrozenUtc = now,
                Group = group.Id, Kind = group.Kind, Role = role, Resource = group.Resource, ResourceLabel = group.Label,
                Sha256 = identity?.Sha256 ?? "", Signer = identity?.Signature.Signer,
                SignatureState = identity?.Signature.State.ToString() ?? "",
                SessionId = Fabx.Core.Native.NativeMethods.ProcessIdToSessionId((uint)pid, out var session) ? (int)session : -1,
                ParentPid = quarantinedParent?.Pid ?? 0,
                ParentStartUtc = quarantinedParent?.StartTimeUtc ?? default,
                ParentImagePath = quarantinedParent?.ImagePath ?? "",
                ParentSha256 = quarantinedParent?.Sha256 ?? "",
                ParentSigner = quarantinedParent?.Signature.Signer,
                ParentSignatureState = quarantinedParent?.Signature.State.ToString() ?? "",
            });
        }

        private static FreezeKind KindOf(SecurityEvent e, Decision decision) =>
            decision.IncludeParent ? FreezeKind.BrowserDebug
            : decision.Verdict == Verdict.FreezeAndWarnAdmin ? FreezeKind.AdminRun
            : decision.QuarantinedChild ? FreezeKind.QuarantinedChild
            : e is DecoyOpened ? FreezeKind.Decoy
            : e is GuardedFileOpened ? FreezeKind.GuardedFile
            : FreezeKind.Other;

        private static string? LabelOf(SecurityEvent e) => e switch
        {
            DecoyOpened d => d.Label,
            GuardedFileOpened g => g.Spec.Label,
            _ => null,
        };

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
            if (alert.Verdict == Verdict.AlertOnly)
            {
                var session = alert.Who is { } who ? SessionOf(who.Pid) : -1;
                lock (_recentGate)
                {
                    _recent.Add(new AlertView { Seq = ++_alertSeq, TimeUtc = alert.TimeUtc, Reason = alert.Reason, ImagePath = alert.Who?.ImagePath, Resource = alert.Resource, SessionId = session });
                    if (_recent.Count > MaxRecentAlerts) _recent.RemoveRange(0, _recent.Count - MaxRecentAlerts);
                }
                Bump();
            }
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

        private sealed record FreezeGroup(string Id, FreezeKind Kind, string? Resource, string? Label);

        private sealed record QueuedEvent(SecurityEvent Event, ProcessSnapshot? Snapshot);

        /// <param name="Root">FABX's highest folder for this decoy, if it created one.</param>
        /// <param name="RealAppPrefixes">Folders (markers and root) a program of the real application runs from.</param>
        private sealed record PlantedDecoy(string Path, DecoySpec Spec, string? Root, IReadOnlyList<string> RealAppPrefixes);

        private sealed class DecoySignal
        {
            public long LastHandledTicks;
        }
    }
}
