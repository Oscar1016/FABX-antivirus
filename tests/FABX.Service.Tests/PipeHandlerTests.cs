using System;
using System.Collections.Generic;
using System.Linq;
using Fabx.Core.Config;
using Fabx.Core.Engine;
using Fabx.Core.Identity;
using Fabx.Core.Ipc;
using Fabx.Core.Network;
using Fabx.Core.Quarantine;
using Fabx.Core.State;
using Fabx.Core.Tests;
using Xunit;

namespace Fabx.Service.Tests
{
    /// <summary>The pipe handler over a real engine that is built but never started (starting needs administrator rights).</summary>
    public class PipeHandlerTests
    {
        private const int MySession = 1;
        private const int OtherSession = 2;
        private static readonly DateTime Start = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

        private static readonly PeerInfo Tray = new(100, @"C:\Program Files\FABX\FABX.Tray.exe", MySession, false);
        private static readonly PeerInfo Approver = new(101, @"C:\Program Files\FABX\FABX.Approve.exe", MySession, true);

        private sealed class Stub : IEngineActions
        {
            public readonly List<string> Calls = new();
            public bool Freeze(IReadOnlyList<int> pids) { Calls.Add("freeze"); return true; }
            public bool Resume(int pid) { Calls.Add("resume " + pid); return true; }
            public bool ResumeFully(int pid, DateTime startUtc) { Calls.Add("resumefully " + pid); return true; }
            public bool Kill(int pid, DateTime startUtc) { Calls.Add("kill " + pid); return true; }
            public FileQuarantineOutcome QuarantineFile(string path, string sha256) => new(QuarantineFileResult.Failed);
            public NetworkQuarantineResult QuarantineNetwork(ProcessIdentity who) => NetworkQuarantineResult.Blocked;
            /// <summary>The paths that have a rule: removed by <see cref="Unblock"/> unless <see cref="UnblockWorks"/> is false.</summary>
            public readonly List<string> Blocked = new();
            public bool UnblockWorks = true;
            public bool Unblock(string imagePath)
            {
                Calls.Add("unblock " + imagePath);
                return UnblockWorks && Blocked.RemoveAll(b => string.Equals(b, imagePath, StringComparison.OrdinalIgnoreCase)) >= 0;
            }
            public IReadOnlyList<string>? BlockedPaths() => Blocked.ToArray();
            public void Alert(EngineAlert alert) { }
            public SelfCheckResult SelfCheck(IReadOnlyCollection<string> runningQuarantined) => new(null, Array.Empty<EngineAlert>());
        }

        private sealed class Fixture : IDisposable
        {
            public FabxEngine Engine = null!;
            public History History = null!;
            public Stub Actions = new();
            public void Dispose() => Engine.Dispose();
        }

        private static PendingFreeze Pending(int pid, string group, int session) => new()
        {
            Pid = pid, StartTimeUtc = Start.AddSeconds(pid), ImagePath = @"C:\Users\x\AppData\Local\Temp\p" + pid + ".exe", Reason = "abrió un cebo",
            FrozenUtc = Start.AddMinutes(pid), Group = group, Kind = FreezeKind.Decoy, Role = MemberRole.Culprit, Sha256 = new string('a', 63) + pid % 10, SessionId = session,
        };

        private static NetworkNotice Notice(string id, int session) => new()
        {
            Id = id, ImagePath = @"C:\Users\x\AppData\Local\Temp\" + id + ".exe", Paths = { @"C:\Users\x\AppData\Local\Temp\" + id + ".exe" },
            Sha256 = id.ToUpperInvariant().PadRight(64, '0'), SignatureState = "Unsigned", Reason = "sin internet", TimeUtc = Start, SessionId = session,
        };

        /// <summary>A state with a group and a notice in each of two sessions and one approval, written before the engine reads it.</summary>
        private static Fixture NewFixture(int extraGroups = 0)
        {
            var dir = TempFiles.NewDir("state");
            var store = new StateStore(dir);
            var state = store.Load();
            state.InstalledUtc = DateTime.UtcNow.AddDays(-30);
            state.Pending.Add(Pending(901, "g-mine", MySession));
            state.Pending.Add(Pending(902, "g-other", OtherSession));
            state.NetworkNotices.Add(Notice("n-mine", MySession));
            state.NetworkNotices.Add(Notice("n-other", OtherSession));
            for (var i = 0; i < extraGroups; i++) state.Pending.Add(Pending(1000 + i, "extra" + i, MySession));
            state.Approvals.Add(new Approval { Id = "ap-1", Kind = ApprovalKind.AdminRun, Sha256 = new string('b', 64), CreatedUtc = Start });
            store.Save(state);
            var f = new Fixture { History = new History(dir) };
            var config = FabxConfig.SafeDefault();
            config.LearningDays = 0;
            f.Engine = new FabxEngine(config, new StateStore(dir), f.Actions,
                new EngineOptions("FABX-Test-f-" + Guid.NewGuid().ToString("N"), "FABX-Test-p-" + Guid.NewGuid().ToString("N"), Array.Empty<UserProfile>()));
            return f;
        }

