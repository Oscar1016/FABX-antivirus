using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Fabx.Core.Config;
using Fabx.Core.Engine;
using Fabx.Core.Freezing;
using Fabx.Core.Identity;
using Fabx.Core.Quarantine;
using Fabx.Core.State;
using Xunit;

namespace Fabx.Core.Tests
{
    public class StateWriterTests
    {
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

        [Fact]
        public void After_a_flush_what_was_posted_is_written()
        {
            var written = new ConcurrentQueue<byte>();
            var writer = new StateWriter(state => written.Enqueue(state[0]), e => throw e);
            for (byte i = 1; i <= 50; i++)
            {
                writer.Post(new[] { i });
                writer.Flush();
                Assert.Equal(i, written.Last());
            }
            Assert.Equal(written.OrderBy(x => x), written);   // never an older one over a newer one
        }

        [Fact] // a slow disk makes nobody wait, and what piles up meanwhile is one write
        public void While_the_disk_is_busy_posting_does_not_wait_and_only_the_newest_is_written()
        {
            using var busy = new ManualResetEventSlim();
            using var go = new ManualResetEventSlim();
            var written = new ConcurrentQueue<byte>();
            var writer = new StateWriter(state => { written.Enqueue(state[0]); busy.Set(); go.Wait(Patience); }, e => throw e);
            writer.Post(new byte[] { 1 });
            Assert.True(busy.Wait(Patience));
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (byte i = 2; i <= 100; i++) writer.Post(new[] { i });
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), "posting waited for the disk");
            go.Set();
            writer.Flush();
            Assert.Equal(new byte[] { 1, 100 }, written);
        }

        [Fact]
        public void The_same_state_is_not_written_twice_and_a_failure_is_told_and_tried_again()
        {
            var writes = 0;
            var failures = new List<Exception>();
            var broken = false;
            var writer = new StateWriter(_ => { writes++; if (broken) throw new IOException("full"); }, failures.Add);
            writer.Post(new byte[] { 1 }); writer.Flush();
            writer.Post(new byte[] { 1 }); writer.Flush();
            Assert.Equal(1, writes);
            broken = true;
            writer.Post(new byte[] { 2 }); writer.Flush();
            Assert.Equal("full", Assert.Single(failures).Message);
            broken = false;
            writer.Post(new byte[] { 1 }); writer.Flush();   // the failed write may have left anything there
            Assert.Equal(3, writes);
        }

        /// <summary>Actions that only take note of whether the engine's lock was free when the history was written.</summary>
        private sealed class Notes : IEngineActions
        {
            public Func<bool> Held { get; set; } = () => false;
            public ConcurrentQueue<(string What, bool Held)> Seen { get; } = new();
            public bool Freeze(IReadOnlyList<ProcessKey> processes) => true;
            public IReadOnlyCollection<ProcessKey> RunningAgain(IReadOnlyList<ProcessKey> frozen) => Array.Empty<ProcessKey>();
            public bool Resume(int pid) => true;
            public bool ResumeFully(int pid, DateTime startUtc) => true;
            public bool Kill(int pid, DateTime startUtc) => true;
            public FileQuarantineOutcome QuarantineFile(string path, string sha256) => new(QuarantineFileResult.Failed);
            public int CutConnections(int pid) => 0;
            public NetworkQuarantineResult QuarantineNetwork(ProcessIdentity who) => NetworkQuarantineResult.Blocked;
            public bool Unblock(string imagePath) => true;
            public IReadOnlyList<string>? BlockedPaths() => Array.Empty<string>();
            public void Alert(EngineAlert alert) => Seen.Enqueue((alert.Verdict + " " + alert.Reason, Held()));
            public IReadOnlyList<EngineAlert> SelfCheck(IReadOnlyCollection<string> runningQuarantined) => Array.Empty<EngineAlert>();
        }

        [Fact] // point 4 of the third review: neither the state nor the history is written with the engine's lock held
        public void A_thief_is_frozen_and_decided_on_without_the_disk_under_the_lock()
        {
            FabxEngine? engine = null;
            var states = 0;
            var held = 0;
            void Write(byte[] state)
            {
                states++;
                // From another thread: whoever holds the lock while waiting for the disk is found out.
                if (engine is not null && !Task.Run(() =>
                {
                    if (!Monitor.TryEnter(engine.GateForTests, TimeSpan.FromSeconds(5))) return false;
                    Monitor.Exit(engine.GateForTests);
                    return true;
                }).Result) held++;
            }
            var notes = new Notes();
            using (engine = new FabxEngine(FabxConfig.SafeDefault(), new StateStore(TempFiles.NewDir("s")), notes,
                new EngineOptions("FABX-T1", "FABX-T2", Array.Empty<UserProfile>()), Write))
            {
                notes.Held = () => Monitor.IsEntered(engine.GateForTests);
                var thief = new ProcessIdentity(int.MaxValue - 8, 1, @"C:\Users\ana\Downloads\hack.exe", new string('A', 64), new SignatureInfo(SignatureState.Unsigned, null), DateTime.UtcNow);
                engine.Handle(new DecoyOpened(thief.Pid, DateTime.UtcNow, @"C:\cebo", "cartera Exodus"), thief);
                var group = Assert.Single(engine.CurrentState.Pending).GroupKey;
                Assert.True(states > 0, "the freeze was saved");
                Assert.Equal(GroupOutcome.Done, engine.Close(group));
                engine.SetUpdateNotices(false);
                engine.SelfCheck();
            }
            Assert.Equal(0, held);
            Assert.Contains(notes.Seen, line => line.What.StartsWith("Freeze"));
            Assert.All(notes.Seen, line => Assert.False(line.Held, line.What));
        }
    }
}
