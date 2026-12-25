using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Fabx.Core.Config;
using Fabx.Core.Localization;
using Fabx.Core.Oplocks;
using Fabx.Core.Rules;
using Fabx.Core.State;

namespace Fabx.Core.Engine
{
    /// <summary>
    /// What the parts of the engine share: the saved state and the lock that guards it, what is known of each process, the alerts and the
    /// version the tray waits for. It decides nothing.
    /// </summary>
    /// <remarks>
    /// Lock order: a part's own lock first, then <see cref="Gate"/>. Under it nothing waits: no file is hashed or written, no firewall is asked, no
    /// other part's lock is taken.
    /// </remarks>
    internal sealed class EngineCore
    {
        /// <summary>The strongest thing done about a process (see <see cref="KnownProcesses.RankOf"/>).</summary>
        public const int FreezeRank = 4;
        private static readonly TimeSpan ErrorInterval = TimeSpan.FromMinutes(1);

        private readonly StateStore _store;
        private readonly AlertList _recent = new();
        private readonly StateWriter _writer;
        private DateTime _lastError = DateTime.MinValue;

        /// <param name="write">Tests only: what puts the state on disk.</param>
        public EngineCore(FabxConfig config, StateStore store, IEngineActions actions, EngineOptions options, Action<byte[]>? write = null)
        {
            Config = config;
            Options = options;
            _store = store;
            Act = new SafeActions(actions);
            State = store.Load();
            _writer = new StateWriter(write ?? store.Write, NotSaved);
        }

        public FabxConfig Config { get; }
        public EngineOptions Options { get; }
        public SafeActions Act { get; }

        /// <summary>Guards <see cref="State"/>, <see cref="Known"/>, <see cref="Deciding"/> and the flags below.</summary>
        public object Gate { get; } = new();
        public FabxState State { get; }
        public KnownProcesses Known { get; } = new();
        /// <summary>The groups of frozen programs being decided right now.</summary>
        public HashSet<string> Deciding { get; } = new();
        public bool Started { get; set; }
        /// <summary>The file watcher runs: a reader held by an oplock will be identified.</summary>
        public bool FilesStarted { get; set; }
        public bool Disposed { get; set; }

        public ProcessTree Tree { get; } = new();
        public CancellationTokenSource Stop { get; } = new();
        public ChangeSignal Changes { get; } = new();
        /// <summary>One per held file (decoys and real files): the oplock break waits until the open was handled.</summary>
        public HoldSignals HoldSignals { get; } = new();

        public ReasonText? LoadError => _store.LastLoadError;

        public IReadOnlyList<AlertView> RecentAlerts(Func<int, bool> visible) => _recent.Seen(visible);

        /// <summary>Writes it to the history and, when it warns, keeps it for the tray. Never throws.</summary>
        public void Alert(EngineAlert alert)
        {
            if (alert.Verdict == Verdict.AlertOnly)
            {
                _recent.Add(alert);
                Changes.Bump();
            }
            Act.Alert(alert);
        }

        /// <summary>Under <see cref="Gate"/>: takes a copy of the state, which goes to disk outside it.</summary>
        public void Save() => _writer.Post(StateStore.Serialize(State));

        /// <summary>Waits until what was saved is on disk. Never under <see cref="Gate"/>.</summary>
        public void Flush() => _writer.Flush();

        private void NotSaved(Exception e) =>
            Alert(new EngineAlert(Verdict.LogOnly, Reasons.StateNotSaved.With(Reasons.ArgOf(e)), null, null, DateTime.UtcNow));

