using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Fabx.Core.Config;
using Fabx.Core.Engine;
using Fabx.Core.Identity;
using Fabx.Core.State;
using Xunit;

namespace Fabx.Core.Tests
{
    // A caught thief also loses its internet (S2), and nobody can wake a frozen thief (S3).
    public partial class FabxEngineTests
    {
        private static readonly string HelperPath = TestHelper.Path;

        /// <summary>The helper opens a decoy and is identified by the engine itself: a real freeze decision with a real process.</summary>
        private static string FreezeByDecoy(FabxEngine engine, Process p)
        {
            engine.OwnerCheck = _ => false;
            engine.Handle(new DecoyOpened(p.Id, DateTime.UtcNow, @"C:\cebo", "cebo"), who: null);
            return Assert.Single(engine.CurrentState.Pending, x => x.Pid == p.Id).GroupKey;
        }

        private static bool Blocks(FakeActions fake, string path)
        {
            lock (fake.Frozen) return fake.Blocked.Contains(path, StringComparer.OrdinalIgnoreCase);
        }

        [Fact] // the engine freezes the process it decided on, not whatever has that PID by then
        public void The_engine_freezes_with_the_start_time_it_saw()
        {
            var (engine, fake) = NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(100);
                FreezeByDecoy(engine, p);
                var key = Assert.Single(fake.FrozenKeys);
                Assert.Equal(p.Id, key.Pid);
                Assert.True((key.StartUtc - p.StartTime.ToUniversalTime()).Duration() < TimeSpan.FromSeconds(1));
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void A_real_freeze_with_the_wrong_start_time_leaves_the_process_alone()
        {
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(200);
                var actions = new DefaultEngineActions(new History(TempFiles.NewDir("h")));
                Assert.False(actions.Freeze(new[] { new Fabx.Core.Freezing.ProcessKey(p.Id, p.StartTime.ToUniversalTime().AddHours(1)) }));
                Assert.False(Suspension.HasSuspendedThread(p));
            }
            finally { p.Kill(); }
        }

        // ---- S2: the internet goes with the freeze ----------------------------------------