        private static PipeResponse Ask(Fixture f, PeerInfo peer, PeerLevel level, string op, string? id = null, bool whole = false, int count = 0, long after = -1,
            System.Threading.CancellationToken stop = default, string? expectedPath = null) =>
            PipeHandler.Handle(f.Engine, f.History, new PipeRequest { Op = op, Id = id, WholeFolder = whole, Count = count, AfterVersion = after, ExpectedPath = expectedPath }, peer, level, stop);

        [Fact]
        public void AllowNetwork_answers_ha_cambiado_when_the_path_is_not_the_one_shown()
        {
            using var f = NewFixture();
            var wrong = Ask(f, Approver, PeerLevel.Elevated, Ops.AllowNetwork, "n-other", expectedPath: @"C:\Users\x\AppData\Local\Temp\evil.exe");
            Assert.False(wrong.Ok);
            Assert.Equal("ha cambiado", wrong.Error);
            Assert.DoesNotContain(f.Actions.Calls, c => c.StartsWith("unblock "));
            Assert.Equal(1, Ask(f, Approver, PeerLevel.Elevated, Ops.Status).Status!.WithoutInternet.Count(n => n.Id == "n-other"));

            var right = Ask(f, Approver, PeerLevel.Elevated, Ops.AllowNetwork, "n-other", expectedPath: @"C:\Users\x\AppData\Local\Temp\n-other.exe");
            Assert.True(right.Ok, right.Error);
        }

        [Fact] // M5: approved, but the rule is still there: its own answer, not a plain failure
        public void AllowNetwork_answers_that_the_approval_is_saved_when_the_rule_stays()
        {
            using var f = NewFixture();
            f.Actions.Blocked.Add(@"C:\Users\x\AppData\Local\Temp\n-other.exe");
            f.Actions.UnblockWorks = false;
            var answer = Ask(f, Approver, PeerLevel.Elevated, Ops.AllowNetwork, "n-other", expectedPath: @"C:\Users\x\AppData\Local\Temp\n-other.exe");
            Assert.False(answer.Ok);
            Assert.Equal(Ops.RuleLeftError, answer.Error);
            Assert.Contains(Ask(f, Approver, PeerLevel.Elevated, Ops.Status).Status!.Approvals, a => a.Kind == ApprovalKind.Network);   // saved
        }

        [Fact] // M2: a group the capped status left out can still be closed
        public void A_group_left_out_of_the_capped_status_is_still_found_by_the_service()
        {
            using var f = NewFixture(extraGroups: 120);
            var tray = Ask(f, Tray, PeerLevel.Tray, Ops.Status).Status!;
            Assert.True(tray.OmittedFrozen > 0);
            var omitted = Enumerable.Range(0, 120).Select(i => "extra" + i).First(id => tray.Frozen.All(g => g.Group != id));
            Assert.True(Ask(f, Tray, PeerLevel.Tray, Ops.CloseGroup, omitted).Ok);
        }

