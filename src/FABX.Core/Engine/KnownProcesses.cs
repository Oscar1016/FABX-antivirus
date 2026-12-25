using System;
using System.Collections.Generic;
using System.Linq;
using Fabx.Core.Identity;

namespace Fabx.Core.Engine
{
    /// <summary>
    /// What the engine remembers of each process (PID and start time: a PID is used again): who it is, how strongly it was acted on, whether it
    /// is frozen and whether the watchdog must leave it alone. Not thread-safe: use it under the engine's gate.
    /// </summary>
    /// <remarks>
    /// Bounded: with more than <see cref="Capacity"/> processes the oldest one goes, never one that is frozen or left unwatched. A process
    /// that ends is forgotten at once by its PID, without going through the rest.
    /// </remarks>
    internal sealed class KnownProcesses
    {
        public const int Capacity = 4096;

        private sealed class Known
        {
            public (int Pid, DateTime Start) Key;
            public LinkedListNode<Known>? Place;
            public ProcessIdentity? Identity;
            public int Rank;
            public bool Frozen;
            public bool Unwatched;
            public bool IsKept => Frozen || Unwatched;
            public bool IsEmpty => Identity is null && Rank == 0 && !IsKept;
        }

        private readonly Dictionary<(int Pid, DateTime Start), Known> _all = new();
        private readonly Dictionary<int, List<Known>> _byPid = new();
        private readonly LinkedList<Known> _oldestFirst = new();

        public int Count => _all.Count;

        /// <summary>The strongest thing already done about it: 0 (nothing), LogOnly (1), AlertOnly (2) or Freeze (4).</summary>
        public int RankOf((int Pid, DateTime Start) key) => _all.TryGetValue(key, out var known) ? known.Rank : 0;
        public void SetRank((int Pid, DateTime Start) key, int rank) => Get(key).Rank = rank;
        public void ForgetRank((int Pid, DateTime Start) key) => Change(key, known => known.Rank = 0);

        public ProcessIdentity? IdentityOf((int Pid, DateTime Start) key) => _all.TryGetValue(key, out var known) ? known.Identity : null;
        public void Remember(ProcessIdentity identity) => Get((identity.Pid, identity.StartTimeUtc)).Identity = identity;

        public bool IsFrozen((int Pid, DateTime Start) key) => _all.TryGetValue(key, out var known) && known.Frozen;

        /// <returns>False when it was marked already.</returns>
        public bool MarkFrozen((int Pid, DateTime Start) key)
        {
            var known = Get(key);
            if (known.Frozen) return false;
            return known.Frozen = true;
        }

        public void UnmarkFrozen((int Pid, DateTime Start) key) => Change(key, known => known.Frozen = false);

        /// <summary>The watchdog must not judge it: FABX is thawing it (or tried to and failed), or already dealt with it.</summary>
        public bool IsUnwatched((int Pid, DateTime Start) key) => _all.TryGetValue(key, out var known) && known.Unwatched;
        public void LeaveUnwatched((int Pid, DateTime Start) key) => Get(key).Unwatched = true;
        public void WatchAgain((int Pid, DateTime Start) key) => Change(key, known => known.Unwatched = false);

        /// <summary>The process ended.</summary>
        public void Forget(int pid)
        {
            if (!_byPid.TryGetValue(pid, out var all)) return;
            foreach (var known in all.ToList()) Remove(known);
        }

        private Known Get((int Pid, DateTime Start) key)
        {
            if (_all.TryGetValue(key, out var known)) return known;
            known = new Known { Key = key };
            _all[key] = known;
            if (!_byPid.TryGetValue(key.Pid, out var same)) _byPid[key.Pid] = same = new List<Known>(1);
            same.Add(known);
            known.Place = _oldestFirst.AddLast(known);
            if (_all.Count > Capacity) MakeRoom(known);
            return known;
        }

        private void Change((int Pid, DateTime Start) key, Action<Known> change)
        {
            if (!_all.TryGetValue(key, out var known)) return;
            change(known);
            if (known.IsEmpty) Remove(known);
        }

        private void Remove(Known known)
        {
            _all.Remove(known.Key);
            _oldestFirst.Remove(known.Place!);
            if (!_byPid.TryGetValue(known.Key.Pid, out var same)) return;
            same.Remove(known);
            if (same.Count == 0) _byPid.Remove(known.Key.Pid);
        }

        private void MakeRoom(Known newest)
        {
            for (var place = _oldestFirst.First; place is not null; place = place.Next)
            {
                if (place.Value.IsKept || place.Value == newest) continue;
                Remove(place.Value);
                return;
            }
        }
    }
}
