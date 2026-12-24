using System;
using System.Collections.Generic;
using System.Linq;
using static Fabx.Core.Native.NativeMethods;

namespace Fabx.Core.Freezing
{
    /// <summary>
    /// Keeps frozen processes frozen and tells which ones somebody woke, cheaply enough to ask four times a second for hours.
    /// <para>
    /// Somebody woke a process when the threads that were stopped no longer are. A thread that was never stopped is something else: one
    /// that Windows made afterwards for the program's own thread pool (or that the suspension missed while the program was
    /// starting). It is stopped and nobody is blamed: until 0.5.1 FABX took it for a waking, and closed programs that were waiting for the
    /// user's decision.
    /// </para>
    /// <para>
    /// Finding new threads means listing every thread of the PC (thousands), so it is done once for all the processes, and only when
    /// one of them has used CPU since the last time, which a frozen one does not; and anyway every <see cref="MaxListingAge"/>. Not thread safe.
    /// </para>
    /// </summary>
    internal sealed class FrozenWatch
    {
        internal static readonly TimeSpan MaxListingAge = TimeSpan.FromSeconds(5);

        private sealed class Seen
        {
            /// <summary>The CPU cycles the process had used just before its threads were last listed.</summary>
            public ulong Cycles;
            /// <summary>Its threads that were found stopped, or that this class stopped (id, handle).</summary>
            public readonly Dictionary<uint, IntPtr> Stopped = new();
        }

        private readonly Dictionary<ProcessKey, Seen> _seen = new();
        private DateTime _listedUtc;

        /// <summary>Tests only: how many times the threads of the PC were listed.</summary>
        internal int ThreadListings { get; private set; }

        /// <summary>
        /// The ones that somebody woke: the same process (start time), alive, with none of its stopped threads stopped any more. One that is
        /// gone, another one with that PID, or one whose threads cannot be read is not there: nothing proves it was woken. In the others, a
        /// thread that runs is stopped, and the process is held (<see cref="FreezeHold"/>) if it was not.
        /// </summary>
        public IReadOnlyCollection<ProcessKey> RunningAgain(IReadOnlyList<ProcessKey> frozen)
        {
            foreach (var gone in _seen.Keys.Except(frozen).ToList()) Forget(gone);
            var age = DateTime.UtcNow - _listedUtc;
            var old = age < TimeSpan.Zero || age > MaxListingAge;   // the clock may be set back
            var alive = new Dictionary<ProcessKey, (ulong Cycles, bool Held)>();
            var look = new List<ProcessKey>();
            foreach (var process in frozen.Distinct())
            {
                if (ProcessFreezer.CyclesOf(process.Pid, process.StartUtc) is not { } cycles) { Forget(process); continue; }
                alive[process] = (cycles, FreezeHold.Ensure(process.Pid));
                if (old || cycles == ulong.MaxValue || !_seen.TryGetValue(process, out var before) || before.Cycles != cycles) look.Add(process);
            }

            Dictionary<int, List<uint>>? listed = null;
            if (look.Count > 0)
            {
                ThreadListings++;
                listed = ProcessFreezer.ThreadsOf(look.Select(p => p.Pid).ToList());
                if (old && listed != null) _listedUtc = DateTime.UtcNow;   // only a listing that looked at all of them
            }
            var woken = new List<ProcessKey>();
            foreach (var process in alive)
            {
                if (!_seen.TryGetValue(process.Key, out var seen)) _seen[process.Key] = seen = new Seen();
                var threads = listed != null && look.Contains(process.Key) ? listed[process.Key.Pid] : null;
                if (threads != null) seen.Cycles = process.Value.Cycles;
                if (IsWoken(seen, threads, process.Value.Held)) { woken.Add(process.Key); Forget(process.Key); }
            }
            return woken;
        }

        /// <param name="listed">Every thread the process has now; null when they were not listed this time.</param>
        private static bool IsWoken(Seen seen, List<uint>? listed, bool held)
        {
            uint? OwnCount(IntPtr thread) => ProcessFreezer.SuspendCountOf(thread) is { } count ? (held && count > 0 ? count - 1 : count) : null;

            var running = new List<IntPtr>();
            var stopped = 0;
            foreach (var known in seen.Stopped.ToList())
            {
                if (WaitForSingleObject(known.Value, 0) == 0) { CloseHandle(known.Value); seen.Stopped.Remove(known.Key); }   // it ended
                else if (OwnCount(known.Value) == 0) running.Add(known.Value);
                else stopped++;
            }
            foreach (var id in listed ?? new List<uint>())
            {
                if (seen.Stopped.ContainsKey(id)) continue;
                var thread = OpenThread(THREAD_QUERY_LIMITED_INFORMATION | THREAD_SUSPEND_RESUME | SYNCHRONIZE, false, id);
                if (thread == IntPtr.Zero) continue;
                seen.Stopped[id] = thread;   // so that it is closed with the others
                if (OwnCount(thread) is not { } count) continue;
                if (count == 0) running.Add(thread); else stopped++;
            }
            if (running.Count > 0 && stopped == 0) return true;
            foreach (var thread in running) SuspendThread(thread);
            return false;
        }

        private void Forget(ProcessKey process)
        {
            if (!_seen.TryGetValue(process, out var seen)) return;
            foreach (var thread in seen.Stopped.Values) CloseHandle(thread);
            _seen.Remove(process);
        }
    }
}
