using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Fabx.Core.Engine;
using Fabx.Core.Ipc;
using Fabx.Core.State;
using Xunit;

namespace Fabx.Ui.Tests
{
    public class TrayLogicTests
    {
        private static EngineStatus Status(string engine, long version) => new() { EngineId = engine, Version = version };

        [Fact]
        public void Same_version_while_online_is_unchanged()
        {
            Assert.Equal(StatusChange.Unchanged, TrayLogic.Classify(Status("e", 4), Status("e", 4), wasOnline: true));
        }

        [Fact]
        public void Same_version_after_an_outage_is_processed_but_does_not_reload_the_history()
        {
            Assert.Equal(StatusChange.Changed, TrayLogic.Classify(Status("e", 4), Status("e", 4), wasOnline: false));
            Assert.False(TrayLogic.NeedsHistoryRefresh(Status("e", 4), Status("e", 4)));
        }

        [Fact]
        public void Newer_version_or_other_engine_is_a_change_and_reloads_the_history()
        {
            Assert.Equal(StatusChange.Changed, TrayLogic.Classify(Status("e", 4), Status("e", 5), true));
            Assert.Equal(StatusChange.Changed, TrayLogic.Classify(null, Status("e", 1), true));
            Assert.Equal(StatusChange.Changed, TrayLogic.Classify(Status("e", 9), Status("f", 1), true));
            Assert.True(TrayLogic.NeedsHistoryRefresh(Status("e", 4), Status("e", 5)));
            Assert.True(TrayLogic.NeedsHistoryRefresh(Status("e", 9), Status("f", 1)));
            Assert.True(TrayLogic.NeedsHistoryRefresh(null, Status("e", 1)));
        }

        [Fact]
        public void Older_version_of_the_same_engine_is_stale()
        {
            Assert.Equal(StatusChange.Stale, TrayLogic.Classify(Status("e", 5), Status("e", 4), true));
        }

        [Theory]
        [InlineData("release", "g1", false, "release \"g1\"")]
        [InlineData("allow-network", "n 1", true, "allow-network \"n 1\" --folder")]
        public void Approve_arguments_quote_the_id_as_one_token(string verb, string id, bool folder, string expected)
        {
            Assert.Equal(expected, TrayLogic.ApproveArguments(verb, id, folder));
        }

        [Theory]
        [InlineData("")]
        [InlineData("a\"b")]
        [InlineData("a\\")]
        [InlineData(@"C:\x\")]
        [InlineData("a\nb")]
        [InlineData("a\0b")]
        public void Approve_arguments_refuse_ids_that_are_not_one_safe_token(string id)
        {
            Assert.Null(TrayLogic.ApproveArguments("release", id, false));
        }

        [Fact]
        public void Approve_arguments_accept_path_keyed_ids_with_inner_backslashes()
        {
            Assert.Equal(@"allow-network ""C:\USERS\ANA\TOOL.EXE""", TrayLogic.ApproveArguments("allow-network", @"C:\USERS\ANA\TOOL.EXE", false));
            Assert.True(TrayLogic.IsSafeId(@"C:\a\b"));
            Assert.False(TrayLogic.IsSafeId(@"C:\a\b\"));
        }

        [Theory] // I1: 30 alerts must not be 30 always-on-top windows
        [InlineData(0, 3)]
        [InlineData(2, 1)]
        [InlineData(3, 0)]
        [InlineData(7, 0)]
        public void At_most_three_alert_windows_are_open_at_once(int open, int room)
        {
            Assert.Equal(3, TrayLogic.MaxAlertWindows);
            Assert.Equal(room, TrayLogic.AlertRoom(open));
        }

        [Fact] // M4: "demasiadas conexiones" is retried with a short backoff, 3 tries over about 2 seconds
        public void A_busy_answer_is_retried_with_a_short_backoff_and_then_given_up()
        {
            var sleeps = new List<TimeSpan>();
            var calls = 0;
            var answer = TrayLogic.SendWithRetry(() => { calls++; return PipeResponse.Fail("demasiadas conexiones"); }, sleeps.Add);
            Assert.Equal(3, calls);
            Assert.Equal("demasiadas conexiones", answer.Error);
            Assert.Equal(2, sleeps.Count);
            Assert.InRange(sleeps.Aggregate(TimeSpan.Zero, (a, b) => a + b), TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(2.5));
        }

        [Fact]
        public void A_busy_answer_that_clears_is_returned_and_other_answers_are_never_retried()
        {
            var calls = 0;
            var ok = TrayLogic.SendWithRetry(() => ++calls < 3 ? PipeResponse.Fail("demasiadas conexiones") : new PipeResponse { Ok = true }, _ => { });
            Assert.True(ok.Ok);
            Assert.Equal(3, calls);

            calls = 0;
            var failed = TrayLogic.SendWithRetry(() => { calls++; return PipeResponse.Fail("no se pudo"); }, _ => Assert.Fail("no sleep"));
            Assert.Equal(1, calls);
            Assert.Equal("no se pudo", failed.Error);
            // An exception is the caller's to handle: nothing is retried.
            calls = 0;
            Assert.Throws<TimeoutException>(() => TrayLogic.SendWithRetry(() => { calls++; throw new TimeoutException(); }, _ => { }));
            Assert.Equal(1, calls);
        }

        [Fact] // M8: the tray and the helper compare the server's image path in its long form, like the service does
        public void The_expected_server_is_the_service_in_the_long_form_of_the_folder()
        {
            var dir = Path.Combine(Path.GetTempPath(), "fabx-a-folder-with-a-long-name-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                Assert.Equal(Path.Combine(dir, "FABX.Service.exe"), TrayLogic.ServerImageIn(dir), ignoreCase: true);
                Assert.Equal(Path.Combine(Fabx.Core.Ipc.FolderAccess.LongPath(dir), "FABX.Service.exe"), TrayLogic.ServerImageIn(dir));
            }
            finally { Directory.Delete(dir); }
            Assert.Equal(@"C:\no\such\folder\FABX.Service.exe", TrayLogic.ServerImageIn(@"C:\no\such\folder"));   // what does not exist stays as it is
        }

        [Fact]
        public void A_new_engine_makes_pending_groups_and_notices_new_again()
        {
            var before = new EngineStatus { EngineId = "e1", Version = 5 };
            before.Frozen.Add(new FrozenGroupView { Group = "g1" });
            before.WithoutInternet.Add(new NetworkNoticeView { Id = "n1" });
            var after = new EngineStatus { EngineId = "e2", Version = 1 };
            after.Frozen.Add(new FrozenGroupView { Group = "g1" });
            after.WithoutInternet.Add(new NetworkNoticeView { Id = "n1" });

            var same = TrayState.Next(before, new EngineStatus { EngineId = "e1", Version = 6, Frozen = before.Frozen, WithoutInternet = before.WithoutInternet });
            Assert.Empty(same.NewGroups);
            Assert.Empty(same.NewNotices);

            var restarted = TrayState.Next(before, after);
            Assert.Single(restarted.NewGroups);
            Assert.Single(restarted.NewNotices);
        }
    }
}
