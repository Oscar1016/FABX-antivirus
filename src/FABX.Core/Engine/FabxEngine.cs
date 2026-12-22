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
    /// <item>Decoy and held real-file opens: an oplock holds the reader, so it is frozen on the watcher's thread and
    /// identified afterwards on a small pool (thawed again if the decision says it may go on). Identifying a padded
    /// 1 GB program can take longer than the hold, and the watcher's thread must not stop for it.</item>
    /// <item>The start of a program that must be held (an owner's exe name in a folder the user can write to) is frozen on
    /// the watcher's thread too, before the owner's files are let go, and goes to the pool.</item>
    /// <item>Other guarded-file opens go to the same pool, after held ones; other process starts go to one thread, in order.
    /// Their process is snapshotted when the event arrives, so a reader that exits at once is still identified.</item>
    /// </list>
    /// No program image is hashed while <c>_gate</c> is held; a decoy (1 MiB at most) only when it changed since FABX last saw it.
    /// </summary>
    public sealed partial class FabxEngine : IDisposable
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
        private readonly HashSet<(int Pid, DateTime Start)> _frozen = new();
        // Under _gate. Pending members the watchdog must not judge: FABX is thawing them (or tried to and failed), or it already dealt with them.
        private readonly HashSet<(int Pid, DateTime Start)> _unwatched = new();
        // Lock order: _netGate, then _gate. Never taken while holding _gate. Serializes making and removing a program's firewall rule.
        private readonly object _netGate = new();
        private readonly BlockingCollection<QueuedEvent> _fileQueue = new();
        private readonly BlockingCollection<QueuedEvent> _processQueue = new();
        private readonly CancellationTokenSource _stop = new();
        // Replaced whole, never changed in place: the ETW and oplock threads read it without the lock.
        private volatile IReadOnlyDictionary<string, PlantedDecoy> _decoys = new Dictionary<string, PlantedDecoy>(StringComparer.OrdinalIgnoreCase);
        // One per held file (decoys and real files): the oplock break waits until the open was handled.
        private readonly HoldSignals _holdSignals = new();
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
            List<PendingFreeze> gone;
            List<string> unblock;
            lock (_gate)
            {
                gone = _state.Pending.Where(p =>
                    ProcessIdentity.StartTimeOf(p.Pid) is not { } live || (live - p.StartTimeUtc).Duration() > SameStartTolerance).ToList();
                _state.Pending.RemoveAll(p => gone.Contains(p));
                foreach (var p in _state.Pending)
                {
                    _frozen.Add((p.Pid, p.StartTimeUtc));
                    _acted[(p.Pid, p.StartTimeUtc)] = FreezeRank;
                }
                unblock = ReleasablePathsLocked(gone);
                if (gone.Count > 0)
                {
                    Save();
                    Bump();
                }
                EnsureWatchdogLocked();
            }
            ReleaseNetwork(unblock);
        }

        /// <summary>Firewall rule of a group that ended and whose removal failed: the self-check retries it (see <see cref="FabxState.PendingUnblocks"/>).</summary>
        internal const string FreezeApprovalId = "freeze";

        /// <summary>The "approval" id of a firewall rule that the migration could not remove yet: the self-check retries it.</summary>
        internal const string MigrationApprovalId = "migration";

        /// <summary>
        /// An install upgraded from 0.2.0 has state and firewall rules made by rules that no longer exist (new unsigned programs
        /// lost their internet; unsigned programs run as administrator were frozen). On start: every network notice is lifted (its rule
        /// removed, the notice dropped), the frozen groups of kind <see cref="FreezeKind.AdminRun"/> are resumed and dropped, and any rule left in FABX's
        /// own firewall group that belongs to no notice goes too. Groups frozen for touching a decoy, a guarded file or a browser stay.
        /// Idempotent: with nothing to lift it does nothing and writes nothing.
        /// </summary>
        internal void MigrateRemovedRules()
        {
            List<NetworkNotice> notices;
            List<PendingFreeze> adminRun;
            bool hadQuarantinedHashes;
            lock (_gate)
            {
                notices = _state.NetworkNotices.ToList();
                adminRun = _state.Pending.Where(p => p.Kind == FreezeKind.AdminRun).ToList();
                hadQuarantinedHashes = _state.QuarantinedNetwork.Count > 0;
            }

            // The rules of programs a pending group left without internet belong to that group: they are not stray.
            HashSet<string> held;
            lock (_gate) held = PendingBlockedPathsLocked();

            // 1. The notices: rules off first, then the notices go whatever came of it (a rule that stays is retried by the self-check).
            var lifted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var notice in notices)
                foreach (var path in PathsOf(notice))
                    if (lifted.Add(path) && !held.Contains(path)) SafeUnblock(path);
            var stillBlocked = BlockedPathsNow();
            bool Cleared(string path) => stillBlocked != null && !stillBlocked.Contains(path, StringComparer.OrdinalIgnoreCase);
            foreach (var notice in notices)
            {
                var leftRules = PathsOf(notice).Where(p => !Cleared(p)).ToList();
                lock (_gate)
                {
                    _state.NetworkNotices.Remove(notice);
                    foreach (var path in leftRules)
                        if (!_state.PendingUnblocks.Any(u => SamePath(u.Path, path))) _state.PendingUnblocks.Add(new PendingUnblock { ApprovalId = MigrationApprovalId, Path = path });
                }
                SafeAlert(new EngineAlert(Verdict.LogOnly, $"FABX ya no deja sin internet a los programas por precaución: vuelve a tener internet: {notice.ImagePath}", IdentityOf(notice), null, DateTime.UtcNow));
            }

            // 2. Programs frozen for being unsigned and elevated: resumed and dropped (the others stay frozen, waiting for the user).
            var resumed = new List<PendingFreeze>();
            foreach (var member in adminRun)
            {
                // FABX thaws it itself: the watchdog must not take that for somebody else waking it.
                lock (_gate)
                {
                    _frozen.Remove((member.Pid, member.StartTimeUtc));
                    _unwatched.Add((member.Pid, member.StartTimeUtc));
                }
                if (!IsSameProcess(member) || SafeResumeFully(member)) resumed.Add(member);
                else lock (_gate) _frozen.Add((member.Pid, member.StartTimeUtc));
            }
            List<string> releasedPaths;
            lock (_gate)
            {
                foreach (var member in resumed)
                {
                    _state.Pending.Remove(member);
                    _unwatched.Remove((member.Pid, member.StartTimeUtc));
                    if (_state.Pending.Any(o => o.Pid == member.Pid && o.StartTimeUtc == member.StartTimeUtc)) continue;
                    _acted.Remove((member.Pid, member.StartTimeUtc));
                }
                releasedPaths = ReleasablePathsLocked(resumed);
            }
            ReleaseNetwork(releasedPaths);
            foreach (var member in resumed.Where(m => m.Role == MemberRole.Culprit || resumed.All(o => o.GroupKey != m.GroupKey)))
                SafeAlert(new EngineAlert(Verdict.LogOnly, $"ya no se congelan los programas sin firma que se ejecutan como administrador: reanudado {member.ImagePath}", IdentityOf(member), null, DateTime.UtcNow));

            // 3. A rule of FABX's group that no notice explains (the notices are gone now): off as well. Only the configured group is ever read.
            var strays = 0;
            lock (_gate) held = PendingBlockedPathsLocked();
            if (BlockedPathsNow() is { } blocked)
                foreach (var path in blocked.Distinct(StringComparer.OrdinalIgnoreCase))
                    if (!held.Contains(path) && SafeUnblock(path)) strays++;
            if (strays > 0)
                SafeAlert(new EngineAlert(Verdict.LogOnly, $"quitadas {strays} reglas del firewall de FABX que ya no corresponden a ningún aviso", null, null, DateTime.UtcNow));

            lock (_gate)
            {
                // Nothing marks a program "without internet" any more: what was remembered by hash must not freeze its shells.
                _state.QuarantinedNetwork.Clear();
                if (notices.Count > 0 || resumed.Count > 0 || hadQuarantinedHashes || strays > 0) Save();
            }
            if (notices.Count > 0 || resumed.Count > 0 || strays > 0) Bump();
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
            MigrateRemovedRules();
            lock (_gate) EnsureWatchdogLocked();
            RenewAndPrepareDecoys();
            _guarded = ResolveGuarded(_config, _options.Profiles, _decoys.Keys);
            BumpIfCountsChanged();

            _worker = new Thread(Work) { IsBackground = true, Name = "FABX engine" };
            _worker.Start();
            StartFilePool();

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
                OnProcessStarted(new ProcessStarted(e.Pid, e.ReceivedUtc, e.ParentPid), e.ImageFileName);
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

                try
                {
                    HashSet<string> keep;
                    lock (_gate) keep = PendingBlockedPathsLocked();
                    ApplySelfCheck(_actions.SelfCheck(keep));
                }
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
        internal void Handle(SecurityEvent e, ProcessIdentity? who, ProcessSnapshot? snapshot) => Handle(e, who, snapshot, null);

        /// <param name="held">The open comes from the file pool: its reader was already frozen (or not) when it arrived.</param>
        private void Handle(SecurityEvent e, ProcessIdentity? who, ProcessSnapshot? snapshot, HeldProcess? held)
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
                    // Starting a program has no consequence (0.3.0): an ordinary start is never hashed nor checked for a signature.
                    if (e is ProcessStarted started && !StartMatters(live, started.ParentPid)) return;
                    lock (_gate)
                        if (_acted.TryGetValue((live.Pid, live.StartTimeUtc), out var done) && done >= FreezeRank)
                        {
                            if (held?.Take() == true) SafeResume(live.Pid);   // frozen meanwhile by another event
                            return;
                        }
                    if (held is null && ShouldHoldWhileIdentifying(e, live)) preFrozen = SafeFreeze(live.Pid, live.StartTimeUtc);
                    identity = Identify(live, e.TimeUtc);
                    if (identity is null && (preFrozen || held?.Take() == true)) { SafeResume(live.Pid); preFrozen = false; }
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
            var parentFrozen = isStart && IsParentFrozen(identity);

            var toBlock = new List<ProcessIdentity>();
            if (held?.Take() == true) preFrozen = true;
            string? retire;
            GuardedFileSpec? disarm;
            try { (retire, disarm) = DecideAndAct(e, identity, preFrozen, gone, parentFrozen, toBlock); }
            catch
            {
                if (preFrozen) held?.Hold();   // no decision: the pool undoes the pre-freeze
                throw;
            }
            // A thief that is caught also loses its internet at once (a firewall call, so never under the lock).
            if (toBlock.Count > 0) CutNetwork(toBlock);
            // The owner itself is reading its file: it is open now, so its files are no longer held.
            if (disarm is not null) _realGuards?.Disarm(disarm);
            if (retire is not null) RetireDecoyAt(retire);
        }

        /// <returns>A decoy path to retire and real files to let go of, once the lock is released.</returns>
        private (string? Retire, GuardedFileSpec? Disarm) DecideAndAct(SecurityEvent e, ProcessIdentity identity, bool preFrozen, bool gone, bool parentFrozen, List<ProcessIdentity> toBlock)
        {
            lock (_gate)
            {
                var key = (identity.Pid, identity.StartTimeUtc);
                _acted.TryGetValue(key, out var done);
                if (done >= FreezeRank)
                {
                    if (preFrozen) SafeResume(identity.Pid);   // frozen meanwhile by another event: undo our extra suspend
                    return (null, null);
                }

                var decision = _decisions.Decide(e, identity, _state, DateTime.UtcNow);
                PendingFreeze? joined = null;
                if (parentFrozen && !IsNeverFreeze(identity))
                {
                    decision = new Decision(Verdict.Freeze, "hijo de un proceso congelado");
                    joined = PendingOf(identity.ParentPid);
                }
                if (gone) decision = AfterExit(decision);
                decision = QuietRepeatedSignedAlert(e, identity, decision);
                // Every decoy the real application opens is retired, even when its alert is not repeated.
                var retire = decision.RetireDecoy && e is DecoyOpened opened ? opened.Path : null;
                var disarm = decision.Verdict == Verdict.Ignore && e is GuardedFileOpened g && ProcessRules.IsOwner(g.Spec, identity) ? g.Spec : null;

                if (decision.Verdict == Verdict.Ignore)
                {
                    if (preFrozen) SafeResume(identity.Pid);
                    return (retire, disarm);
                }
                // One action and one alert per process and level: a burst of 50 decoy opens is one freeze.
                var rank = RankOf(decision.Verdict);
                if (done >= rank)
                {
                    if (preFrozen) SafeResume(identity.Pid);
                    return (retire, disarm);
                }
                if (_acted.Count > MaxRemembered) _acted.Clear();
                _acted[key] = rank;
                if (rank == FreezeRank)
                {
                    Freeze(e, decision, identity, preFrozen, toBlock, joined);
                    return (retire, disarm);
                }
                if (preFrozen) SafeResume(identity.Pid);
                SafeAlert(new EngineAlert(decision.Verdict, decision.Reason, identity, ResourceOf(e), DateTime.UtcNow));
                return (retire, disarm);
            }
        }

        private static readonly TimeSpan SignedAlertInterval = TimeSpan.FromHours(24);

        /// <summary>Tests only: the time the once-a-day rule of signed warnings goes by.</summary>
        internal Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;
        // Under _gate. Who + what: the same signed program touching the same secret warns the user once a day.
        private readonly Dictionary<string, DateTime> _signedAlerts = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// A warning about a validly signed program is shown to the tray at most once every 24 hours per program and resource; the
        /// repeats are only written to the history. Under <c>_gate</c>.
        /// </summary>
        private Decision QuietRepeatedSignedAlert(SecurityEvent e, ProcessIdentity who, Decision decision)
        {
            if (!decision.SignedProgram || decision.Verdict != Verdict.AlertOnly) return decision;
            var program = who.Sha256.Length > 0 ? who.Sha256 : (who.Signature.Signer ?? "") + "|" + ExeNameOf(who.ImagePath);
            var key = program + "|" + (ResourceOf(e) ?? e.GetType().Name);
            var now = Clock();
            if (_signedAlerts.TryGetValue(key, out var last) && now - last < SignedAlertInterval)
                return decision with { Verdict = Verdict.LogOnly };
            if (_signedAlerts.Count > MaxRemembered) _signedAlerts.Clear();
            _signedAlerts[key] = now;
            return decision;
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

        /// <summary>The decoys of an older FABX are renewed (see <see cref="RenewDecoys"/>), then the missing ones are planted.</summary>
        internal void RenewAndPrepareDecoys()
        {
            RenewDecoys();
            PrepareDecoys();
        }

        /// <summary>
        /// A state from before <see cref="FabxState.CurrentDecoyGeneration"/> holds decoys made from the first fixed templates, dated on
        /// installation day: every intact decoy FABX created is retired (<see cref="DecoyPlanter.RetireAll"/> deletes only what still has
        /// the recorded hash, and FABX's own empty folders), and <see cref="PrepareDecoys"/> then plants them again. What could not be retired
        /// (in use) stays, the generation stays too, and the next start tries again. Only at start, before the watchers.
        /// </summary>
        internal void RenewDecoys()
        {
            int retired;
            lock (_gate)
            {
                if (_state.DecoyGeneration >= FabxState.CurrentDecoyGeneration) return;
                retired = DecoyPlanter.RetireAll(_state).Removed.Count;
                if (_state.Inventory.Count == 0) _state.DecoyGeneration = FabxState.CurrentDecoyGeneration;
                Save();
            }
            if (retired > 0) SafeAlert(new EngineAlert(Verdict.LogOnly, $"cebos renovados: {retired}", null, null, DateTime.UtcNow));
        }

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
            foreach (var path in planted.Keys) _holdSignals.Watch(path);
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
        /// <param name="keepRules">The program's file is still there after a group closed because somebody woke it: its firewall rule stays (nothing is unblocked).</param>
        private void FinishGroup(string group, IReadOnlyCollection<PendingFreeze> done, bool keepRules = false)
        {
            List<string> unblock;
            lock (_gate)
            {
                foreach (var p in done) _state.Pending.Remove(p);
                foreach (var p in done)
                {
                    // A process frozen again into another group meanwhile keeps its entries.
                    if (_state.Pending.Any(o => o.Pid == p.Pid && o.StartTimeUtc == p.StartTimeUtc)) continue;
                    _frozen.Remove((p.Pid, p.StartTimeUtc));
                    _acted.Remove((p.Pid, p.StartTimeUtc));
                    _unwatched.Remove((p.Pid, p.StartTimeUtc));
                }
                unblock = keepRules ? new List<string>() : ReleasablePathsLocked(done);
                _deciding.Remove(group);
                Save();
                Bump();
            }
            ReleaseNetwork(unblock);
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
                        // Some of its threads may run by now: it is not the watchdog's to judge any more.
                        lock (_gate) { _frozen.Add((p.Pid, p.StartTimeUtc)); _unwatched.Add((p.Pid, p.StartTimeUtc)); }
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
                var (outcome, _) = EndAndQuarantine(members, done);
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
        /// Ends every member that is still the same process (the culprit first) and moves the file <see cref="ChooseFile"/> chose to the
        /// quarantine. Shared by "Cerrar" and by the watchdog. <paramref name="done"/> gets the members that are gone now.
        /// </summary>
        /// <returns>What happened to the file, for the history, and whether it was moved.</returns>
        private (string Outcome, bool Moved) EndAndQuarantine(List<PendingFreeze> members, List<PendingFreeze> done)
        {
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
            var movedFile = false;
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
                {
                    movedFile = true;
                    lock (_gate)
                        _state.QuarantinedFiles.Add(new QuarantinedFile { OriginalPath = file.ImagePath, Sha256 = file.Sha256, StoredAs = moved.StoredAs ?? "", TimeUtc = DateTime.UtcNow });
                }
            }
            return (outcome, movedFile);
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
                    // A group that is still frozen needs its rule: when that group ends it asks for the removal again.
                    if (PendingBlockedPathsLocked().Contains(item.Path)) { _state.PendingUnblocks.Remove(item); continue; }
                    attempt = (item.ApprovalId is MigrationApprovalId or FreezeApprovalId || _state.Approvals.Any(a => a.Id == item.ApprovalId)) && !BelongsToUnapprovedProgram(item.Path);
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

        /// <summary>Under <c>_gate</c>: whether a notice of that path belongs to a program that is not approved for internet.</summary>
        private bool BelongsToUnapprovedProgram(string path)
        {
            if (_state.NetworkNotices.Any(n => PathsOf(n).Contains(path, StringComparer.OrdinalIgnoreCase) && !Approvals.IsApproved(_state, ApprovalKind.Network, IdentityOf(n), null)))
                return true;
            return false;
        }

        /// <summary>Under <c>_gate</c>: the rule of this path is gone, so its notice goes too (when nothing else is left of it).</summary>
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
                if (sessionId is { } wanted && notice.SessionId != wanted && notice.SessionId > 0) return false;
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
            }
            // Enumerating and reading image paths is slow, so it is outside the lock; nothing is hashed.
            foreach (var live in RunningFinder(paths))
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
                List<string> unblock;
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
                        _unwatched.Remove((p.Pid, p.StartTimeUtc));
                    }
                    unblock = ReleasablePathsLocked(dropped);
                    if (removed > 0) Save();
                }
                Bump();
                ReleaseNetwork(unblock);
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

        /// <summary>How "Cerrar" finds the running processes of a program by path. Tests replace it to play processes that do not exist.</summary>
        internal Func<IReadOnlyCollection<string>, List<(int Pid, DateTime Start)>> RunningFinder { get; set; } = RunningFrom;

        /// <summary>The running processes (never FABX itself) whose image is one of <paramref name="paths"/>, each with its own start time.</summary>
        internal static List<(int Pid, DateTime Start)> RunningFrom(IReadOnlyCollection<string> paths)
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

        // ---- a caught thief loses its internet while its group is frozen -------------------

        private bool CanCutNetwork(ProcessIdentity who) => who.ImagePath.Length > 0 && who.Pid > 4 && !IsNeverFreezeImage(who.ImagePath);

        /// <summary>
        /// A firewall rule is per program path: for a program the whole PC shares it would cut every copy (all of Chrome when a browser
        /// was driven, all of PowerShell when a script was the thief). Only the thief's own program, in a folder the user can write to,
        /// gets a rule; any other loses the connections of its frozen process only.
        /// </summary>
        private bool BlocksByPath(ProcessIdentity who) =>
            PathRules.IsUserWritable(who.ImagePath) && !ProcessRules.IsBrowser(_config, who) && !ProcessRules.IsScriptHost(_config, who);

        private void SafeCutConnections(ProcessIdentity who)
        {
            int cut;
            try { cut = _actions.CutConnections(who.Pid); }
            catch (Exception e) when (e is not OutOfMemoryException) { return; }
            if (cut > 0) SafeAlert(new EngineAlert(Verdict.LogOnly, $"cortadas {cut} conexiones de {ExeNameOf(who.ImagePath)}", who, null, DateTime.UtcNow));
        }

        private NetworkQuarantineResult SafeQuarantineNetwork(ProcessIdentity who)
        {
            try { return _actions.QuarantineNetwork(who); }
            catch (Exception e) when (e is not OutOfMemoryException) { return NetworkQuarantineResult.Failed; }
        }

        /// <summary>Under <c>_gate</c>: the program paths whose firewall rule a pending member asked for.</summary>
        private HashSet<string> PendingBlockedPathsLocked() =>
            new(_state.Pending.Where(p => p.NetworkBlocked && p.ImagePath.Length > 0).Select(p => p.ImagePath), StringComparer.OrdinalIgnoreCase);

        /// <summary>Under <c>_gate</c>: the rules of the removed members that no member still pending needs (a path two groups share goes when both end).</summary>
        private List<string> ReleasablePathsLocked(IEnumerable<PendingFreeze> removed)
        {
            var held = PendingBlockedPathsLocked();
            return removed.Where(m => m.NetworkBlocked && m.ImagePath.Length > 0).Select(m => m.ImagePath)
                .Distinct(StringComparer.OrdinalIgnoreCase).Where(path => !held.Contains(path)).ToList();
        }

        /// <summary>
        /// Cuts the internet of the culprit (and the launcher) of a group that was just frozen: a firewall rule for its image plus
        /// its open connections. This is not precaution: somebody can wake a frozen thief, and one that opened a socket before touching
        /// the secret could still send. Never under <c>_gate</c> (it calls the firewall).
        /// </summary>
        private void CutNetwork(IReadOnlyList<ProcessIdentity> targets)
        {
            foreach (var who in targets)
            {
                if (!BlocksByPath(who))
                {
                    SafeCutConnections(who);
                    continue;
                }
                var name = ExeNameOf(who.ImagePath);
                NetworkQuarantineResult result;
                string? stale = null;
                lock (_netGate)
                {
                    result = SafeQuarantineNetwork(who);
                    if (result is NetworkQuarantineResult.Blocked or NetworkQuarantineResult.NotEnforcing)
                    {
                        lock (_gate)
                        {
                            var members = _state.Pending.Where(m => m.Pid == who.Pid && m.StartTimeUtc == who.StartTimeUtc && m.Role != MemberRole.Child).ToList();
                            foreach (var m in members) m.NetworkBlocked = true;
                            if (members.Count > 0) Save();
                            // The group was decided while the rule was being made: nobody will remove it later.
                            else if (!PendingBlockedPathsLocked().Contains(who.ImagePath)) stale = who.ImagePath;
                        }
                        if (stale is not null) SafeUnblock(stale);
                    }
                }
                switch (result)
                {
                    case NetworkQuarantineResult.Blocked:
                        if (stale is null) SafeAlert(new EngineAlert(Verdict.LogOnly, $"{name}: sin internet mientras siga congelado", who, null, DateTime.UtcNow));
                        break;
                    case NetworkQuarantineResult.NotEnforcing:
                        if (stale is null)
                            SafeAlert(new EngineAlert(Verdict.LogOnly, $"{name}: sin internet mientras siga congelado, pero el firewall de Windows está apagado o lo controla otro programa: la regla no se aplica", who, null, DateTime.UtcNow));
                        break;
                    case NetworkQuarantineResult.Failed:
                        SafeAlert(new EngineAlert(Verdict.LogOnly, $"no se pudo dejar sin internet a {name}", who, null, DateTime.UtcNow));
                        break;
                }
            }
        }

        /// <summary>
        /// Gives the internet back to programs whose group ended (never under <c>_gate</c>). A rule that cannot be removed now goes to
        /// <see cref="FabxState.PendingUnblocks"/>, and the self-check retries it.
        /// </summary>
        private void ReleaseNetwork(IReadOnlyCollection<string> paths)
        {
            if (paths.Count == 0) return;
            List<string> left;
            lock (_netGate)
            {
                // Taken again under the net lock: a group that froze the same program meanwhile needs its rule.
                lock (_gate)
                {
                    var held = PendingBlockedPathsLocked();
                    paths = paths.Where(p => !held.Contains(p)).ToList();
                }
                foreach (var path in paths) SafeUnblock(path);
                var stillBlocked = BlockedPathsNow();
                // Unknown is not empty: when the firewall cannot be asked, nothing is called removed.
                left = paths.Where(p => stillBlocked is null || stillBlocked.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList();
            }
            if (paths.Count == 0) return;
            lock (_gate)
            {
                foreach (var path in left)
                    if (!_state.PendingUnblocks.Any(u => SamePath(u.Path, path))) _state.PendingUnblocks.Add(new PendingUnblock { ApprovalId = FreezeApprovalId, Path = path });
                if (left.Count > 0) Save();
            }
            foreach (var path in paths)
                SafeAlert(new EngineAlert(Verdict.LogOnly,
                    left.Contains(path, StringComparer.OrdinalIgnoreCase)
                        ? $"{ExeNameOf(path)}: no se pudo quitar su regla del firewall; se reintentará en la próxima comprobación"
                        : $"{ExeNameOf(path)}: vuelve a tener internet (su grupo ya no está congelado)",
                    null, null, DateTime.UtcNow));
        }

        // ---- nobody can wake a frozen thief ------------------------------------------------

        private static readonly TimeSpan WatchdogInterval = TimeSpan.FromMilliseconds(250);
        private readonly object _watchdogGate = new();
        private Timer? _watchdogTimer;

        /// <summary>Tests only: run the watchdog's timer although <see cref="Start"/> was not called.</summary>
        internal bool WatchdogWithoutStart { get; set; }

        internal bool WatchdogRunning { get { lock (_gate) return _watchdogTimer is not null; } }

        /// <summary>Under <c>_gate</c>: starts the watchdog's timer when there is something to watch (and stops being needed once empty: see <see cref="WatchdogTick"/>).</summary>
        private void EnsureWatchdogLocked()
        {
            if (_watchdogTimer is not null || _disposed || !(_started || WatchdogWithoutStart) || _state.Pending.Count == 0) return;
            _watchdogTimer = new Timer(_ => WatchdogTick(), null, WatchdogInterval, WatchdogInterval);
        }

        /// <summary>
        /// Every 250 ms while something is frozen: checks that each pending member is still frozen. NtSuspendProcess can be undone by any
        /// program of the same user (NtResumeProcess); a member that FABX did not thaw and that runs again was woken by somebody, which is
        /// proof of malice: the group is ended at once (<see cref="CloseWoken"/>). Members FABX is deciding on or thawing itself, and processes
        /// that are gone, are not judged. Never calls the actions under <c>_gate</c>.
        /// </summary>
        internal void WatchdogTick()
        {
            if (!Monitor.TryEnter(_watchdogGate)) return;
            try
            {
                List<PendingFreeze> members;
                lock (_gate)
                {
                    if (_disposed) return;
                    if (_state.Pending.Count == 0)
                    {
                        _watchdogTimer?.Dispose();
                        _watchdogTimer = null;
                        return;
                    }
                    members = _state.Pending.Where(p => !_deciding.Contains(p.GroupKey) && !_unwatched.Contains((p.Pid, p.StartTimeUtc))).ToList();
                }
                var seen = new HashSet<(int, DateTime)>();
                var woken = new List<PendingFreeze>();
                foreach (var m in members)
                {
                    if (!seen.Add((m.Pid, m.StartTimeUtc)) || woken.Any(w => w.GroupKey == m.GroupKey)) continue;
                    if (!IsSameProcess(m) || SafeIsFrozen(m)) continue;
                    // A thread that was being created while the process was suspended reads as running for an instant: look once more.
                    Thread.Sleep(25);
                    if (!IsSameProcess(m) || SafeIsFrozen(m)) continue;
                    lock (_gate)
                        if (_deciding.Contains(m.GroupKey) || _unwatched.Contains((m.Pid, m.StartTimeUtc)) || !_state.Pending.Contains(m)) continue;
                    woken.Add(m);
                }
                foreach (var m in woken) CloseWoken(m);
            }
            catch (Exception e) when (e is not OutOfMemoryException) { OnWatcherError(e); }
            finally { Monitor.Exit(_watchdogGate); }
        }

        private bool SafeIsFrozen(PendingFreeze p)
        {
            try { return _actions.IsFrozen(p.Pid, p.StartTimeUtc); }
            catch (Exception e) when (e is not OutOfMemoryException) { return true; }   // nothing proves it was woken
        }

        /// <summary>
        /// Somebody thawed a frozen member: its whole group is ended at once, as "Cerrar y poner en cuarentena" would (the culprit's file goes
        /// to the quarantine when that button would move it), and the tray is told. The program's internet rule goes with its file; if the
        /// file stayed, the rule stays too.
        /// </summary>
        private void CloseWoken(PendingFreeze woken)
        {
            var members = ClaimGroup(woken.GroupKey);
            if (members is null) return;   // decided meanwhile
            var done = new List<PendingFreeze>();
            var moved = false;
            try
            {
                var culprit = members.FirstOrDefault(p => p.Role == MemberRole.Culprit) ?? members[0];
                string outcome;
                (outcome, moved) = EndAndQuarantine(members, done);
                var left = members.Count - done.Count;
                var name = NameOf(woken);
                SafeAlert(new EngineAlert(Verdict.AlertOnly,
                    $"Otro programa intentó descongelar a {name}: lo he cerrado" + (moved ? " y he puesto su archivo en cuarentena" : ""),
                    IdentityOf(woken), culprit.Resource, DateTime.UtcNow));
                SafeAlert(new EngineAlert(Verdict.LogOnly,
                    $"{name} fue descongelado por otro programa: grupo de {NameOf(culprit)} cerrado ({done.Count} de {members.Count} procesos): {outcome}"
                    + (moved ? "" : "; su regla de internet se mantiene")
                    + (left > 0 ? $"; {left} no se pudieron cerrar" : ""),
                    IdentityOf(culprit), culprit.Resource, DateTime.UtcNow));
                // What could not be ended is not judged again every 250 ms.
                lock (_gate)
                    foreach (var p in members.Except(done)) _unwatched.Add((p.Pid, p.StartTimeUtc));
            }
            finally { FinishGroup(woken.GroupKey, done, keepRules: !moved); }
        }

        // ---- approvals and the status snapshot -------------------------------------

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
        /// Windows session (or whose session is unknown, -1, or 0, the services'); with null, everything. The tray-level actions use the same
        /// visibility: an id that is not in <c>Status(session)</c> is not the client's to decide.
        /// </summary>
        /// <param name="capped">False: nothing is left out (the service looks up an id with it; the tray's copy is capped, see <see cref="MaxStatusGroups"/>).</param>
        public EngineStatus Status(int? sessionId, bool capped = true)
        {
            // The version first: what is read next is at least as new, so a change in between is simply seen twice.
            long version;
            lock (_changed) version = _version;
            var status = new EngineStatus { Version = version, EngineId = _engineId };
            (status.Decoys, status.GuardedFiles) = CurrentCounts();
            bool Visible(int session) => sessionId is not { } wanted || session == wanted || session <= 0;
            var folders = new List<(NetworkNoticeView View, string Path)>();
            var moves = new Dictionary<FrozenGroupView, string>();
            lock (_gate)
            {
                // No learning period and no switch any more (the fields stay for the wire): freezing is always on.
                status.FreezingEnabled = true;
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
            Timer? watchdog;
            lock (_gate) { timer = _selfCheckTimer; watchdog = _watchdogTimer; _watchdogTimer = null; }
            timer?.Dispose();
            watchdog?.Dispose();
            lock (_watchdogGate) { }   // a tick running now finishes before the watchers go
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
            StopFilePool();
            lock (_gate) Save();
        }

        // ---- events ----------------------------------------------------------------------

        private void OnFileOpened(FileOpenEvent e)
        {
            if (_decoys.TryGetValue(e.Path, out var planted))
            {
                OnHeldOpen(new DecoyOpened(e.Pid, e.ReceivedUtc, e.Path, planted.Spec.Label, planted.Spec));
                return;
            }
            var spec = _guarded.Match(e.Path);
            if (spec is null) return;
            if (_realGuards?.IsGuarded(e.Path) == true)
            {
                // Held by its oplock while its application is closed: decided at once, like a decoy, and frozen
                // while it is identified unless it has the name of the file's own application (which must not wait).
                OnHeldOpen(new GuardedFileOpened(e.Pid, e.ReceivedUtc, e.Path, spec, Held: true));
                return;
            }
            Enqueue(_fileQueue, new QueuedEvent(new GuardedFileOpened(e.Pid, e.ReceivedUtc, e.Path, spec), ProcessIdentity.Peek(e.Pid)));
        }

        // The oplock holds whoever opened the file until this returns: wait until that open was handled
        // (and the reader frozen), or until the hold time runs out. An open FABX received well before the
        // break was someone else's and does not end the hold (HoldSignals).
        internal Task OnHeldFileBreak(string path, CancellationToken cancel)
        {
            _holdSignals.WaitForOpener(path, DateTime.UtcNow, Math.Max(100, _config.HoldTimeoutMs - 100), cancel);
            return Task.CompletedTask;
        }

        private void Enqueue(BlockingCollection<QueuedEvent> queue, QueuedEvent item)
        {
            if (_stop.IsCancellationRequested) return;
            try { queue.Add(item); }
            catch (InvalidOperationException) { /* stopping */ }
        }

        private void Work()
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    var item = _processQueue.Take(_stop.Token);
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
            Interlocked.Increment(ref _identifyCount);
            lock (_gate)
                if (_identities.TryGetValue((live.Pid, live.StartTimeUtc), out var known)) return known;
            var identity = Capture(live.Pid, eventTimeUtc);
            if (identity is null) return null;
            Remember(identity);
            return identity;
        }

        private ProcessIdentity IdentifyFromImage(ProcessSnapshot snapshot)
        {
            Interlocked.Increment(ref _identifyCount);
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
                _frozen.RemoveWhere(k => k.Pid == pid);
                _unwatched.RemoveWhere(k => k.Pid == pid);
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

        private bool IsParentFrozen(ProcessIdentity who) => IsParentFrozen(who.ParentPid, who.StartTimeUtc);

        private bool IsParentFrozen(int parentPid, DateTime childStartUtc)
        {
            var parent = ProcessIdentity.Peek(parentPid);
            if (parent is null || parent.StartTimeUtc > childStartUtc) return false;
            lock (_gate) return _frozen.Contains((parent.Pid, parent.StartTimeUtc));
        }

        /// <summary>
        /// Whether a process start needs to be identified at all, decided from what is cheap to read (image path, parent): the program
        /// is a configured browser (by exe name), has the exe name of a guarded file's owner (the impostor check), or its parent is frozen.
        /// Every other start is none of FABX's business.
        /// </summary>
        private bool StartMatters(ProcessSnapshot live, int parentPid)
        {
            var exe = ExeNameOf(live.ImagePath);
            if (exe.Length > 0)
            {
                if (_config.Browsers.Any(b => string.Equals(b, exe, StringComparison.OrdinalIgnoreCase))) return true;
                if (OwnerSpecs(exe).Count > 0) return true;
            }
            return IsParentFrozen(parentPid, live.StartTimeUtc);
        }

        /// <summary>Tests only: how many times the engine has asked for a process to be identified (hashed and its signature checked, or found in its cache).</summary>
        internal int IdentifyCount => Volatile.Read(ref _identifyCount);
        private int _identifyCount;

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
                // A program from a folder the user can write to, with the exe name of a guarded file's application
                // (chrome.exe, Discord.exe...): its start let go of that application's files at once, so it waits
                // until it is identified; an impostor gets the files held again (NoteImpostor) before it runs on.
                // Other starts are never held: starting a program has no consequence (0.3.0).
                ProcessStarted => PathRules.IsUserWritable(live.ImagePath) && OwnerSpecs(ExeNameOf(live.ImagePath)).Count > 0,
                _ => false,
            };
        }

        private static string ExeNameOf(string imagePath)
        {
            try { return Path.GetFileName(imagePath); }
            catch (ArgumentException) { return ""; }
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

        /// <param name="joined">The pending of the frozen parent: the process joins its group instead of starting one.</param>
        private void Freeze(SecurityEvent e, Decision decision, ProcessIdentity who, bool preFrozen, List<ProcessIdentity> toBlock, PendingFreeze? joined = null)
        {
            var now = DateTime.UtcNow;
            var key = (who.Pid, who.StartTimeUtc);
            var culpritFrozen = preFrozen || _frozen.Contains(key) || SafeFreeze(who.Pid, who.StartTimeUtc);
            if (!culpritFrozen)
            {
                // Refused (explorer, a critical process) or gone: its children are left alone too.
                SafeAlert(new EngineAlert(decision.Verdict, decision.Reason + " (no se pudo congelar)", who, ResourceOf(e), now));
                return;
            }
            _frozen.Add(key);
            FreezeGroup group;
            MemberRole role;
            if (joined is not null)
            {
                group = new FreezeGroup(joined.GroupKey, joined.Kind, joined.Resource, joined.ResourceLabel);
                role = MemberRole.Child;
            }
            else
            {
                group = new FreezeGroup($"{who.Pid}-{who.StartTimeUtc.Ticks}", KindOf(e, decision), ResourceOf(e), LabelOf(e));
                role = MemberRole.Culprit;
            }
            AddPending(who.Pid, who.StartTimeUtc, who.ImagePath, decision.Reason, now, group, role, who);
            if (role == MemberRole.Culprit && CanCutNetwork(who)) toBlock.Add(who);

            if (!Tree.TryGetParent(who.Pid, out _)) Tree.Started(who.Pid, who.ParentPid, who.StartTimeUtc);
            FreezeDescendants(who.Pid, $"hijo del proceso {who.Pid}: {decision.Reason}", now, group);

            // The program that launched the browser to drive it is the real culprit (§5.3).
            if (decision.IncludeParent && e is ProcessStarted { Parent: { } parent } && CanFreezeParent(parent))
            {
                var parentKey = (parent.Pid, parent.StartTimeUtc);
                if (_frozen.Contains(parentKey) || SafeFreeze(parent.Pid, parent.StartTimeUtc))
                {
                    if (_frozen.Add(parentKey))
                    {
                        AddPending(parent.Pid, parent.StartTimeUtc, parent.ImagePath, $"lanzó el proceso {who.Pid}: {decision.Reason}", now, group, MemberRole.Launcher, parent);
                        if (CanCutNetwork(parent)) toBlock.Add(parent);
                    }
                    _acted[parentKey] = FreezeRank;
                    if (!Tree.TryGetParent(parent.Pid, out _)) Tree.Started(parent.Pid, parent.ParentPid, parent.StartTimeUtc);
                    FreezeDescendants(parent.Pid, $"hijo del proceso {parent.Pid}: {decision.Reason}", now, group);
                }
            }
            Save();
            Bump();
            SafeAlert(new EngineAlert(decision.Verdict, decision.Reason, who, ResourceOf(e), now));
        }

        // Every descendant the tree saw start, except Windows processes that are never frozen.
        private void FreezeDescendants(int rootPid, string reason, DateTime now, FreezeGroup group)
        {
            foreach (var pid in Tree.Descendants(rootPid))
            {
                // Only the process the tree saw start: a child that exited may have left its PID to another.
                if (!Tree.TryGetStart(pid, out var treeStart) || ProcessIdentity.Peek(pid) is not { } child) continue;
                if ((child.StartTimeUtc - treeStart).Duration() > SameStartTolerance) continue;
                if (IsNeverFreezeImage(child.ImagePath) || _frozen.Contains((pid, child.StartTimeUtc))) continue;
                if (!SafeFreeze(pid, child.StartTimeUtc)) continue;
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

        /// <param name="identity">Who it is, when already identified; else what the engine remembers of it (no hashing under the lock).</param>
        private void AddPending(int pid, DateTime start, string imagePath, string reason, DateTime now, FreezeGroup group, MemberRole role, ProcessIdentity? identity)
        {
            if (identity is null) _identities.TryGetValue((pid, start), out identity);
            _state.Pending.Add(new PendingFreeze
            {
                Pid = pid, StartTimeUtc = start, ImagePath = imagePath, Reason = reason, FrozenUtc = now,
                Group = group.Id, Kind = group.Kind, Role = role, Resource = group.Resource, ResourceLabel = group.Label,
                Sha256 = identity?.Sha256 ?? "", Signer = identity?.Signature.Signer,
                SignatureState = identity?.Signature.State.ToString() ?? "",
                SessionId = Fabx.Core.Native.NativeMethods.ProcessIdToSessionId((uint)pid, out var session) ? (int)session : -1,
            });
            EnsureWatchdogLocked();
        }

        private static FreezeKind KindOf(SecurityEvent e, Decision decision) =>
            decision.IncludeParent ? FreezeKind.BrowserDebug
            : e is DecoyOpened ? FreezeKind.Decoy
            : e is GuardedFileOpened ? FreezeKind.GuardedFile
            : FreezeKind.Other;

        private static string? LabelOf(SecurityEvent e) => e switch
        {
            DecoyOpened d => d.Label,
            GuardedFileOpened g => g.Spec.Label,
            _ => null,
        };

        private bool SafeFreeze(int pid, DateTime startUtc)
        {
            try { return _actions.Freeze(new[] { new Fabx.Core.Freezing.ProcessKey(pid, startUtc) }); }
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
            Verdict.Freeze => new Decision(Verdict.AlertOnly, d.Reason + " (el proceso ya había terminado; no se pudo congelar)", SignedProgram: d.SignedProgram),
            _ => d,
        };

        private static int RankOf(Verdict v) => v switch
        {
            Verdict.LogOnly => 1,
            Verdict.AlertOnly => 2,
            Verdict.Freeze => FreezeRank,
            _ => 0,
        };

        private static string? ResourceOf(SecurityEvent e) => e switch
        {
            DecoyOpened d => d.Path,
            GuardedFileOpened g => g.Path,
            _ => null,
        };

        private sealed record FreezeGroup(string Id, FreezeKind Kind, string? Resource, string? Label);

        /// <param name="Held">A held open: its reader, and the further opens of that process waiting behind this one.</param>
        private sealed record QueuedEvent(SecurityEvent Event, ProcessSnapshot? Snapshot, HeldProcess? Held = null);

        /// <param name="Root">FABX's highest folder for this decoy, if it created one.</param>
        /// <param name="RealAppPrefixes">Folders (markers and root) a program of the real application runs from.</param>
        private sealed record PlantedDecoy(string Path, DecoySpec Spec, string? Root, IReadOnlyList<string> RealAppPrefixes);

    }
}
