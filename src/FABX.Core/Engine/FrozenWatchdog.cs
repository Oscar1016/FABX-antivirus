using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Fabx.Core.State;
using static Fabx.Core.Engine.EngineText;

namespace Fabx.Core.Engine
{
    /// <summary>
    /// Nobody can wake a frozen thief: while something is frozen, looks at it every 250 ms and keeps it that way.
    /// </summary>
    internal sealed class FrozenWatchdog : EnginePart
    {
        private static readonly TimeSpan WatchdogInterval = TimeSpan.FromMilliseconds(250);
        private readonly object _watchdogGate = new();
        private Timer? _watchdogTimer;

        public FrozenWatchdog(EngineCore core) : base(core) { }

        /// <summary>Somebody woke this one.</summary>
        public Action<PendingFreeze> Woken { get; set; } = _ => { };

        /// <summary>Tests only: run the watchdog's timer although <see cref="Start"/> was not called.</summary>
        internal bool WatchdogWithoutStart { get; set; }

        internal bool WatchdogRunning { get { lock (_gate) return _watchdogTimer is not null; } }

        /// <summary>Under <c>_gate</c>: starts the watchdog's timer when there is something to watch (and stops being needed once empty: see <see cref="WatchdogTick"/>).</summary>
        internal void EnsureWatchdogLocked()
        {
            if (_watchdogTimer is not null || _core.Disposed || !(_core.Started || WatchdogWithoutStart) || _state.Pending.Count == 0) return;
            _watchdogTimer = new Timer(_ => WatchdogTick(), null, WatchdogInterval, WatchdogInterval);
        }

        /// <summary>
        /// Every 250 ms while something is frozen: keeps each pending member frozen (<see cref="Fabx.Core.Freezing.FrozenWatch"/>) and looks for one that
        /// somebody tried to wake. Any program of the same user can call NtResumeProcess; a member that FABX did not thaw and was resumed is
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
                    if (_core.Disposed) return;
                    if (_state.Pending.Count == 0)
                    {
                        _watchdogTimer?.Dispose();
                        _watchdogTimer = null;
                        return;
                    }
                    members = _state.Pending.Where(p => !_core.Deciding.Contains(p.GroupKey) && !_known.IsUnwatched((p.Pid, p.StartTimeUtc))).ToList();
                }
                var running = RunningAgain(members);
                if (running.Count == 0) return;
                // A thread that was being created while the process was suspended reads as running for an instant: look once more.
                Thread.Sleep(25);
                var woken = new List<PendingFreeze>();
                foreach (var m in RunningAgain(running))
                {
                    if (woken.Any(w => w.GroupKey == m.GroupKey)) continue;
                    lock (_gate)
                        if (_core.Deciding.Contains(m.GroupKey) || _known.IsUnwatched((m.Pid, m.StartTimeUtc)) || !_state.Pending.Contains(m)) continue;
                    woken.Add(m);
                }
                foreach (var m in woken) Woken(m);
            }
            catch (Exception e) when (e is not OutOfMemoryException) { _core.OnError(e); }
            finally { Monitor.Exit(_watchdogGate); }
        }

        /// <summary>
        /// Before FABX itself thaws a process whose group it has just claimed (or taken out of the watch): the look at it that may be under way ends
        /// first, and the next ones leave it out. Otherwise the watchdog could stop again what the user has let go.
        /// </summary>
        internal void WaitForTheWatchdog() { lock (_watchdogGate) { } }

        /// <summary>Of these members, the ones that are still the same process and run again: one question for all of them.</summary>
        private List<PendingFreeze> RunningAgain(IEnumerable<PendingFreeze> members)
        {
            var alive = members.GroupBy(m => (m.Pid, m.StartTimeUtc)).Select(g => g.First()).Where(IsSameProcess).ToList();
            if (alive.Count == 0) return alive;
            var running = _act.RunningAgain(alive.Select(m => new Fabx.Core.Freezing.ProcessKey(m.Pid, m.StartTimeUtc)).ToList());
            return alive.Where(m => running.Contains(new Fabx.Core.Freezing.ProcessKey(m.Pid, m.StartTimeUtc))).ToList();
        }

        /// <summary>A look under way ends first.</summary>
        internal void Dispose()
        {
            lock (_gate)
            {
                _watchdogTimer?.Dispose();
                _watchdogTimer = null;
            }
            WaitForTheWatchdog();
        }
    }
}