        [Theory] // a rule is per path: for a shared program it would cut every copy on the PC (all of Chrome, all of PowerShell)
        [InlineData(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", true)]      // signed script host, Windows folder
        [InlineData(@"C:\Users\ana\AppData\Local\Programs\Python\python.exe", true)]          // script host in a user folder
        [InlineData(@"C:\Program Files\Tool\tool.exe", false)]                                     // unsigned, but only administrators write there
        public void A_shared_or_system_program_only_loses_its_own_connections(string imagePath, bool signed)
        {
            var (engine, fake) = NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(100);
                var who = signed ? SignedLive(p, imagePath, "Microsoft Windows") : UnsignedLive(p, imagePath);
                engine.Handle(new DecoyOpened(p.Id, DateTime.UtcNow, @"C:\cebo", "cebo"), who);
                Assert.Single(engine.CurrentState.Pending, x => x.Pid == p.Id);
                Assert.Empty(fake.Quarantined);
                Assert.False(Blocks(fake, imagePath));
                lock (fake.Frozen) Assert.Contains("cutconnections " + p.Id, fake.Calls);
                Assert.False(Assert.Single(engine.CurrentState.Pending).NetworkBlocked);
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void A_freeze_cuts_the_culprits_internet_and_says_so()
        {
            var (engine, fake) = NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(100);
                FreezeByDecoy(engine, p);
                Assert.Equal(p.Id, Assert.Single(fake.Quarantined).Pid);
                Assert.True(Blocks(fake, HelperPath));
                Assert.True(Assert.Single(engine.CurrentState.Pending).NetworkBlocked);
                Assert.Contains(fake.Alerts, a => a.Verdict == Verdict.LogOnly && a.Reason.Contains("sin internet mientras siga congelado"));
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void A_browser_debug_freeze_cuts_the_launchers_internet_and_only_the_browsers_connections()
        {
            var (engine, fake) = NewEngine();
            using var parent = TestHelper.Start("wait");
            Thread.Sleep(50);
            using var browser = TestHelper.Start("wait", "--remote-debugging-port=9222");
            try
            {
                var who = StandardUser(browser.Id)! with
                {
                    ImagePath = @"C:\Program Files\Google\Chrome\Application\chrome.exe",
                    ParentPid = parent.Id,
                    Signature = new SignatureInfo(SignatureState.Valid, "Google LLC"),
                    IsElevated = false,
                };
                engine.Handle(new ProcessStarted(browser.Id, DateTime.UtcNow, parent.Id), who);
                // The launcher (its own program, in a user folder) gets a rule; Chrome does not, or every Chrome on the PC would lose
                // its internet: only the driven browser's own connections are cut.
                Assert.Equal(new[] { parent.Id }, fake.Quarantined.Select(q => q.Pid));
                lock (fake.Frozen) Assert.Contains("cutconnections " + browser.Id, fake.Calls);
                Assert.True(Assert.Single(engine.CurrentState.Pending, m => m.Pid == parent.Id).NetworkBlocked);
                Assert.False(Assert.Single(engine.CurrentState.Pending, m => m.Pid == browser.Id).NetworkBlocked);
            }
            finally { parent.Kill(); browser.Kill(); }
        }

        [Fact]
        public void A_cut_that_failed_leaves_nothing_to_undo()
        {
            var (engine, fake) = NewEngine();
            fake.QuarantineResult = NetworkQuarantineResult.Failed;
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(100);
                var group = FreezeByDecoy(engine, p);
                Assert.False(Assert.Single(engine.CurrentState.Pending).NetworkBlocked);
                Assert.Contains(fake.Alerts, a => a.Verdict == Verdict.LogOnly && a.Reason.Contains("no se pudo dejar sin internet"));
                engine.Release(group);
                Assert.Empty(fake.Unblocked);
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void Releasing_a_group_gives_its_internet_back()
        {
            var (engine, fake) = NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(100);
                var group = FreezeByDecoy(engine, p);
                Assert.Equal(GroupOutcome.Done, engine.Release(group));
                Assert.Contains(HelperPath, fake.Unblocked, StringComparer.OrdinalIgnoreCase);
                Assert.False(Blocks(fake, HelperPath));
                Assert.Empty(engine.CurrentState.PendingUnblocks);
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void Closing_a_group_gives_its_internet_back()
        {
            var (engine, fake) = NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(100);
                var group = FreezeByDecoy(engine, p);
                Assert.Equal(GroupOutcome.Done, engine.Close(group));
                Assert.Contains(HelperPath, fake.Unblocked, StringComparer.OrdinalIgnoreCase);
                Assert.False(Blocks(fake, HelperPath));
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void A_path_blocked_by_two_pending_groups_is_unblocked_only_when_both_end()
        {
            var (engine, fake) = NewEngine();
            using var a = TestHelper.Start("wait");
            using var b = TestHelper.Start("wait");   // the same program file: the same rule
            try
            {
                Thread.Sleep(100);
                var first = FreezeByDecoy(engine, a);
                var second = FreezeByDecoy(engine, b);
                Assert.NotEqual(first, second);
                engine.Release(first);
                Assert.Empty(fake.Unblocked);
                Assert.True(Blocks(fake, HelperPath));
                engine.Release(second);
                Assert.Contains(HelperPath, fake.Unblocked, StringComparer.OrdinalIgnoreCase);
                Assert.False(Blocks(fake, HelperPath));
            }
            finally { a.Kill(); b.Kill(); }
        }

        [Fact]
        public void A_group_decided_while_its_rule_is_being_made_does_not_leave_the_rule_behind()
        {
            var (engine, fake) = NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(100);
                fake.OnQuarantine = _ =>
                {
                    fake.OnQuarantine = null;
                    engine.Release(Assert.Single(engine.CurrentState.Pending).GroupKey);
                };
                engine.OwnerCheck = _ => false;
                engine.Handle(new DecoyOpened(p.Id, DateTime.UtcNow, @"C:\cebo", "cebo"), who: null);
                Assert.Empty(engine.CurrentState.Pending);
                Assert.False(Blocks(fake, HelperPath));
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void A_rule_that_cannot_be_removed_when_the_group_ends_is_retried_by_the_self_check()
        {
            var (engine, fake) = NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(100);
                var group = FreezeByDecoy(engine, p);
                fake.UnblockWorks = false;
                engine.Release(group);
                Assert.Equal(HelperPath, Assert.Single(engine.CurrentState.PendingUnblocks).Path, ignoreCase: true);
                Assert.True(Blocks(fake, HelperPath));

                fake.UnblockWorks = true;
                engine.SelfCheck();
                Assert.Empty(engine.CurrentState.PendingUnblocks);
                Assert.False(Blocks(fake, HelperPath));
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void The_self_check_does_not_retry_a_rule_a_pending_group_still_needs()
        {
            var (engine, fake) = NewEngine();
            const string path = @"C:\Users\ana\Downloads\ladron.exe";
            using var p = TestHelper.Start("wait");
            try
            {
                var member = Member(p, FreezeKind.Decoy, MemberRole.Culprit, "g1", path);
                member.NetworkBlocked = true;
                engine.CurrentState.Pending.Add(member);
                fake.Blocked.Add(path);
                engine.CurrentState.PendingUnblocks.Add(new PendingUnblock { ApprovalId = ThiefNetwork.FreezeApprovalId, Path = path });
                engine.SelfCheck();
                Assert.Empty(fake.Unblocked);
                Assert.Contains(path, fake.Blocked);
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void The_migration_keeps_the_rules_of_pending_groups_and_removes_the_others()
        {
            var (engine, fake) = NewEngine();
            const string held = @"C:\Users\ana\Downloads\ladron.exe";
            const string stray = @"C:\Users\ana\Downloads\viejo.exe";
            using var p = TestHelper.Start("wait");
            try
            {
                var member = Member(p, FreezeKind.Decoy, MemberRole.Culprit, "g1", held);
                member.NetworkBlocked = true;
                engine.CurrentState.Pending.Add(member);
                fake.Blocked.Add(held);
                fake.Blocked.Add(stray);
                engine.MigrateRemovedRules();
                Assert.Equal(new[] { held }, fake.Blocked);
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void A_pending_group_whose_process_is_gone_at_start_gives_its_internet_back()
        {
            var (engine, fake) = NewEngine();
            const string path = @"C:\Users\ana\Downloads\ladron.exe";
            engine.CurrentState.Pending.Add(new PendingFreeze { Pid = 987_650, StartTimeUtc = DateTime.UtcNow.AddHours(-1), ImagePath = path, Group = "old", Kind = FreezeKind.Decoy, NetworkBlocked = true });
            fake.Blocked.Add(path);
            engine.RecoverPending();
            Assert.Empty(engine.CurrentState.Pending);
            Assert.Contains(path, fake.Unblocked);
            Assert.Empty(fake.Blocked);
        }

        // ---- S3: nobody can wake a frozen thief --------------------------------------------

        [Fact]
        public void A_member_that_was_woken_gets_its_group_killed_its_file_quarantined_and_an_alert_raised()
        {
            var (engine, fake) = NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(100);
                FreezeByDecoy(engine, p);
                engine.WatchdogTick();
                Assert.Empty(fake.Killed);   // still frozen: nothing happens

                fake.NotFrozen.Add(p.Id);
                engine.WatchdogTick();

                Assert.Contains(fake.Killed, k => k.Pid == p.Id);
                Assert.Contains(fake.Calls, c => c.StartsWith("quarantinefile " + HelperPath, StringComparison.OrdinalIgnoreCase));
                Assert.Empty(engine.CurrentState.Pending);
                var alert = Assert.Single(fake.Alerts, a => a.Verdict == Verdict.AlertOnly);
                Assert.Equal("Otro programa intentó descongelar a FABX.TestHelper.exe: lo he cerrado y he puesto su archivo en cuarentena", alert.Reason);
                Assert.Contains(engine.Status(null).RecentAlerts, a => a.Reason == alert.Reason);   // it reaches the tray
                // The file is gone: its rule goes with it.
                Assert.False(Blocks(fake, HelperPath));
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void A_woken_group_whose_file_could_not_be_moved_is_still_closed_and_keeps_its_rule()
        {
            var (engine, fake) = NewEngine();
            fake.FileResult = Fabx.Core.Quarantine.QuarantineFileResult.Failed;
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(100);
                FreezeByDecoy(engine, p);
                fake.NotFrozen.Add(p.Id);
                engine.WatchdogTick();
                Assert.Contains(fake.Killed, k => k.Pid == p.Id);
                Assert.Empty(engine.CurrentState.Pending);
                Assert.Equal("Otro programa intentó descongelar a FABX.TestHelper.exe: lo he cerrado", Assert.Single(fake.Alerts, a => a.Verdict == Verdict.AlertOnly).Reason);
                Assert.True(Blocks(fake, HelperPath));   // the program is still there: it stays without internet
            }
            finally { p.Kill(); }
        }

        /// <summary>A copy of the helper is caught, woken by somebody and closed, and its file cannot be moved.</summary>
        private static (FabxEngine Engine, FakeActions Fake, string Thief, string StateDir) WokenThiefWhoseFileStayed()
        {
            var state = TempFiles.NewDir("state");
            var (engine, fake) = NewEngine(stateDir: state);
            fake.FileResult = Fabx.Core.Quarantine.QuarantineFileResult.Failed;
            var thief = Path.Combine(TempFiles.NewDir("descargas"), "ladron.exe");
            File.Copy(HelperPath, thief);
            using var p = Process.Start(new ProcessStartInfo(thief, "wait") { UseShellExecute = false, CreateNoWindow = true })!;
            try
            {
                Thread.Sleep(100);
                FreezeByDecoy(engine, p);
                fake.NotFrozen.Add(p.Id);
                engine.WatchdogTick();
                Assert.Empty(engine.CurrentState.Pending);
                Assert.True(Blocks(fake, thief));
            }
            finally { p.Kill(); p.WaitForExit(5000); }
            return (engine, fake, thief, state);
        }

        [Fact] // it was taken for a rule left over from 0.2.x and removed at the next start
        public void The_rule_of_a_woken_thief_whose_file_stayed_survives_a_restart()
        {
            var (_, before, thief, state) = WokenThiefWhoseFileStayed();
            var (engine, fake) = NewEngine(stateDir: state);
            fake.Blocked.AddRange(before.Blocked);
            const string stray = @"C:\Users\ana\Downloads\viejo.exe";
            fake.Blocked.Add(stray);
            engine.MigrateRemovedRules();
            Assert.Equal(new[] { thief }, fake.Blocked);
            engine.SelfCheck();
            Assert.True(Blocks(fake, thief));
        }

        [Theory] // a name like setup.exe can be another program tomorrow
        [InlineData(true)]
        [InlineData(false)]
        public void The_rule_goes_when_the_thiefs_file_is_gone_or_is_another_one(bool replaced)
        {
            var (engine, fake, thief, _) = WokenThiefWhoseFileStayed();
            if (replaced) File.WriteAllText(thief, "otro programa"); else File.Delete(thief);
            engine.SelfCheck();
            Assert.False(Blocks(fake, thief));
            Assert.Empty(engine.CurrentState.KeptBlocks);
            Assert.Contains(fake.Alerts, a => a.Verdict == Verdict.LogOnly && a.Reason.Contains("ladron.exe") && a.Reason.Contains("vuelve a tener internet"));
        }

        [Fact]
        public void Saying_it_is_mine_gives_a_kept_program_its_internet_back()
        {
            var (engine, fake, thief, _) = WokenThiefWhoseFileStayed();
            using var again = Process.Start(new ProcessStartInfo(thief, "wait") { UseShellExecute = false, CreateNoWindow = true })!;
            try
            {
                Thread.Sleep(100);
                var group = FreezeByDecoy(engine, again);
                engine.Release(group);
                Assert.False(Blocks(fake, thief));
                Assert.Empty(engine.CurrentState.KeptBlocks);
            }
            finally { again.Kill(); }
        }

        [Fact] // point 2 of the third review: a kept rule can be seen and taken back
        public void The_status_lists_the_programs_without_internet_and_the_user_can_give_it_back()
        {
            var (engine, fake, thief, state) = WokenThiefWhoseFileStayed();
            var version = engine.Status(1).Version;
            var blocked = Assert.Single(engine.Status(1).Blocked);
            Assert.Equal(thief, blocked.ImagePath);
            Assert.Equal(64, blocked.Sha256.Length);
            Assert.InRange(DateTime.UtcNow - blocked.SinceUtc, TimeSpan.Zero, TimeSpan.FromMinutes(5));

            Assert.False(engine.ReturnNetwork(@"C:\otro.exe"));
            Assert.True(Blocks(fake, thief));
            Assert.True(engine.ReturnNetwork(thief.ToUpperInvariant()));
            Assert.False(Blocks(fake, thief));
            Assert.Empty(engine.Status(1).Blocked);
            Assert.True(engine.Status(1).Version > version, "the tray hears about it");
            Assert.False(engine.ReturnNetwork(thief));
            Assert.Contains(fake.Alerts, a => a.Verdict == Verdict.LogOnly && a.Reason == "el usuario devolvió internet a LADRON.EXE");
            Assert.Empty(new StateStore(state).Load().KeptBlocks);
        }

        [Fact] // the same program is caught again: its group needs the rule until it ends
        public void Giving_the_internet_back_does_not_touch_the_rule_of_a_group_that_is_frozen_now()
        {
            var (engine, fake, thief, _) = WokenThiefWhoseFileStayed();
            using var again = Process.Start(new ProcessStartInfo(thief, "wait") { UseShellExecute = false, CreateNoWindow = true })!;
            try
            {
                Thread.Sleep(100);
                FreezeByDecoy(engine, again);
                Assert.True(engine.ReturnNetwork(thief));
                Assert.True(Blocks(fake, thief));
                Assert.Empty(engine.Status(1).Blocked);
            }
            finally { again.Kill(); }
        }

        [Fact]
        public void Closing_the_same_thief_again_without_moving_its_file_keeps_the_rule()
        {
            var (engine, fake, thief, _) = WokenThiefWhoseFileStayed();
            using var again = Process.Start(new ProcessStartInfo(thief, "wait") { UseShellExecute = false, CreateNoWindow = true })!;
            try
            {
                Thread.Sleep(100);
                engine.Close(FreezeByDecoy(engine, again));
                Assert.True(Blocks(fake, thief));
                fake.FileResult = Fabx.Core.Quarantine.QuarantineFileResult.Moved;
            }
            finally { again.Kill(); }
        }

        [Fact]
        public void A_woken_child_closes_the_whole_group()
        {
            var (engine, fake) = NewEngine();
            using var culprit = TestHelper.Start("wait");
            using var child = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(100);
                engine.OwnerCheck = _ => false;
                engine.CurrentState.Pending.Add(Member(culprit, FreezeKind.Decoy, MemberRole.Culprit, "g1", HelperPath));
                engine.CurrentState.Pending.Add(Member(child, FreezeKind.Decoy, MemberRole.Child, "g1", HelperPath));
                fake.NotFrozen.Add(child.Id);
                engine.WatchdogTick();
                Assert.Contains(fake.Killed, k => k.Pid == culprit.Id);
                Assert.Contains(fake.Killed, k => k.Pid == child.Id);
                Assert.Empty(engine.CurrentState.Pending);
            }
            finally { culprit.Kill(); child.Kill(); }
        }

        [Fact]
        public void A_member_FABX_is_thawing_is_never_taken_for_woken()
        {
            var (engine, fake) = NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(100);
                var group = FreezeByDecoy(engine, p);
                // The timer fires in the middle of "Es mío": the process really is running by then.
                fake.OnResumeFully = pid => { fake.NotFrozen.Add(pid); engine.WatchdogTick(); };
                Assert.Equal(GroupOutcome.Done, engine.Release(group));
                Assert.Empty(fake.Killed);
                Assert.DoesNotContain(fake.Alerts, a => a.Verdict == Verdict.AlertOnly);
                Assert.Empty(engine.CurrentState.Pending);
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void An_old_admin_group_FABX_resumes_in_the_migration_is_never_taken_for_woken()
        {
            var (engine, fake) = NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(100);
                engine.CurrentState.Pending.Add(Member(p, FreezeKind.AdminRun, MemberRole.Culprit, "g1", @"C:\Users\ana\Downloads\admin.exe"));
                fake.OnResumeFully = pid => { fake.NotFrozen.Add(pid); engine.WatchdogTick(); };
                engine.MigrateRemovedRules();
                Assert.Empty(fake.Killed);
                Assert.Empty(engine.CurrentState.Pending);
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void A_member_whose_process_is_gone_is_left_alone_quietly()
        {
            var (engine, fake) = NewEngine();
            engine.CurrentState.Pending.Add(new PendingFreeze { Pid = 987_651, StartTimeUtc = DateTime.UtcNow.AddHours(-1), ImagePath = @"C:\Users\ana\Downloads\x.exe", Group = "old", Kind = FreezeKind.Decoy });
            fake.NotFrozen.Add(987_651);
            engine.WatchdogTick();
            Assert.Empty(fake.Killed);
            Assert.Empty(fake.Alerts);
            Assert.Single(engine.CurrentState.Pending);
            Assert.Equal(0, fake.RunningAgainCalls);   // nothing to ask about a process that is not there
        }

        [Fact]
        public void The_watchdog_asks_outside_the_engines_lock()
        {
            var (engine, fake) = NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(100);
                FreezeByDecoy(engine, p);
                var inside = false;
                fake.RunningAgainHook = () => inside |= Monitor.IsEntered(engine.GateForTests);
                engine.WatchdogTick();
                Assert.True(fake.RunningAgainCalls > 0);
                Assert.False(inside);
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void The_watchdog_timer_runs_only_while_groups_are_pending_and_closes_a_woken_one_by_itself()
        {
            var (engine, fake) = NewEngine();
            engine.WatchdogWithoutStart = true;
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(100);
                Assert.False(engine.WatchdogRunning);
                var group = FreezeByDecoy(engine, p);
                Assert.True(engine.WatchdogRunning);
                fake.NotFrozen.Add(p.Id);
                Assert.True(SpinWait.SpinUntil(() => { lock (fake.Frozen) return fake.Killed.Any(k => k.Pid == p.Id); }, 3000));
                Assert.True(SpinWait.SpinUntil(() => !engine.WatchdogRunning, 3000));   // empty: it stops itself
                Assert.Empty(engine.CurrentState.Pending);
            }
            finally { engine.Dispose(); p.Kill(); }
        }
    }
}
