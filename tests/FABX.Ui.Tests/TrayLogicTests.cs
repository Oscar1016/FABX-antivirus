using System.Collections.Generic;
using Fabx.Core.Engine;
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
