using System;
using System.Collections.Generic;
using System.Linq;

namespace Fabx.Core.Freezing
{
    /// <summary>
    /// Tells which frozen processes run again, cheaply enough to ask four times a second for hours. Reading suspend counts means listing every
    /// thread of the PC (thousands), so it is done once for all the processes, and only when one of them has used CPU since the last time: a
    /// frozen process uses none, and a thread that is woken, or a new one, does as soon as it runs. In case it did not show, the threads are listed anyway
    /// every <see cref="MaxListingAge"/>. Not thread safe.
    /// </summary>
    internal sealed class FrozenWatch
    {
        internal static readonly TimeSpan MaxListingAge = TimeSpan.FromSeconds(5);

        // The CPU cycles each process had used just before the listing that found it frozen.
        private readonly Dictionary<ProcessKey, ulong> _stillAt = new();
        private DateTime _listedUtc;

        /// <summary>Tests only: how many times the threads of the PC were listed.</summary>
        internal int ThreadListings { get; private set; }

        /// <summary>
        /// The ones that run again: the same process (start time), alive, with a thread that is not suspended. One that is gone, another one
        /// with that PID, or one whose threads cannot be read is not there: nothing proves it was woken.
        /// </summary>
        public IReadOnlyCollection<ProcessKey> RunningAgain(IReadOnlyList<ProcessKey> frozen)
        {
            foreach (var gone in _stillAt.Keys.Except(frozen).ToList()) _stillAt.Remove(gone);
            var age = DateTime.UtcNow - _listedUtc;
            var old = age < TimeSpan.Zero || age > MaxListingAge;   // the clock may be set back
            var look = new Dictionary<ProcessKey, ulong>();
            foreach (var process in frozen)
            {
                if (ProcessFreezer.CyclesOf(process.Pid, process.StartUtc) is not { } cycles) continue;
                if (old || cycles == ulong.MaxValue || !_stillAt.TryGetValue(process, out var before) || before != cycles) look[process] = cycles;
            }
            if (look.Count == 0) return Array.Empty<ProcessKey>();
            ThreadListings++;
            if (ProcessFreezer.SuspendCounts(look.Keys.Select(p => p.Pid).ToList()) is not { } counts) return Array.Empty<ProcessKey>();
            if (old) _listedUtc = DateTime.UtcNow;   // only a listing that looked at all of them
            var running = new List<ProcessKey>();
            foreach (var process in look)
            {
                if (counts[process.Key.Pid].Contains(0)) { running.Add(process.Key); _stillAt.Remove(process.Key); }
                else _stillAt[process.Key] = process.Value;
            }
            return running;
        }
    }
}
