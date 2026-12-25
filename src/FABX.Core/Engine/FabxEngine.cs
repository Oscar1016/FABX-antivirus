using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Fabx.Core.Config;
using Fabx.Core.Identity;
using Fabx.Core.Localization;
using Fabx.Core.State;
using Fabx.Core.Watching;
using static Fabx.Core.Engine.EngineText;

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
    public sealed record EngineOptions(string FileSessionName, string ProcessSessionName, IReadOnlyList<UserProfile> Profiles, ReasonText? ConfigError = null,
        int? OnlyDescendantsOf = null, Func<string, bool>? IsOwnProgram = null);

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
    /// The engine as the service sees it. It joins the parts, starts and stops them, and passes on the user's decisions; each part has one job:
    /// <list type="bullet">
    /// <item><see cref="Watchers"/> report, <see cref="EventIntake"/> takes it in (and stops at once what must wait), <see cref="EventDecider"/> decides
    /// and acts, with <see cref="HoldRules"/>, <see cref="ProcessInspector"/> and <see cref="DecisionEngine"/>.</item>
    /// <item><see cref="DecoyKeeper"/> and <see cref="RealFileKeeper"/> look after what is watched.</item>
    /// <item><see cref="ProcessGroupFreezer"/>, <see cref="FrozenWatchdog"/> and <see cref="ThiefNetwork"/> deal with a caught thief, and
    /// <see cref="GroupDecisions"/> with what the user says about it.</item>
    /// <item><see cref="StatusReport"/> is what the tray shows. All of them share the <see cref="EngineCore"/>.</item>
    /// </list>
    /// No program image is hashed while the gate is held; a decoy (1 MiB at most) only when it changed since FABX last saw it.
    /// </summary>
    public sealed class FabxEngine : IDisposable
    {
        private readonly EngineCore _core;
        private readonly object _gate;
        private readonly FabxState _state;
        private readonly KnownProcesses _known;
        private readonly DecoyKeeper _decoys;
        private readonly RealFileKeeper _realFiles;
        private readonly ProcessInspector _inspector;
        private readonly ThiefNetwork _network;
        private readonly FrozenWatchdog _watchdog;
        private readonly GroupDecisions _groups;
        private readonly EventDecider _decider;
        private readonly EventIntake _intake;
        private readonly Watchers _watchers;
        private readonly StatusReport _status;
        private readonly UpgradeFrom02 _upgrade;
        private readonly object _selfCheckGate = new();
        private Timer? _selfCheckTimer;
        private Timer? _restartTimer;
        private DateTime _restartedUtc = DateTime.MinValue;

        public FabxEngine(FabxConfig config, StateStore store, IEngineActions actions, EngineOptions options) : this(config, store, actions, options, null) { }

        /// <param name="write">Tests only: what puts the state on disk.</param>
        internal FabxEngine(FabxConfig config, StateStore store, IEngineActions actions, EngineOptions options, Action<byte[]>? write)
        {
            var core = _core = new EngineCore(config, store, actions, options, write);
            _gate = core.Gate;
            _state = core.State;
            _known = core.Known;
            var decisions = new DecisionEngine(config, OwnPid, options.IsOwnProgram);
            _network = new ThiefNetwork(core);
            _realFiles = new RealFileKeeper(core);
            _decoys = new DecoyKeeper(core);
            _inspector = new ProcessInspector(core);
            var holds = new HoldRules(core, decisions, _inspector, _realFiles);
            _watchdog = new FrozenWatchdog(core);
            _groups = new GroupDecisions(core, _decoys, _network, _watchdog);
            var freezer = new ProcessGroupFreezer(core, _inspector, holds, _network, _watchdog);
            _decider = new EventDecider(core, decisions, _inspector, holds, _decoys, _realFiles, freezer, _network);
            _intake = new EventIntake(core, _decoys, _realFiles, _inspector, holds, (e, snapshot, held) => _decider.Handle(e, null, snapshot, held));
            _watchers = new Watchers(core, _decoys, _realFiles, _inspector, _intake);
            _status = new StatusReport(core, _groups);
            _upgrade = new UpgradeFrom02(core, _network, _watchdog);
            _watchdog.Woken = _groups.CloseWoken;
            _decoys.WatchedChanged = OnWatchedChanged;
            _watchers.Stopped += OnWatcherStopped;

            // State files from before the tray have approvals without an id: they get one now, and it is saved.
            var missing = false;
            foreach (var approval in _state.Approvals.Where(a => string.IsNullOrEmpty(a.Id)))
            {
                approval.Id = Approvals.NewId();
                missing = true;
            }
            if (!missing) return;
            _core.Save();
            _core.Flush();
        }

        /// <summary>Starts the watchers and the oplock guards on the decoys FABX created. Needs administrator rights.</summary>
        public void Start()
        {
            lock (_gate)
            {
                if (_core.Started || _core.Disposed) return;
                _core.Started = true;
            }

            RecoverPending();
            _upgrade.MigrateRemovedRules();
            lock (_gate) _watchdog.EnsureWatchdogLocked();
            _decoys.RenewAndPrepareDecoys();
            _realFiles.Resolve(_decoys.DecoyPaths);
            _core.Changes.BumpIfOther(Counts());

            _intake.Start();
            if (!_watchers.Start())
                throw new InvalidOperationException("No arrancó ningún vigilante de FABX: revisa el historial.");   // the event log and the console, not the tray
            if (_core.FilesStarted)
            {
                _decoys.GuardDecoys();
                _realFiles.UpdateRealGuards();
            }

            ReportStartupProblems();

            var interval = TimeSpan.FromMinutes(_core.Config.SelfCheckMinutes);
            lock (_gate)
                if (!_core.Disposed) _selfCheckTimer = new Timer(_ => SelfCheck(), null, interval, interval);
        }

        /// <summary>
        /// The pendings of an earlier run: one whose PID is no longer the same process (start time within a second)
        /// is dropped; the others are remembered as frozen, so a new event does not freeze them a second time.
        /// </summary>
        internal void RecoverPending()
        {
            List<PendingFreeze> gone;
            List<string> unblock;
            lock (_gate)
            {
                gone = _state.Pending.Where(p =>
                    ProcessIdentity.StartTimeOf(p.Pid) is not { } live || (live - p.StartTimeUtc).Duration() > SameStartTolerance).ToList();
                _state.Pending.RemoveAll(p => gone.Contains(p));
                foreach (var p in _state.Pending)
                {
                    _known.MarkFrozen((p.Pid, p.StartTimeUtc));
                    _known.SetRank((p.Pid, p.StartTimeUtc), FreezeRank);
                }
                unblock = _network.ReleasablePathsLocked(gone);
                if (gone.Count > 0)
                {
                    _core.Save();
                    _core.Changes.Bump();
                }
                _watchdog.EnsureWatchdogLocked();
            }
            _core.Flush();
            _network.ReleaseNetwork(unblock);
        }

        /// <summary>
        /// Every <see cref="FabxConfig.SelfCheckMinutes"/> after <see cref="Start"/>: retires the decoys of real
        /// applications that appeared, plants missing decoys, picks up new guarded files (a new Chrome profile),
        /// re-arms the oplocks, restarts a watcher whose ETW session stopped, cleans up the actions (orphan
        /// firewall rules) and saves. Never runs twice at once; its errors go to the history.
        /// Without <see cref="Start"/> it leaves oplocks and watchers alone.
        /// </summary>
        /// <param name="wait">When one is running now: true waits for it and runs after it.</param>
        internal void SelfCheck(bool wait = false)
        {
            if (wait) Monitor.Enter(_selfCheckGate);
            else if (!Monitor.TryEnter(_selfCheckGate)) return;
            try
            {
                bool started;
                lock (_gate)
                {
                    if (_core.Disposed) return;
                    started = _core.Started;
                }

                _decoys.Renew();
                _realFiles.Resolve(_decoys.DecoyPaths);
                OnWatchedChanged();

                _watchers.TellLostEvents();   // before a stopped session, and its count, are replaced
                if (started)
                {
                    _watchers.RestartDeadWatchers();
                    _decoys.RefreshGuards();
                    _realFiles.UpdateRealGuards();
                }

                _network.SelfCheck();
                lock (_gate) _core.Save();
                _core.Flush();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                _core.Alert(new EngineAlert(Verdict.LogOnly, Reasons.SelfCheckError.With(e.GetType().Name, Reasons.ArgOf(e)), null, null, DateTime.UtcNow));
            }
            finally { Monitor.Exit(_selfCheckGate); }
        }

        internal static readonly TimeSpan RestartSoon = TimeSpan.FromSeconds(1);
        internal static readonly TimeSpan RestartInterval = TimeSpan.FromMinutes(1);

        /// <summary>A session that ends is replaced at once; one that keeps ending, once a minute.</summary>
        internal static TimeSpan RestartDelay(TimeSpan sinceLast) =>
            sinceLast < TimeSpan.Zero || sinceLast >= RestartInterval - RestartSoon ? RestartSoon : RestartInterval - sinceLast;

        /// <summary>Without its session FABX does not see who opens what: it does not wait for the next self-check.</summary>
        private void OnWatcherStopped()
        {
            lock (_gate)
            {
                if (_core.Disposed || _selfCheckTimer is null) return;   // still starting: the first self-check replaces it
                _restartTimer?.Dispose();
                _restartTimer = new Timer(_ =>
                {
                    lock (_gate) _restartedUtc = DateTime.UtcNow;
                    SelfCheck(wait: true);
                }, null, RestartDelay(DateTime.UtcNow - _restartedUtc), Timeout.InfiniteTimeSpan);
            }
        }

        /// <summary>The decoys FABX treats as decoys and the guarded real files that exist now (what the status reports).</summary>
        private (int Decoys, int GuardedFiles) Counts() => (_decoys.Planted.Count, _realFiles.Guarded.Paths.Count(System.IO.File.Exists));

        private void OnWatchedChanged()
        {
            _watchers.WatchAgain();
            _core.Changes.BumpIfOther(Counts());
        }

        /// <summary>Tells the user when the configuration or the saved state could not be used.</summary>
        internal void ReportStartupProblems()
        {
            if (_core.Options.ConfigError is { } config)
                _core.Alert(new EngineAlert(Verdict.AlertOnly, Reasons.ConfigProblem.With(config), null, null, DateTime.UtcNow));
            if (_core.LoadError is { } state)
                _core.Alert(new EngineAlert(Verdict.AlertOnly, state, null, null, DateTime.UtcNow));
        }

        // ---- what the service asks for ----

        /// <summary>Decides on one event and acts. <paramref name="who"/> null: the engine identifies the process itself.</summary>
        public void Handle(SecurityEvent e, ProcessIdentity? who) => _decider.Handle(e, who, null, null);

        /// <summary>"Es mío": see <see cref="GroupDecisions.Release(string, string)"/>.</summary>
        public GroupOutcome Release(string group, string? expectedSubjectPath) => _groups.Release(group, expectedSubjectPath);

        /// <summary>"Cerrar y poner en cuarentena": see <see cref="GroupDecisions.Close"/>.</summary>
        public GroupOutcome Close(string group) => _groups.Close(group);

        /// <summary>Forgets an approval: the program is asked about again.</summary>
        public bool RemoveApproval(string id) => _groups.RemoveApproval(id);

        /// <summary>The user's choice about the notices of new versions. The engine only keeps it: the tray is the one that looks.</summary>
        public void SetUpdateNotices(bool on)
        {
            lock (_gate)
            {
                if (_state.UpdateNoticesOff == !on) return;
                _state.UpdateNoticesOff = !on;
                _core.Save();
            }
            _core.Flush();
            _core.Changes.Bump();
            _core.Alert(new EngineAlert(Verdict.LogOnly, (on ? Reasons.UpdateNoticesOn : Reasons.UpdateNoticesOff).With(), null, null, DateTime.UtcNow));
        }

        /// <summary>"Devolver internet": see <see cref="ThiefNetwork.ReturnNetwork"/>.</summary>
        public bool ReturnNetwork(string path) => _network.ReturnNetwork(path);

        /// <summary>Waits for something the tray shows to change: see <see cref="ChangeSignal.WaitForChange"/>.</summary>
        public bool WaitForChange(long afterVersion, TimeSpan timeout) => _core.Changes.WaitForChange(afterVersion, timeout);

        /// <summary>A copy of what the tray shows: see <see cref="StatusReport.Status"/>.</summary>
        public EngineStatus Status(int? sessionId, bool capped = true)
        {
            // The version first: what is read next is at least as new, so a change in between is simply seen twice.
            var version = _core.Changes.Version;
            return _status.Status(version, Counts(), sessionId, capped);
        }

        /// <summary>True once <see cref="Dispose"/> has begun: <see cref="WaitForChange"/> then answers false at once, so a caller that loops must stop.</summary>
        public bool IsDisposed => _core.Stop.IsCancellationRequested;

        /// <summary>Idempotent. Frozen processes stay frozen; events still queued are dropped.</summary>
        public void Dispose()
        {
            lock (_gate)
            {
                if (_core.Disposed) return;
                _core.Disposed = true;
            }
            _core.Stop.Cancel();
            _core.Changes.Stop();
            Timer? timer, restart;
            lock (_gate) (timer, restart) = (_selfCheckTimer, _restartTimer);
            timer?.Dispose();
            restart?.Dispose();
            _watchdog.Dispose();
            lock (_selfCheckGate) { }   // a self-check running now finishes before the watchers go
            _decoys.Dispose();
            _realFiles.Dispose();
            _watchers.Dispose();
            _intake.StopAll();
            lock (_gate) _core.Save();
            _core.Flush();
        }

        // ---- for the tests: the parts, one by one, without the watchers ----

        internal FabxState CurrentState => _state;
        internal ProcessTree Tree => _core.Tree;
        internal IReadOnlyCollection<string> DecoyPaths => _decoys.DecoyPaths;
        internal void MigrateRemovedRules() => _upgrade.MigrateRemovedRules();
        internal void PrepareDecoys() => _decoys.PrepareDecoys();
        internal void RenewAndPrepareDecoys() => _decoys.RenewAndPrepareDecoys();
        internal GroupOutcome Release(string group) => _groups.Release(group, null);
        internal Func<int> FileEventsLost { get => _watchers.FileEventsLost; set => _watchers.FileEventsLost = value; }
        internal Func<string, bool> OwnerCheck { get => _groups.OwnerCheck; set => _groups.OwnerCheck = value; }
        /// <summary>The engine's lock, to check that disk access and actions never happen while it is held.</summary>
        internal object GateForTests => _gate;
        internal Func<DateTime> Clock { get => _decider.Clock; set => _decider.Clock = value; }
        internal bool WatchdogWithoutStart { get => _watchdog.WatchdogWithoutStart; set => _watchdog.WatchdogWithoutStart = value; }
        internal bool WatchdogRunning => _watchdog.WatchdogRunning;
        internal void WatchdogTick() => _watchdog.WatchdogTick();
        internal int IdentifyCount => _inspector.IdentifyCount;
        internal Func<int, DateTime, ProcessIdentity?> Capture { get => _inspector.Capture; set => _inspector.Capture = value; }
        internal void Handle(SecurityEvent e, ProcessIdentity? who, ProcessSnapshot? snapshot) => _decider.Handle(e, who, snapshot, null);
        internal void StartFilePool() => _intake.StartFilePool();
        internal void OnFileOpened(FileOpenEvent e) => _intake.OnFileOpened(e);
        internal void OnHeldOpen(SecurityEvent e) => _intake.OnHeldOpen(e);
        internal void OnProcessStarted(ProcessStarted e, string imageFileName) => _intake.OnProcessStarted(e, imageFileName);
        internal Task OnHeldFileBreak(string path, CancellationToken cancel) => _core.OnHeldFileBreak(path, cancel);
        internal bool IsRealFileHeld(string path) => _realFiles.IsRealFileHeld(path);

        /// <summary>Holds the guarded files as <see cref="Start"/> would, without the watchers.</summary>
        internal void GuardRealFilesWithoutStart()
        {
            _realFiles.Resolve(_decoys.DecoyPaths);
            lock (_gate) _core.FilesStarted = true;
            _realFiles.UpdateRealGuards();
        }
    }
}