        [Fact] // deferred minor: a long poll must not spin once the engine is disposed
        public void A_status_poll_ends_when_the_engine_is_disposed()
        {
            using var f = NewFixture();
            var version = Ask(f, Tray, PeerLevel.Tray, Ops.Status).Status!.Version;
            f.Engine.Dispose();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Ask(f, Tray, PeerLevel.Tray, Ops.Status, after: version);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), watch.Elapsed.ToString());
        }

        [Fact]
        public void Decisions_that_let_something_pass_need_the_path_that_was_shown()
        {
            using var f = NewFixture();
            foreach (var path in new string?[] { null, "" })
            {
                var allow = Ask(f, Approver, PeerLevel.Elevated, Ops.AllowNetwork, "n-other", expectedPath: path);
                Assert.False(allow.Ok);
                Assert.Equal("petición no válida", allow.Error);
                var release = Ask(f, Approver, PeerLevel.Elevated, Ops.ReleaseGroup, "g-other", expectedPath: path);
                Assert.False(release.Ok);
                Assert.Equal("petición no válida", release.Error);
            }
            var status = Ask(f, Approver, PeerLevel.Elevated, Ops.Status).Status!;
            Assert.Contains(status.WithoutInternet, n => n.Id == "n-other");
            Assert.Contains(status.Frozen, g => g.Group == "g-other");
            Assert.DoesNotContain(f.Actions.Calls, c => c.StartsWith("unblock ") || c.StartsWith("resumefully"));
        }

        [Fact]
        public void ReleaseGroup_answers_ha_cambiado_when_the_subject_is_not_the_path_shown()
        {
            using var f = NewFixture();
            var wrong = Ask(f, Approver, PeerLevel.Elevated, Ops.ReleaseGroup, "g-other", expectedPath: @"C:\Users\x\AppData\Local\Temp\evil.exe");
            Assert.False(wrong.Ok);
            Assert.Equal("ha cambiado", wrong.Error);
            Assert.Contains(Ask(f, Approver, PeerLevel.Elevated, Ops.Status).Status!.Frozen, g => g.Group == "g-other");
            Assert.DoesNotContain(f.Actions.Calls, c => c.StartsWith("resumefully"));
        }

        [Fact]
        public void Each_op_calls_the_engine()
        {
            using var f = NewFixture();

            var status = Ask(f, Approver, PeerLevel.Elevated, Ops.Status);
            Assert.True(status.Ok);
            Assert.Equal(2, status.Status!.Frozen.Count);
            Assert.Equal(2, status.Status.WithoutInternet.Count);

            f.History.Append(new EngineAlert(Verdict.LogOnly, "algo pasó", null, null, DateTime.UtcNow));
            var history = Ask(f, Tray, PeerLevel.Tray, Ops.History, count: 10);
            Assert.True(history.Ok);
            Assert.Contains(history.History!, e => e.Reason == "algo pasó");

            var close = Ask(f, Tray, PeerLevel.Tray, Ops.CloseGroup, "g-mine");
            Assert.True(close.Ok, close.Error);
            Assert.DoesNotContain(close.Status!.Frozen, g => g.Group == "g-mine");

            var release = Ask(f, Approver, PeerLevel.Elevated, Ops.ReleaseGroup, "g-other", expectedPath: @"C:\Users\x\AppData\Local\Temp\p902.exe");
            Assert.True(release.Ok, release.Error);
            Assert.Empty(release.Status!.Frozen);

            var keep = Ask(f, Tray, PeerLevel.Tray, Ops.KeepBlocked, "n-mine");
            Assert.True(keep.Ok, keep.Error);
            Assert.True(keep.Status!.WithoutInternet.Single(n => n.Id == "n-mine").Dismissed);

            var allow = Ask(f, Approver, PeerLevel.Elevated, Ops.AllowNetwork, "n-other", expectedPath: @"C:\Users\x\AppData\Local\Temp\n-other.exe");
            Assert.True(allow.Ok, allow.Error);
            Assert.Contains(f.Actions.Calls, c => c.StartsWith("unblock "));
            Assert.DoesNotContain(allow.Status!.WithoutInternet, n => n.Id == "n-other");

            var closeProgram = Ask(f, Tray, PeerLevel.Tray, Ops.CloseProgram, "n-mine");
            Assert.True(closeProgram.Ok, closeProgram.Error);
            Assert.Empty(closeProgram.Status!.WithoutInternet);

            var remove = Ask(f, Tray, PeerLevel.Tray, Ops.RemoveApproval, "ap-1");
            Assert.True(remove.Ok, remove.Error);
            Assert.DoesNotContain(remove.Status!.Approvals, a => a.Id == "ap-1");

            var freezing = Ask(f, Tray, PeerLevel.Tray, Ops.EnableFreezing);
            Assert.True(freezing.Ok);
            Assert.True(freezing.Status!.FreezingEnabled);

            Assert.False(Ask(f, Tray, PeerLevel.Tray, "nope").Ok);
        }

        [Fact]
        public void Status_of_a_tray_client_is_its_session()
        {
            using var f = NewFixture();

            var mine = Ask(f, Tray, PeerLevel.Tray, Ops.Status).Status!;
            Assert.Equal("g-mine", Assert.Single(mine.Frozen).Group);
            Assert.Equal("n-mine", Assert.Single(mine.WithoutInternet).Id);

            var all = Ask(f, Approver, PeerLevel.Elevated, Ops.Status).Status!;
            Assert.Equal(2, all.Frozen.Count);
            Assert.Equal(2, all.WithoutInternet.Count);
        }

        [Fact]
        public void A_tray_client_cannot_decide_what_it_cannot_see()
        {
            using var f = NewFixture();

            foreach (var (op, id) in new[] { (Ops.CloseGroup, "g-other"), (Ops.KeepBlocked, "n-other"), (Ops.CloseProgram, "n-other"), (Ops.CloseGroup, "nothing") })
            {
                var r = Ask(f, Tray, PeerLevel.Tray, op, id);
                Assert.False(r.Ok, op);
                Assert.Equal("no encontrado", r.Error);
            }
            Assert.Empty(f.Actions.Calls);
            Assert.Equal(2, Ask(f, Approver, PeerLevel.Elevated, Ops.Status).Status!.Frozen.Count);
        }

        [Fact]
        public void History_count_is_clamped()
        {
            using var f = NewFixture();
            for (var i = 0; i < 3; i++) f.History.Append(new EngineAlert(Verdict.LogOnly, "línea " + i, null, null, DateTime.UtcNow));

            Assert.Single(Ask(f, Tray, PeerLevel.Tray, Ops.History, count: 0).History!);
            Assert.True(Ask(f, Tray, PeerLevel.Tray, Ops.History, count: 100000).Ok);
        }

        [Fact]
        public async System.Threading.Tasks.Task A_status_poll_returns_when_the_engine_changes()
        {
            using var f = NewFixture();
            var version = Ask(f, Tray, PeerLevel.Tray, Ops.Status).Status!.Version;
            var poll = System.Threading.Tasks.Task.Run(() => Ask(f, Tray, PeerLevel.Tray, Ops.Status, after: version));
            await System.Threading.Tasks.Task.Delay(200);
            Assert.False(poll.IsCompleted);
            f.Engine.EnableFreezing();
            var done = await System.Threading.Tasks.Task.WhenAny(poll, System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(10)));
            Assert.Same(poll, done);
            Assert.True((await poll).Status!.Version > version);
        }

        [Fact]
        public void Keeping_a_notice_blocked_twice_is_not_an_error_and_a_notice_that_is_gone_is_not_found()
        {
            using var f = NewFixture();
            Assert.True(Ask(f, Tray, PeerLevel.Tray, Ops.KeepBlocked, "n-mine").Ok);
            var again = Ask(f, Tray, PeerLevel.Tray, Ops.KeepBlocked, "n-mine");
            Assert.True(again.Ok, again.Error);
            Assert.True(again.Status!.WithoutInternet.Single(n => n.Id == "n-mine").Dismissed);

            Assert.True(Ask(f, Tray, PeerLevel.Tray, Ops.CloseProgram, "n-mine").Ok);
            var gone = Ask(f, Tray, PeerLevel.Tray, Ops.CloseProgram, "n-mine");
            Assert.False(gone.Ok);
            Assert.Equal("no encontrado", gone.Error);
        }

        [Fact]
        public async System.Threading.Tasks.Task A_status_poll_ends_at_once_when_the_service_is_stopping()
        {
            using var f = NewFixture();
            var version = Ask(f, Tray, PeerLevel.Tray, Ops.Status).Status!.Version;
            using var stop = new System.Threading.CancellationTokenSource();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var poll = System.Threading.Tasks.Task.Run(() => Ask(f, Tray, PeerLevel.Tray, Ops.Status, after: version, stop: stop.Token));
            await System.Threading.Tasks.Task.Delay(300);
            Assert.False(poll.IsCompleted);
            stop.Cancel();
            var done = await System.Threading.Tasks.Task.WhenAny(poll, System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(5)));
            Assert.Same(poll, done);
            Assert.True((await poll).Ok);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), watch.Elapsed.ToString());
        }

        [Fact]
        public async System.Threading.Tasks.Task Stopping_with_a_long_poll_in_flight_is_quick()
        {
            using var f = NewFixture();
            var version = Ask(f, Tray, PeerLevel.Tray, Ops.Status).Status!.Version;
            var stop = new System.Threading.CancellationTokenSource();
            var server = new FabxPipeServer("FABX-Test-" + Guid.NewGuid().ToString("N"),
                (r, p, l) => PipeHandler.Handle(f.Engine, f.History, r, p, l, stop.Token), _ => PeerLevel.Tray, _ => { });
            var running = new RunningFabx(f.Engine, server, stop);
            var poll = System.Threading.Tasks.Task.Run(() => Ask(f, Tray, PeerLevel.Tray, Ops.Status, after: version, stop: stop.Token));
            await System.Threading.Tasks.Task.Delay(300);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            running.Dispose();
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), watch.Elapsed.ToString());
            Assert.Same(poll, await System.Threading.Tasks.Task.WhenAny(poll, System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(2))));
            Assert.True(stop.IsCancellationRequested);
        }
    }
}