        /// <summary>A program of Windows itself, by path and name, that is never frozen (nor stopped while it is identified).</summary>
        public bool IsNeverFreezeImage(string imagePath)
        {
            if (string.IsNullOrEmpty(imagePath) || !PathRules.IsProtectedWindowsPath(imagePath)) return false;
            string exe;
            try { exe = Path.GetFileName(imagePath); }
            catch (ArgumentException) { return false; }
            return Config.NeverFreeze.Any(m => string.Equals(m.ExeName, exe, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>A watcher or a worker failed: said once a minute at most (a stopped ETW session fails every 20 ms).</summary>
        public void OnError(Exception e)
        {
            lock (Gate)
            {
                if (DateTime.UtcNow - _lastError < ErrorInterval) return;
                _lastError = DateTime.UtcNow;
            }
            Alert(new EngineAlert(Verdict.LogOnly, Reasons.WatcherError.With(e.GetType().Name, Reasons.ArgOf(e)), null, null, DateTime.UtcNow));
        }

        /// <summary>
        /// The oplock holds whoever opened the file until this ends: when that open was handled (and the reader frozen), or when the hold
        /// time runs out. An open FABX received well before the break was someone else's and does not end the hold (<see cref="Oplocks.HoldSignals"/>).
        /// </summary>
        public Task OnHeldFileBreak(string path, CancellationToken cancel)
        {
            HoldSignals.WaitForOpener(path, DateTime.UtcNow, Math.Max(100, Config.HoldTimeoutMs - 100), cancel);
            return Task.CompletedTask;
        }
    }

    /// <summary>The number that grows with every change the tray shows, and who waits for it. Its own lock: nobody waits with the engine's held.</summary>
    internal sealed class ChangeSignal
    {
        private static readonly TimeSpan MaxWait = TimeSpan.FromDays(1);
        private readonly object _changed = new();
        private long _version;
        private bool _stopped;
        private (int Decoys, int GuardedFiles) _shownCounts;

        public long Version { get { lock (_changed) return _version; } }

        public void Bump()
        {
            lock (_changed)
            {
                _version++;
                Monitor.PulseAll(_changed);
            }
        }

        /// <summary>The tray shows these two numbers: when they changed, the version moves on.</summary>
        public void BumpIfOther((int Decoys, int GuardedFiles) counts)
        {
            lock (_changed)
            {
                if (counts == _shownCounts) return;
                _shownCounts = counts;
            }
            Bump();
        }

        /// <summary>Whoever waits stops waiting.</summary>
        public void Stop()
        {
            lock (_changed)
            {
                _stopped = true;
                Monitor.PulseAll(_changed);
            }
        }

        /// <summary>
        /// Waits until the version is past <paramref name="afterVersion"/> (true) or the time runs out (false). A negative time
        /// is no wait; an infinite or longer than a day one is a day. Ends early, with false, on <see cref="Stop"/>.
        /// </summary>
        public bool WaitForChange(long afterVersion, TimeSpan timeout)
        {
            if (timeout == Timeout.InfiniteTimeSpan || timeout > MaxWait) timeout = MaxWait;
            else if (timeout < TimeSpan.Zero) timeout = TimeSpan.Zero;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            lock (_changed)
            {
                while (_version <= afterVersion)
                {
                    var left = timeout - watch.Elapsed;
                    if (left <= TimeSpan.Zero || _stopped) return false;
                    Monitor.Wait(_changed, left);
                }
                return true;
            }
        }
    }

    /// <summary>The last alerts that only warned, numbered so that the tray tells which ones are new.</summary>
    internal sealed class AlertList
    {
        private const int Most = 50;
        private readonly object _gate = new();
        private readonly List<AlertView> _alerts = new();
        private long _seq;

        public void Add(EngineAlert alert)
        {
            var session = alert.Who is { } who ? EngineText.SessionOf(who.Pid) : -1;
            lock (_gate)
            {
                _alerts.Add(new AlertView { Seq = ++_seq, TimeUtc = alert.TimeUtc, Reason = alert.Reason, Code = alert.Code, Args = alert.Args, ImagePath = alert.Who?.ImagePath, Resource = alert.Resource, SessionId = session });
                if (_alerts.Count > Most) _alerts.RemoveRange(0, _alerts.Count - Most);
            }
        }

        /// <summary>Copies of the ones whose Windows session may be shown.</summary>
        public IReadOnlyList<AlertView> Seen(Func<int, bool> visible)
        {
            lock (_gate)
                return _alerts.Where(a => visible(a.SessionId))
                    .Select(a => new AlertView { Seq = a.Seq, TimeUtc = a.TimeUtc, Reason = a.Reason, Code = a.Code, Args = a.Args, ImagePath = a.ImagePath, Resource = a.Resource, SessionId = a.SessionId }).ToList();
        }
    }
}
