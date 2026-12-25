using System;
using System.Collections.Generic;
using System.Linq;
using Fabx.Core.Engine;
using Fabx.Core.Identity;
using Xunit;

namespace Fabx.Core.Tests
{
    public class KnownProcessesTests
    {
        private static readonly DateTime Start = new(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc);

        private static (int, DateTime) Key(int pid, int minute = 0) => (pid, Start.AddMinutes(minute));

        private static ProcessIdentity Identity(int pid, int minute = 0) =>
            new(pid, 1, @"C:\x\" + pid + ".exe", "AB", new SignatureInfo(SignatureState.Unsigned, null), Start.AddMinutes(minute));

        [Fact]
        public void Each_thing_known_of_a_process_is_kept_apart()
        {
            var known = new KnownProcesses();
            known.Remember(Identity(7));
            known.SetRank(Key(7), 4);
            Assert.True(known.MarkFrozen(Key(7)));
            Assert.False(known.MarkFrozen(Key(7)), "it was marked already");
            known.LeaveUnwatched(Key(7));

            known.UnmarkFrozen(Key(7));
            known.ForgetRank(Key(7));
            known.WatchAgain(Key(7));
            Assert.False(known.IsFrozen(Key(7)));
            Assert.False(known.IsUnwatched(Key(7)));
            Assert.Equal(0, known.RankOf(Key(7)));
            Assert.Equal(7, known.IdentityOf(Key(7))!.Pid);   // it is still the same program
            Assert.Null(known.IdentityOf(Key(8)));
        }

        [Fact] // a PID is used again: what is known belongs to the process that started then
        public void Another_process_with_the_same_PID_is_another_one_and_the_end_of_the_PID_forgets_both()
        {
            var known = new KnownProcesses();
            known.MarkFrozen(Key(7));
            known.Remember(Identity(7, minute: 5));
            Assert.False(known.IsFrozen(Key(7, minute: 5)));
            Assert.Equal(2, known.Count);
            known.Forget(7);
            known.Forget(7);
            Assert.Equal(0, known.Count);
            Assert.False(known.IsFrozen(Key(7)));
        }

        [Fact]
        public void With_too_many_the_oldest_go_one_by_one_and_never_a_frozen_one()
        {
            var known = new KnownProcesses();
            known.MarkFrozen(Key(1));
            known.LeaveUnwatched(Key(2));
            for (var pid = 3; pid <= KnownProcesses.Capacity + 100; pid++) known.SetRank(Key(pid), 1);
            Assert.Equal(KnownProcesses.Capacity, known.Count);
            Assert.True(known.IsFrozen(Key(1)));
            Assert.True(known.IsUnwatched(Key(2)));
            Assert.Equal(0, known.RankOf(Key(3)));                                   // the oldest that may go
            Assert.Equal(0, known.RankOf(Key(102)));
            Assert.Equal(1, known.RankOf(Key(103)));                                 // the rest are still known
            Assert.Equal(1, known.RankOf(Key(KnownProcesses.Capacity + 100)));
        }

        [Fact] // whatever the order, it says the same as four plain collections, and nothing is left behind
        public void It_agrees_with_plain_collections()
        {
            for (var seed = 1; seed <= 20; seed++)
            {
                var random = new Random(seed);
                var known = new KnownProcesses();
                var ranks = new Dictionary<(int, DateTime), int>();
                var frozen = new HashSet<(int, DateTime)>();
                var unwatched = new HashSet<(int, DateTime)>();
                var identities = new HashSet<(int, DateTime)>();
                for (var step = 0; step < 2000; step++)
                {
                    var pid = random.Next(1, 30);
                    var minute = random.Next(3);
                    var key = Key(pid, minute);
                    switch (random.Next(9))
                    {
                        case 0: known.SetRank(key, 2); ranks[key] = 2; break;
                        case 1: known.ForgetRank(key); ranks.Remove(key); break;
                        case 2: Assert.Equal(frozen.Add(key), known.MarkFrozen(key)); break;
                        case 3: known.UnmarkFrozen(key); frozen.Remove(key); break;
                        case 4: known.LeaveUnwatched(key); unwatched.Add(key); break;
                        case 5: known.WatchAgain(key); unwatched.Remove(key); break;
                        case 6: known.Remember(Identity(pid, minute)); identities.Add(key); break;
                        case 7:
                            known.Forget(pid);
                            foreach (var gone in ranks.Keys.Where(k => k.Item1 == pid).ToList()) ranks.Remove(gone);
                            frozen.RemoveWhere(k => k.Item1 == pid); unwatched.RemoveWhere(k => k.Item1 == pid); identities.RemoveWhere(k => k.Item1 == pid);
                            break;
                    }
                    Assert.Equal(ranks.TryGetValue(key, out var rank) ? rank : 0, known.RankOf(key));
                    Assert.Equal(frozen.Contains(key), known.IsFrozen(key));
                    Assert.Equal(unwatched.Contains(key), known.IsUnwatched(key));
                    Assert.Equal(identities.Contains(key), known.IdentityOf(key) is not null);
                }
                Assert.Equal(ranks.Keys.Concat(frozen).Concat(unwatched).Concat(identities).Distinct().Count(), known.Count);
            }
        }

        [Fact]
        public void Dropping_the_oldest_keeps_the_newest_ones()
        {
            var seen = Enumerable.Range(0, 100).ToDictionary(i => i, i => Start.AddMinutes(i));
            EngineText.DropOldest(seen, 100);
            Assert.Equal(100, seen.Count);
            seen[100] = Start.AddMinutes(100);
            EngineText.DropOldest(seen, 100);
            Assert.Equal(75, seen.Count);
            Assert.Equal(Enumerable.Range(26, 75), seen.Keys.OrderBy(k => k));
        }
    }
}
