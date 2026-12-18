using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Fabx.Core.Config;
using Fabx.Core.Engine;
using Fabx.Core.Freezing;
using Fabx.Core.Identity;
using Fabx.Core.Quarantine;
using Fabx.Core.State;
using Xunit;

namespace Fabx.Core.Tests
{
    public class FabxEngineTests
    {
        [Fact] // Review Focus 4
        public void Burst_of_decoy_opens_freezes_and_alerts_once()
        {
            var (engine, fake) = NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                var who = StandardUser(p.Id)!;
                for (var i = 0; i < 50; i++) engine.Handle(new DecoyOpened(p.Id, DateTime.UtcNow, $@"C:\cebo{i}", "cebo"), who);
                Assert.Single(fake.Frozen);
                Assert.Single(fake.Alerts, a => a.Verdict == Verdict.Freeze);
                Assert.Single(engine.CurrentState.Pending, x => x.Pid == p.Id);
            }
            finally { p.Kill(); }
        }

        [Fact] // Review Focus 4, without an identity: the engine captures it once and remembers the process
        public void Burst_without_identity_freezes_once()
        {
            var (engine, fake) = NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(100);
                for (var i = 0; i < 20; i++) engine.Handle(new DecoyOpened(p.Id, DateTime.UtcNow, $@"C:\cebo{i}", "cebo"), who: null);
                Assert.Single(fake.Frozen);
                Assert.Single(fake.Alerts);
            }
            finally { p.Kill(); }
        }

        [Fact] // Review Focus 3
        public void Event_for_a_process_that_started_later_is_ignored()
        {
            var (engine, fake) = NewEngine();
            var eventTime = DateTime.UtcNow.AddSeconds(-10);
            using var p = TestHelper.Start("wait");
            try
            {
                engine.Handle(new DecoyOpened(p.Id, eventTime, @"C:\cebo", "cebo"), who: null);   // engine captures with notStartedAfter
                Assert.Empty(fake.Frozen);
                Assert.Contains(fake.Alerts, a => a.Verdict == Verdict.AlertOnly && a.Reason.Contains("ya terminado"));
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void Freeze_includes_descendants()
        {
            var (engine, fake) = NewEngine();
            using var parent = TestHelper.Start("wait");
            using var child = TestHelper.Start("wait");
            try
            {
                engine.Tree.Started(parent.Id, 1, ProcessIdentity.StartTimeOf(parent.Id)!.Value);
                engine.Tree.Started(child.Id, parent.Id, ProcessIdentity.StartTimeOf(child.Id)!.Value);
                engine.Handle(new DecoyOpened(parent.Id, DateTime.UtcNow, @"C:\cebo", "cebo"), StandardUser(parent.Id));
                Assert.Equal(new[] { parent.Id, child.Id }.OrderBy(x => x), fake.Frozen.SelectMany(x => x).OrderBy(x => x));
                Assert.Equal(parent.Id, fake.Frozen[0].Single());   // the culprit first, on its own
            }
            finally { parent.Kill(); child.Kill(); }
        }

        [Fact] // review #4: a child that exited and whose PID was reused before the stop event arrived
        public void Descendant_with_a_reused_pid_is_not_frozen()
        {
            var (engine, fake) = NewEngine();
            using var parent = TestHelper.Start("wait");
            using var reused = TestHelper.Start("wait");
            try
            {
                var parentStart = ProcessIdentity.StartTimeOf(parent.Id)!.Value;
                engine.Tree.Started(parent.Id, 1, parentStart.AddMinutes(-10));
                engine.Tree.Started(reused.Id, parent.Id, parentStart.AddMinutes(-5));   // the tree remembers an older process with this PID
                engine.Handle(new DecoyOpened(parent.Id, DateTime.UtcNow, @"C:\cebo", "cebo"), StandardUser(parent.Id));
                Assert.DoesNotContain(fake.Frozen.SelectMany(x => x), pid => pid == reused.Id);
            }
            finally { parent.Kill(); reused.Kill(); }
        }

        [Fact] // review #4: children whose start event arrives after the freeze are frozen too
        public void Late_child_of_a_frozen_process_is_frozen()
        {
            var (engine, fake) = NewEngine();
            using var parent = TestHelper.Start("wait");
            try
            {
                engine.Handle(new DecoyOpened(parent.Id, DateTime.UtcNow, @"C:\cebo", "cebo"), StandardUser(parent.Id));
                var child = new ProcessIdentity(parent.Id + 100_000, parent.Id, @"C:\Program Files\App\helper.exe", "EE",
                    new SignatureInfo(SignatureState.Valid, "Some Vendor"), DateTime.UtcNow);
                engine.Handle(new ProcessStarted(child.Pid, DateTime.UtcNow, parent.Id), child);
                Assert.Contains(fake.Frozen, pids => pids.Contains(child.Pid));
            }
            finally { parent.Kill(); }
        }

        [Fact] // review #4: if the culprit cannot be frozen, nothing else is
        public void Real_freeze_stops_when_the_culprit_cannot_be_frozen()
        {
            using var child = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(200);
                var actions = new DefaultEngineActions(new History(TempFiles.NewDir("h")));
                Assert.False(actions.Freeze(new[] { 4, child.Id }));   // System: always refused
                Assert.False(IsSuspended(child));
            }
            finally { ProcessFreezer.Resume(child.Id); child.Kill(); }
        }

        [Fact] // admin tests watch the whole machine: they once froze another test's FABX.Service.exe
        public void Test_actions_freeze_only_the_test_helper()
        {
            using var other = Process.Start(new ProcessStartInfo("cmd.exe", "/k") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true })!;
            using var helper = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(200);
                var actions = new RecordingActions(new DefaultEngineActions(new History(TempFiles.NewDir("h"))));
                Assert.False(actions.Freeze(new[] { other.Id }));
                Assert.False(IsSuspended(other));
                Assert.True(actions.Freeze(new[] { helper.Id }));
                Assert.True(IsSuspended(helper));
            }
            finally
            {
                ProcessFreezer.Resume(other.Id); other.Kill();
                ProcessFreezer.Resume(helper.Id); helper.Kill();
            }
        }

        [Fact] // review #2: a decoy reader is frozen before it is identified, and thawed if it turns out to be allowed
        public void Decoy_reader_is_frozen_first_and_resumed_if_approved()
        {
            var (engine, fake) = NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(100);
                engine.CurrentState.Approvals.Add(Approvals.For(ApprovalKind.Resource, StandardUser(p.Id)!, @"C:\cebo"));
                engine.Handle(new DecoyOpened(p.Id, DateTime.UtcNow, @"C:\cebo", "cebo"), who: null);
                Assert.Equal(p.Id, fake.Frozen.Single().Single());
                Assert.Equal(new[] { p.Id }, fake.Resumed);
                Assert.Contains(fake.Alerts, a => a.Verdict == Verdict.LogOnly);
            }
            finally { p.Kill(); }
        }

        [Fact] // review #3: a reader that finished before it was identified (cmd /c copy) still raises an alert
        public void Guarded_file_read_by_a_process_that_already_exited_still_alerts()
        {
            var (engine, fake) = NewEngine();
            var p = TestHelper.Start("wait");
            Thread.Sleep(100);
            var pid = p.Id;
            var snapshot = ProcessIdentity.Peek(pid);
            Assert.NotNull(snapshot);
            var eventTime = DateTime.UtcNow;
            p.Kill(); p.WaitForExit(); p.Dispose();
            engine.Handle(new GuardedFileOpened(pid, eventTime, ChromeSpec.Path, ChromeSpec), null, snapshot);
            Assert.Empty(fake.Frozen);
            Assert.Contains(fake.Alerts, a => a.Verdict == Verdict.AlertOnly
                && string.Equals(a.Who?.ImagePath, TestHelper.Path, StringComparison.OrdinalIgnoreCase));
        }

        [Fact] // review #7: leveldb renames its files; a guarded '*' in the file name must match files created later
        public void Guarded_files_created_after_start_are_matched()
        {
            var profile = Profiles.NewProfile("ana", @"AppData\Roaming\discord\Local Storage\leveldb\000003.ldb");
            var config = FabxConfig.SafeDefault();
            config.GuardedFiles.Add(new GuardedFileSpec { Path = @"{AppData}\discord\Local Storage\leveldb\*.ldb", Label = "sesión de Discord" });
            var guarded = FabxEngine.ResolveGuarded(config, new[] { profile }, Array.Empty<string>());
            var folder = Path.Combine(profile.ProfileDir, @"AppData\Roaming\discord\Local Storage\leveldb");
            Assert.NotNull(guarded.Match(Path.Combine(folder, "000003.ldb")));
            Assert.NotNull(guarded.Match(Path.Combine(folder, "000099.ldb")));   // created after start
            Assert.Null(guarded.Match(Path.Combine(folder, "LOG")));
            Assert.Contains(folder, guarded.Folders, StringComparer.OrdinalIgnoreCase);
        }

        [Fact]
        public void Quarantine_is_remembered_and_its_script_host_child_is_frozen()
        {
            var (engine, fake) = NewEngine();
            using var parent = TestHelper.Start("wait");
            try
            {
                var who = StandardUser(parent.Id)!;   // unsigned, in a temp folder → no internet
                Seed(engine, who);   // an old state: this program was left without internet
                Assert.Contains(who.Sha256, engine.CurrentState.QuarantinedNetwork);

                var shell = new ProcessIdentity(parent.Id + 100_000, parent.Id, @"C:\Windows\System32\cmd.exe", "EE",
                    new SignatureInfo(SignatureState.Valid, "Microsoft Windows"), DateTime.UtcNow);
                engine.Handle(new ProcessStarted(shell.Pid, DateTime.UtcNow, parent.Id), shell);
                Assert.Contains(fake.Frozen, pids => pids.Contains(shell.Pid));
                Assert.Equal(FreezeKind.QuarantinedChild, Assert.Single(engine.CurrentState.Pending, x => x.Pid == shell.Pid).Kind);
            }
            finally { parent.Kill(); }
        }

        private static ProcessIdentity Shell(Process parent, int offset) =>
            new(parent.Id + 100_000 + offset, parent.Id, @"C:\Windows\System32\cmd.exe", "EE", new SignatureInfo(SignatureState.Valid, "Microsoft Windows"), DateTime.UtcNow);

        [Fact] // I1: the alert must name the program without internet that started the shell
        public void Status_of_a_shell_of_a_quarantined_program_names_that_program()
        {
            var (engine, _) = NewEngine();
            using var parent = TestHelper.Start("wait");
            try
            {
                var who = StandardUser(parent.Id)!;
                Seed(engine, who);
                var shell = Shell(parent, 0);
                engine.Handle(new ProcessStarted(shell.Pid, DateTime.UtcNow, parent.Id), shell);

                var group = Assert.Single(engine.Status(null).Frozen);
                Assert.Equal(FreezeKind.QuarantinedChild, group.Kind);
                Assert.Equal(FabxEngine.QuarantinedGroupKey(who), group.Group);
                Assert.Null(group.Launcher);   // no invented launcher
                Assert.Equal(shell.Pid, group.Culprit.Pid);
                var parentView = Assert.IsType<MemberView>(group.Parent);
                Assert.Equal(parent.Id, parentView.Pid);
                Assert.Equal(who.ImagePath, parentView.ImagePath, ignoreCase: true);
                Assert.Equal(who.Sha256, parentView.Sha256);
                Assert.Equal(who.StartTimeUtc, parentView.StartTimeUtc);
                Assert.Equal(nameof(SignatureState.Unsigned), parentView.SignatureState);
                // Saved with the member (and read back).
                var saved = Assert.Single(engine.CurrentState.Pending, p => p.Pid == shell.Pid);
                Assert.Equal((parent.Id, who.Sha256), (saved.ParentPid, saved.ParentSha256));
            }
            finally { parent.Kill(); }
        }

        [Fact] // I1: 30 "cmd /c" are one alert, not 30 windows
        public void Two_shells_of_one_quarantined_program_are_one_group_and_both_are_members()
        {
            var (engine, fake) = NewEngine();
            using var parent = TestHelper.Start("wait");
            try
            {
                Seed(engine, StandardUser(parent.Id)!);
                var first = Shell(parent, 0);
                var second = Shell(parent, 1);
                engine.Handle(new ProcessStarted(first.Pid, DateTime.UtcNow, parent.Id), first);
                engine.Handle(new ProcessStarted(second.Pid, DateTime.UtcNow, parent.Id), second);

                var group = Assert.Single(engine.Status(null).Frozen);
                Assert.Equal(new[] { first.Pid, second.Pid }, group.Members.Select(m => m.Pid).OrderBy(x => x));
                Assert.Equal(MemberRole.Culprit, engine.CurrentState.Pending.Single(p => p.Pid == first.Pid).Role);
                Assert.Equal(MemberRole.Child, engine.CurrentState.Pending.Single(p => p.Pid == second.Pid).Role);
                Assert.Contains(fake.Frozen, pids => pids.Contains(second.Pid));
                Assert.Equal(parent.Id, engine.CurrentState.Pending.Single(p => p.Pid == second.Pid).ParentPid);
            }
            finally { parent.Kill(); }
        }

        [Fact] // I1: "Cerrar" ends the frozen shells and the program without internet; it moves no file
        public void Close_of_shells_of_a_quarantined_program_kills_the_program_too()
        {
            var (engine, fake) = NewEngine();
            using var parent = TestHelper.Start("wait");
            try
            {
                var who = StandardUser(parent.Id)!;
                Seed(engine, who);
                var first = Shell(parent, 0);
                var second = Shell(parent, 1);
                engine.Handle(new ProcessStarted(first.Pid, DateTime.UtcNow, parent.Id), first);
                engine.Handle(new ProcessStarted(second.Pid, DateTime.UtcNow, parent.Id), second);

                Assert.Equal(GroupOutcome.Done, engine.Close(FabxEngine.QuarantinedGroupKey(who)));
                Assert.Contains(fake.Killed, k => k.Pid == parent.Id && k.Start == who.StartTimeUtc);
                // (The shells' PIDs here are made up, so they count as already ended: only the real parent is killed.)
                Assert.DoesNotContain(fake.Calls, c => c.StartsWith("quarantinefile"));
                Assert.Empty(engine.Status(null).Frozen);
            }
            finally { parent.Kill(); }
        }

        [Fact] // I1: never kill a PID that is no longer the program that was shown
        public void Close_does_not_kill_a_parent_whose_pid_is_another_process_now()
        {
            var (engine, fake) = NewEngine();
            using var parent = TestHelper.Start("wait");
            try
            {
                Seed(engine, StandardUser(parent.Id)!);
                var shell = Shell(parent, 0);
                engine.Handle(new ProcessStarted(shell.Pid, DateTime.UtcNow, parent.Id), shell);
                var member = engine.CurrentState.Pending.Single(p => p.Pid == shell.Pid);
                member.ParentStartUtc = member.ParentStartUtc.AddHours(-3);   // as if the PID had been reused

                engine.Close(member.GroupKey);
                Assert.DoesNotContain(fake.Killed, k => k.Pid == parent.Id);
                Assert.Contains(fake.Alerts, a => a.Reason.Contains("ya había terminado"));
            }
            finally { parent.Kill(); }
        }

        [Fact] // Plan 3 and 4 state files have no parent fields
        public void A_member_without_parent_fields_has_no_parent_view()
        {
            var (engine, _) = NewEngine();
            engine.CurrentState.Pending.Add(new PendingFreeze { Pid = 7, StartTimeUtc = DateTime.UtcNow, ImagePath = @"C:\Users\ana\Downloads\x.exe", Kind = FreezeKind.QuarantinedChild, Group = "old" });
            Assert.Null(Assert.Single(engine.Status(null).Frozen).Parent);
            var dir = TempFiles.NewDir("state");
            File.WriteAllText(Path.Combine(dir, "state.json"), "{\"pending\":[{\"pid\":7,\"imagePath\":\"x\"}]}");
            var loaded = new StateStore(dir).Load().Pending.Single();
            Assert.Equal((0, ""), (loaded.ParentPid, loaded.ParentImagePath));
        }

        [Fact] // a real wallet where a decoy would go must never be treated as a decoy (its own app would be frozen)
        public void Only_files_fabx_created_are_decoys()
        {
            var profile = Profiles.NewProfile("José Núñez", @"AppData\Roaming\Exodus\seed.seco", @"AppData\Roaming\Electrum\wallets\default_wallet", @"AppData\Roaming\atomic\x.log");
            var config = FabxConfig.SafeDefault();
            config.Decoys.Add(new DecoySpec { Path = @"{AppData}\Exodus\seed.seco", Label = "cartera Exodus" });
            config.Decoys.Add(new DecoySpec { Path = @"{AppData}\Electrum\wallets\default_wallet", Label = "cartera Electrum" });
            config.Decoys.Add(new DecoySpec { Path = @"{AppData}\atomic\x.log", Label = "cartera Atomic" });
            config.Decoys.Add(new DecoySpec { Path = @"{AppData}\Nada\missing.dat", Label = "no existe" });
            var exodus = Path.Combine(profile.ProfileDir, @"AppData\Roaming\Exodus\seed.seco");
            var atomic = Path.Combine(profile.ProfileDir, @"AppData\Roaming\atomic\x.log");
            var state = new FabxState();
            state.Inventory.Add(new CreatedItem { Path = exodus, Sha256 = ProcessIdentity.Sha256Of(exodus) });
            state.Inventory.Add(new CreatedItem { Path = atomic, Sha256 = "00" });   // FABX made it, but it has been replaced since

            var (decoys, realFiles) = FabxEngine.ResolveDecoys(config, new[] { profile }, state);

            Assert.Equal(new[] { exodus }, decoys.Keys);
            Assert.Equal("cartera Exodus", decoys[exodus].Label);
            Assert.Equal(2, realFiles.Count);   // Electrum (never created by FABX) and the replaced Atomic file
        }

        [Fact] // Review Focus 1-2
        public void Corrupt_config_and_state_are_reported_at_start()
        {
            var (engine, fake) = NewEngine(configError: "JSON inválido", corruptState: true);
            engine.ReportStartupProblems();
            Assert.Equal(2, fake.Alerts.Count(a => a.Verdict == Verdict.AlertOnly));
        }

        [Fact]
        public void History_rotates_after_one_megabyte()
        {
            var dir = TempFiles.NewDir("hist"); var h = new History(dir, maxFileBytes: 1_000_000);
            for (var i = 0; i < 6000; i++) h.Append(SampleAlert(new string('x', 200)));
            Assert.True(File.Exists(Path.Combine(dir, "history.1.jsonl")));
            Assert.True(new FileInfo(Path.Combine(dir, "history.jsonl")).Length <= 1_100_000);
            Assert.False(File.Exists(Path.Combine(dir, "history.3.jsonl")));
        }

        [Fact] // review (minor): 3 x 1 MB was far less than the 90 days of spec 5.6 on a busy PC
        public void Default_history_files_hold_five_megabytes()
        {
            var dir = TempFiles.NewDir("hist"); var h = new History(dir);
            for (var i = 0; i < 6000; i++) h.Append(SampleAlert(new string('x', 200)));
            Assert.False(File.Exists(Path.Combine(dir, "history.1.jsonl")));
            Assert.Equal(5_000_000, History.DefaultMaxFileBytes);
        }

        [Fact] // review (minor): once the user gives the parent internet, its shells are no longer frozen
        public void Script_host_of_a_quarantined_parent_that_was_approved_later_is_not_frozen()
        {
            var (engine, fake) = NewEngine();
            using var parent = TestHelper.Start("wait");
            try
            {
                var who = StandardUser(parent.Id)!;
                Seed(engine, who);
                engine.CurrentState.Approvals.Add(Approvals.For(ApprovalKind.Network, who, null));
                var shell = new ProcessIdentity(parent.Id + 100_000, parent.Id, @"C:\Windows\System32\cmd.exe", "EE",
                    new SignatureInfo(SignatureState.Valid, "Microsoft Windows"), DateTime.UtcNow);
                engine.Handle(new ProcessStarted(shell.Pid, DateTime.UtcNow, parent.Id), shell);
                Assert.DoesNotContain(fake.Frozen, pids => pids.Contains(shell.Pid));   // the parent was only frozen while its rule was created
            }
            finally { parent.Kill(); }
        }

        [Fact]
        public void History_keeps_spanish_text_and_reads_the_last_lines()
        {
            var h = new History(TempFiles.NewDir("hist"));
            h.Append(SampleAlert("abrió un cebo: cartera Exodus"));
            h.Append(SampleAlert("segundo"));
            var last = h.ReadLast(1);
            Assert.Contains("segundo", Assert.Single(last));
            Assert.Contains("abrió un cebo: cartera Exodus", h.ReadLast(5)[0]);
        }

        [Theory] // review I6: a reader held by a real file's oplock is frozen while identified, unless it has the owner's name
        [InlineData("chrome.exe", true)]
        [InlineData("FABX.TestHelper.exe", false)]
        public void A_reader_of_a_held_real_file_is_frozen_while_it_is_identified(string ownerExe, bool heldWhileIdentified)
        {
            var (engine, fake) = NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(100);
                var spec = new GuardedFileSpec { Path = @"C:\x\Login Data", Label = "contraseñas de prueba", Owners = { new OwnerSpec { ExeName = ownerExe, Signer = "Nadie" } } };
                engine.CurrentState.Approvals.Add(Approvals.For(ApprovalKind.Resource, StandardUser(p.Id)!, spec.Path));   // it may read it
                engine.Handle(new GuardedFileOpened(p.Id, DateTime.UtcNow, spec.Path, spec, Held: true), null);
                Assert.Equal(heldWhileIdentified ? new[] { "freeze " + p.Id, "resume " + p.Id } : Array.Empty<string>(), fake.Calls);
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void Prepare_decoys_plants_them_and_watches_only_fabx_files()
        {
            var profile = TestDecoys.Profile("ana", @"AppData\Roaming\Electrum\config");   // the real Electrum is installed
            var (engine, fake) = NewEngine(config: TestDecoys.Config(TestDecoys.Exodus, TestDecoys.Electrum), profile: profile);
            engine.PrepareDecoys();
            var decoy = Path.Combine(profile.ProfileDir, @"AppData\Roaming\Exodus\exodus.wallet\seed.seco");
            Assert.True(File.Exists(decoy));
            Assert.Equal(new[] { decoy }, engine.DecoyPaths);
            Assert.Contains(fake.Alerts, a => a.Verdict == Verdict.LogOnly && a.Reason.StartsWith("cebos: 1 creados, 1 omitidos"));
            Assert.Equal(3, engine.CurrentState.Inventory.Count);
        }

        [Fact] // the tray's dashboard shows how many decoys and real files are watched
        public void Status_reports_the_decoy_and_guarded_file_counts_and_moves_on_when_they_change()
        {
            var profile = TestDecoys.Profile("ana", @"AppData\Roaming\Wallet\real.dat");
            var config = TestDecoys.Config(TestDecoys.Exodus);
            config.GuardedFiles.Add(new GuardedFileSpec { Path = @"{AppData}\Wallet\real.dat", Label = "archivo real" });
            config.GuardedFiles.Add(new GuardedFileSpec { Path = @"{AppData}\Wallet\missing.dat", Label = "archivo que no existe" });
            var (engine, _) = NewEngine(config: config, profile: profile);
            Assert.Equal(0, engine.Status(null).Decoys);
            engine.PrepareDecoys();
            engine.SelfCheck();   // resolves the guarded files too (without Start it leaves watchers and oplocks alone)
            var status = engine.Status(null);
            Assert.Equal(1, status.Decoys);
            Assert.Equal(1, status.GuardedFiles);   // the file that is not there is not counted

            var decoy = Path.Combine(profile.ProfileDir, @"AppData\Roaming\Exodus\exodus.wallet\seed.seco");
            Assert.True(File.Exists(decoy));
            File.Delete(Path.Combine(profile.ProfileDir, @"AppData\Roaming\Wallet\real.dat"));
            var before = engine.Status(null).Version;
            engine.SelfCheck();
            Assert.Equal(0, engine.Status(null).GuardedFiles);
            Assert.True(engine.Status(null).Version > before);
        }

        [Fact] // Review Focus 1
        public void Real_app_starting_from_its_install_folder_retires_the_decoy_first()
        {
            var profile = TestDecoys.Profile("ana");
            var (engine, fake) = NewEngine(config: TestDecoys.Config(TestDecoys.Exodus), profile: profile);
            engine.PrepareDecoys();
            var decoy = Path.Combine(profile.ProfileDir, @"AppData\Roaming\Exodus\exodus.wallet\seed.seco");
            Assert.True(File.Exists(decoy));
            using var p = TestHelper.Start("wait");
            try
            {
                var exe = Path.Combine(profile.ProfileDir, @"AppData\Local\exodus\app-1\Exodus.exe");
                engine.Handle(new ProcessStarted(p.Id, DateTime.UtcNow, 1), SignedLive(p, exe, "Exodus Movement, Inc."));
                Assert.False(File.Exists(decoy));
                Assert.False(Directory.Exists(Path.Combine(profile.ProfileDir, @"AppData\Roaming\Exodus")));
                Assert.Empty(fake.Frozen);
                Assert.Empty(engine.DecoyPaths);
                Assert.Empty(engine.CurrentState.Inventory);
                Assert.Contains(fake.Alerts, a => a.Reason == "apareció la aplicación real de cartera Exodus: cebo retirado");
            }
            finally { p.Kill(); }
        }

        [Fact] // Review Focus 1
        public void Real_app_opening_its_decoy_is_not_frozen_and_the_decoy_is_retired()
        {
            var profile = TestDecoys.Profile("ana");
            var spec = TestDecoys.Exodus;
            spec.Owners.Add(new OwnerSpec { Signer = "Exodus Movement, Inc.", ExeName = "Exodus.exe" });
            var (engine, fake) = NewEngine(config: TestDecoys.Config(spec), profile: profile);
            engine.PrepareDecoys();
            var decoy = Path.Combine(profile.ProfileDir, @"AppData\Roaming\Exodus\exodus.wallet\seed.seco");
            using var p = TestHelper.Start("wait");
            try
            {
                engine.Handle(new DecoyOpened(p.Id, DateTime.UtcNow, decoy, "cartera Exodus"), SignedLive(p, @"C:\Users\ana\AppData\Local\exodus\Exodus.exe", "Exodus Movement, Inc."));
                Assert.Empty(fake.Frozen);
                Assert.False(File.Exists(decoy));
                Assert.Empty(engine.CurrentState.Inventory);
                Assert.Empty(engine.DecoyPaths);
            }
            finally { p.Kill(); }
        }

        [Fact] // review M1: seen without an identity (as the watcher reports it), the real app is held only while it is identified
        public void Real_app_opening_its_decoy_unidentified_is_let_go_once_identified()
        {
            var profile = TestDecoys.Profile("ana");
            var spec = TestDecoys.Exodus;
            spec.Owners.Add(new OwnerSpec { Signer = "Microsoft Windows", ExeName = "cmd.exe" });   // a real signed program plays the app
            var (engine, fake) = NewEngine(config: TestDecoys.Config(spec), profile: profile);
            engine.PrepareDecoys();
            var decoy = Path.Combine(profile.ProfileDir, @"AppData\Roaming\Exodus\exodus.wallet\seed.seco");
            // Waits for input on a console of its own that nobody sees; it runs nothing.
            using var app = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /k") { UseShellExecute = false, CreateNoWindow = true })!;
            try
            {
                Thread.Sleep(300);
                engine.Handle(new DecoyOpened(app.Id, DateTime.UtcNow, decoy, "cartera Exodus"), who: null);
                Assert.Equal(new[] { "freeze " + app.Id, "resume " + app.Id }, fake.Calls);
                Assert.Contains(fake.Alerts, a => a.Verdict == Verdict.LogOnly && a.Who?.Pid == app.Id);
                Assert.False(File.Exists(decoy));
                Assert.Empty(engine.CurrentState.Inventory);
                Assert.Empty(engine.CurrentState.Pending);
            }
            finally { app.Kill(); }
        }

        [Fact] // review I5: a real app with no known signer (portable Electrum) that already made its folder its own
        public void Opening_a_decoy_in_a_folder_the_real_app_took_over_retires_it_instead_of_freezing()
        {
            var profile = TestDecoys.Profile("ana");
            var (engine, fake) = NewEngine(config: TestDecoys.Config(TestDecoys.Exodus), profile: profile);
            engine.PrepareDecoys();
            var root = Path.Combine(profile.ProfileDir, @"AppData\Roaming\Exodus");
            var decoy = Path.Combine(root, @"exodus.wallet\seed.seco");
            File.WriteAllText(Path.Combine(root, "config"), "{}");   // the real app wrote its own file first
            using var p = TestHelper.Start("wait");
            try
            {
                engine.Handle(new DecoyOpened(p.Id, DateTime.UtcNow, decoy, "cartera Exodus"), UnsignedLive(p, @"C:\Users\ana\Downloads\electrum-4.5.8.exe"));
                Assert.Empty(fake.Frozen);
                Assert.False(File.Exists(decoy));
                Assert.True(File.Exists(Path.Combine(root, "config")));
                Assert.Empty(engine.DecoyPaths);
                Assert.Contains(fake.Alerts, a => a.Reason == "apareció la aplicación real de cartera Exodus: cebo retirado");
            }
            finally { p.Kill(); }
        }

        [Fact] // a stealer that only shares the real app's file name is still frozen
        public void Unsigned_program_named_like_the_owner_opening_a_decoy_is_frozen()
        {
            var profile = TestDecoys.Profile("ana");
            var spec = TestDecoys.Exodus;
            spec.Owners.Add(new OwnerSpec { Signer = "Exodus Movement, Inc.", ExeName = "Exodus.exe" });
            var (engine, fake) = NewEngine(config: TestDecoys.Config(spec), profile: profile);
            engine.PrepareDecoys();
            var decoy = Path.Combine(profile.ProfileDir, @"AppData\Roaming\Exodus\exodus.wallet\seed.seco");
            using var p = TestHelper.Start("wait");
            try
            {
                engine.Handle(new DecoyOpened(p.Id, DateTime.UtcNow, decoy, "cartera Exodus"), UnsignedLive(p, @"C:\Users\ana\Downloads\Exodus.exe"));
                Assert.Single(fake.Frozen);
                Assert.True(File.Exists(decoy));
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void Self_check_plants_a_deleted_decoy_again()
        {
            var profile = TestDecoys.Profile("ana");
            var (engine, fake) = NewEngine(config: TestDecoys.Config(TestDecoys.Exodus), profile: profile);
            engine.PrepareDecoys();
            var decoy = Path.Combine(profile.ProfileDir, @"AppData\Roaming\Exodus\exodus.wallet\seed.seco");
            File.Delete(decoy);
            engine.SelfCheck();
            Assert.True(File.Exists(decoy));
            Assert.Contains(fake.Alerts, a => a.Reason == "cebo creado: cartera Exodus");
            Assert.Equal(new[] { decoy }, engine.DecoyPaths);
        }

        [Fact] // Review Focus 1
        public void Self_check_retires_the_decoy_when_the_real_app_appears()
        {
            var profile = TestDecoys.Profile("ana");
            var (engine, fake) = NewEngine(config: TestDecoys.Config(TestDecoys.Exodus), profile: profile);
            engine.PrepareDecoys();
            Directory.CreateDirectory(Path.Combine(profile.ProfileDir, @"AppData\Local\exodus"));
            engine.SelfCheck();
            Assert.False(Directory.Exists(Path.Combine(profile.ProfileDir, @"AppData\Roaming\Exodus")));
            Assert.Empty(engine.DecoyPaths);
            Assert.Empty(engine.CurrentState.Inventory);
            Assert.DoesNotContain(fake.Alerts, a => a.Reason.StartsWith("cebo creado"));   // and it is not planted again
        }

        [Fact] // the real app installed into FABX's own folder: its files are never touched
        public void Self_check_leaves_the_real_app_files_in_a_fabx_folder()
        {
            var profile = TestDecoys.Profile("ana");
            var (engine, _) = NewEngine(config: TestDecoys.Config(TestDecoys.Exodus), profile: profile);
            engine.PrepareDecoys();
            var real = Path.Combine(profile.ProfileDir, @"AppData\Roaming\Exodus\exodus.conf.json");
            File.WriteAllText(real, "{}");
            engine.SelfCheck();
            Assert.True(File.Exists(real));
            Assert.False(File.Exists(Path.Combine(profile.ProfileDir, @"AppData\Roaming\Exodus\exodus.wallet\seed.seco")));
            Assert.Empty(engine.CurrentState.Inventory);
        }

        [Fact]
        public void Odd_browser_launch_freezes_the_browser_and_its_parent()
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
                Assert.Contains(fake.Frozen, f => f.Contains(browser.Id));
                Assert.Contains(fake.Frozen, f => f.Contains(parent.Id));
                Assert.Contains(engine.CurrentState.Pending, x => x.Pid == parent.Id);
            }
            finally { parent.Kill(); browser.Kill(); }
        }

        [Fact]
        public void Normal_browser_start_freezes_nothing()
        {
            var (engine, fake) = NewEngine();
            using var browser = TestHelper.Start("wait", "https://example.com");
            try
            {
                var who = StandardUser(browser.Id)! with
                {
                    ImagePath = @"C:\Program Files\Google\Chrome\Application\chrome.exe",
                    Signature = new SignatureInfo(SignatureState.Valid, "Google LLC"),
                    IsElevated = false,
                };
                engine.Handle(new ProcessStarted(browser.Id, DateTime.UtcNow, who.ParentPid), who);
                Assert.Empty(fake.Frozen);
            }
            finally { browser.Kill(); }
        }

        // A test's FABX watches the whole machine: with a scope it acts only on the programs the test starts.
        // Without one, a hung test's console FABX froze the user's own program and took its internet for a night.
        [Fact]
        public void With_a_scope_a_program_started_by_the_root_is_acted_on()
        {
            var (engine, fake) = NewEngine(onlyDescendantsOf: Process.GetCurrentProcess().Id);
            using var mine = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(100);
                engine.Handle(new DecoyOpened(mine.Id, DateTime.UtcNow, @"C:\cebo", "cebo"), who: null);
                Assert.Contains(fake.Frozen, pids => pids.Contains(mine.Id));
            }
            finally { mine.Kill(); }
        }

        [Fact]
        public void With_a_scope_grandchildren_of_the_root_count_too()
        {
            var testHost = StandardUser(Process.GetCurrentProcess().Id)!;
            var (engine, fake) = NewEngine(onlyDescendantsOf: testHost.ParentPid);   // the test runner that started this test host
            using var grandchild = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(100);
                engine.Handle(new DecoyOpened(grandchild.Id, DateTime.UtcNow, @"C:\cebo", "cebo"), who: null);
                Assert.Contains(fake.Frozen, pids => pids.Contains(grandchild.Id));
            }
            finally { grandchild.Kill(); }
        }

        [Fact]
        public void With_a_scope_other_programs_and_the_root_itself_are_left_alone()
        {
            using var root = TestHelper.Start("wait");
            using var other = TestHelper.Start("wait");   // not started by the root
            var (engine, fake) = NewEngine(onlyDescendantsOf: root.Id);
            try
            {
                Thread.Sleep(100);
                engine.Handle(new DecoyOpened(other.Id, DateTime.UtcNow, @"C:\cebo", "cebo"), who: null);
                engine.Handle(new DecoyOpened(root.Id, DateTime.UtcNow, @"C:\cebo", "cebo"), who: null);
                var unsignedAdmin = StandardUser(other.Id)! with { Signature = SignatureInfo.Unsigned, IsElevated = true };
                engine.Handle(new ProcessStarted(other.Id, DateTime.UtcNow, unsignedAdmin.ParentPid), unsignedAdmin);
                Assert.Empty(fake.Frozen);
                Assert.Empty(fake.Quarantined);
                Assert.Empty(fake.Alerts);
            }
            finally { root.Kill(); other.Kill(); }
        }

        [Fact]
        public void With_a_scope_the_root_is_never_frozen_as_the_parent_of_a_culprit()
        {
            using var root = TestHelper.Start("wait");
            Thread.Sleep(50);
            using var browser = TestHelper.Start("wait", "--remote-debugging-port=9222");
            var (engine, fake) = NewEngine(onlyDescendantsOf: root.Id);
            try
            {
                engine.Tree.Started(browser.Id, root.Id, ProcessIdentity.StartTimeOf(browser.Id)!.Value);   // as the watcher saw it start
                var who = StandardUser(browser.Id)! with
                {
                    ImagePath = @"C:\Program Files\Google\Chrome\Application\chrome.exe",
                    ParentPid = root.Id,
                    Signature = new SignatureInfo(SignatureState.Valid, "Google LLC"),
                    IsElevated = false,
                };
                engine.Handle(new ProcessStarted(browser.Id, DateTime.UtcNow, root.Id), who);
                Assert.Contains(fake.Frozen, f => f.Contains(browser.Id));
                Assert.DoesNotContain(fake.Frozen, f => f.Contains(root.Id));
            }
            finally { root.Kill(); browser.Kill(); }
        }

        [Fact] // review I1: a decoy left only because it was in use, in a folder the real app took over
        public void A_decoy_in_use_in_the_real_app_folder_is_not_watched_again_and_goes_later()
        {
            var profile = TestDecoys.Profile("ana");
            var (engine, _) = NewEngine(config: TestDecoys.Config(TestDecoys.Exodus), profile: profile);
            engine.PrepareDecoys();
            var root = Path.Combine(profile.ProfileDir, @"AppData\Roaming\Exodus");
            var decoy = Path.Combine(root, @"exodus.wallet\seed.seco");
            var real = Path.Combine(root, "exodus.conf.json");
            File.WriteAllText(real, "{}");
            using (new FileStream(decoy, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                engine.SelfCheck();
                Assert.True(File.Exists(decoy));
                Assert.Empty(engine.DecoyPaths);   // the real app's folder: never a decoy again
            }
            engine.SelfCheck();
            Assert.False(File.Exists(decoy));
            Assert.True(File.Exists(real));
            Assert.Empty(engine.DecoyPaths);
            Assert.Empty(engine.CurrentState.Inventory);
        }

        [Fact]
        public void Self_check_lets_the_actions_clean_up()
        {
            var (engine, fake) = NewEngine();
            engine.SelfCheck();
            Assert.Equal(1, fake.SelfChecks);
        }

        [Fact]
        public void A_frozen_decoy_reader_forms_a_group_with_its_details()
        {
            var (engine, fake) = NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                var who = StandardUser(p.Id)!;
                engine.Handle(new DecoyOpened(p.Id, DateTime.UtcNow, @"C:\cebo", "cartera de prueba"), who);
                var pending = Assert.Single(engine.CurrentState.Pending, x => x.Pid == p.Id);
                Assert.Equal($"{p.Id}-{who.StartTimeUtc.Ticks}", pending.Group);
                Assert.Equal(FreezeKind.Decoy, pending.Kind);
                Assert.Equal(MemberRole.Culprit, pending.Role);
                Assert.Equal(@"C:\cebo", pending.Resource);
                Assert.Equal("cartera de prueba", pending.ResourceLabel);
                Assert.Equal(who.Sha256, pending.Sha256);
                Assert.NotEmpty(pending.Sha256);
                Assert.Equal(who.Signature.State.ToString(), pending.SignatureState);
                Assert.True(pending.SessionId >= 0);
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void A_browser_debug_freeze_puts_the_launcher_in_the_browser_group()
        {
            var (engine, _) = NewEngine();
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
                var culprit = Assert.Single(engine.CurrentState.Pending, x => x.Pid == browser.Id);
                var launcher = Assert.Single(engine.CurrentState.Pending, x => x.Pid == parent.Id);
                Assert.Equal(MemberRole.Culprit, culprit.Role);
                Assert.Equal(MemberRole.Launcher, launcher.Role);
                Assert.Equal(culprit.Group, launcher.Group);
                Assert.Equal(FreezeKind.BrowserDebug, culprit.Kind);
                Assert.Equal(FreezeKind.BrowserDebug, launcher.Kind);
            }
            finally { parent.Kill(); browser.Kill(); }
        }

        [Fact]
        public void A_child_of_a_frozen_process_joins_its_group()
        {
            var (engine, _) = NewEngine();
            using var parent = TestHelper.Start("wait");
            try
            {
                engine.Handle(new DecoyOpened(parent.Id, DateTime.UtcNow, @"C:\cebo", "cebo"), StandardUser(parent.Id));
                var child = new ProcessIdentity(parent.Id + 100_000, parent.Id, @"C:\Program Files\App\helper.exe", "EE",
                    new SignatureInfo(SignatureState.Valid, "Some Vendor"), DateTime.UtcNow);
                engine.Handle(new ProcessStarted(child.Pid, DateTime.UtcNow, parent.Id), child);
                var culprit = Assert.Single(engine.CurrentState.Pending, x => x.Pid == parent.Id);
                var member = Assert.Single(engine.CurrentState.Pending, x => x.Pid == child.Pid);
                Assert.Equal(culprit.Group, member.Group);
                Assert.Equal(MemberRole.Child, member.Role);
                Assert.Equal(FreezeKind.Decoy, member.Kind);
                Assert.Equal("EE", member.Sha256);
                Assert.Equal("Some Vendor", member.Signer);
            }
            finally { parent.Kill(); }
        }

        [Fact]
        public void Pending_that_is_no_longer_the_same_process_is_dropped_at_start()
        {
            var (engine, fake) = NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                var start = ProcessIdentity.StartTimeOf(p.Id)!.Value;
                engine.CurrentState.Pending.Add(new PendingFreeze { Pid = p.Id, StartTimeUtc = start.AddMinutes(-5), ImagePath = "x.exe", Reason = "antiguo" });
                engine.RecoverPending();
                Assert.Empty(engine.CurrentState.Pending);
                Assert.Empty(fake.Calls);
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void Pending_still_frozen_is_kept_at_start_and_not_frozen_again()
        {
            var (engine, fake) = NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(100);
                Assert.True(ProcessFreezer.Suspend(p.Id));
                var who = StandardUser(p.Id)!;
                engine.CurrentState.Pending.Add(new PendingFreeze { Pid = p.Id, StartTimeUtc = who.StartTimeUtc, ImagePath = who.ImagePath, Reason = "antes" });
                engine.RecoverPending();
                Assert.Single(engine.CurrentState.Pending, x => x.Pid == p.Id);
                engine.Handle(new DecoyOpened(p.Id, DateTime.UtcNow, @"C:\cebo", "cebo"), who);
                Assert.DoesNotContain(fake.Calls, c => c.StartsWith("freeze"));
                Assert.Single(engine.CurrentState.Pending, x => x.Pid == p.Id);
            }
            finally { ProcessFreezer.ResumeFully(p.Id, ProcessIdentity.StartTimeOf(p.Id) ?? DateTime.UtcNow); p.Kill(); }
        }

        // ---- deciding on a group (Release = "Es mío", Close = "Cerrar y poner en cuarentena") ------------

        /// <summary>A short test hash padded to the 64 hex characters of a real SHA-256 (empty stays empty).</summary>
        private static string H(string sha) => sha.Length == 0 ? sha : sha.PadRight(64, '0');

        private static PendingFreeze Member(Process p, FreezeKind kind, MemberRole role, string group, string imagePath,
            string sha = "AABB", string? resource = null, string signer = "", DateTime? start = null) =>
            new()
            {
                Pid = p.Id, StartTimeUtc = start ?? ProcessIdentity.StartTimeOf(p.Id)!.Value, ImagePath = imagePath, Reason = "prueba", FrozenUtc = DateTime.UtcNow,
                Group = group, Kind = kind, Role = role, Resource = resource, Sha256 = H(sha),
                Signer = signer.Length > 0 ? signer : null, SignatureState = signer.Length > 0 ? "Valid" : "Unsigned",
            };

        [Fact]
        public void Release_of_a_decoy_group_retires_the_decoy_and_thaws_every_member()
        {
            var profile = TestDecoys.Profile("ana");
            var (engine, fake) = NewEngine(config: TestDecoys.Config(TestDecoys.Exodus), profile: profile);
            engine.PrepareDecoys();
            var decoy = Assert.Single(engine.DecoyPaths);
            using var culprit = TestHelper.Start("wait");
            using var child = TestHelper.Start("wait");
            try
            {
                engine.CurrentState.Pending.Add(Member(culprit, FreezeKind.Decoy, MemberRole.Culprit, "g1", @"C:\Users\ana\Downloads\x.exe", resource: decoy));
                engine.CurrentState.Pending.Add(Member(child, FreezeKind.Decoy, MemberRole.Child, "g1", @"C:\Users\ana\Downloads\y.exe"));
                Assert.Equal(GroupOutcome.Done, engine.Release("g1"));
                Assert.Equal(new[] { $"resumefully {culprit.Id}", $"resumefully {child.Id}" }, fake.Calls.Where(c => c.StartsWith("resumefully")));
                Assert.Empty(engine.CurrentState.Pending);
                Assert.Empty(engine.DecoyPaths);
                Assert.False(File.Exists(decoy));
                Assert.Contains(fake.Alerts, a => a.Verdict == Verdict.LogOnly && a.Reason.Contains("es suyo") && a.Reason.Contains("x.exe"));
                Assert.Equal(GroupOutcome.NotFound, engine.Release("g1"));   // already decided
            }
            finally { culprit.Kill(); child.Kill(); }
        }

        [Fact]
        public void Release_refuses_when_the_subject_is_not_the_path_the_user_saw()
        {
            var (engine, fake) = NewEngine();
            using var culprit = TestHelper.Start("wait");
            using var browser = TestHelper.Start("wait");
            using var launcher = TestHelper.Start("wait");
            try
            {
                engine.CurrentState.Pending.Add(Member(culprit, FreezeKind.Other, MemberRole.Culprit, "r1", @"C:\Users\ana\Downloads\x.exe"));
                Assert.Equal(GroupOutcome.Changed, engine.Release("r1", @"C:\Users\ana\Downloads\other.exe"));
                Assert.Equal(GroupOutcome.Changed, engine.Release("r1", ""));
                Assert.Single(engine.CurrentState.Pending);
                Assert.DoesNotContain(fake.Calls, c => c.StartsWith("resumefully"));

                // A browser driven through debugging: the subject is the launcher, exactly what the confirmation shows.
                engine.CurrentState.Pending.Add(Member(browser, FreezeKind.BrowserDebug, MemberRole.Culprit, "r2", @"C:\Program Files\Google\Chrome\Application\chrome.exe", signer: "Google LLC"));
                engine.CurrentState.Pending.Add(Member(launcher, FreezeKind.BrowserDebug, MemberRole.Launcher, "r2", @"C:\Users\ana\Downloads\Launcher.exe"));
                Assert.Equal(GroupOutcome.Changed, engine.Release("r2", @"C:\Program Files\Google\Chrome\Application\chrome.exe"));
                Assert.Empty(engine.CurrentState.Approvals);
                Assert.Equal(GroupOutcome.Done, engine.Release("r2", @"c:\users\ana\downloads\LAUNCHER.EXE"));   // case-insensitive

                // The refused group can still be decided (the claim was given back).
                Assert.Equal(GroupOutcome.Done, engine.Release("r1", @"C:\Users\ana\Downloads\x.exe"));
            }
            finally { culprit.Kill(); browser.Kill(); launcher.Kill(); }
        }

        [Fact]
        public void Release_refuses_a_group_whose_culprit_row_is_gone_and_Status_flags_it()
        {
            var (engine, fake) = NewEngine();
            using var child = TestHelper.Start("wait");
            using var culprit = TestHelper.Start("wait");
            try
            {
                engine.CurrentState.Pending.Add(Member(child, FreezeKind.Decoy, MemberRole.Child, "r3", @"C:\Users\ana\Downloads\child.exe"));
                var view = Assert.Single(engine.Status(null).Frozen);
                Assert.True(view.SubjectMissing);
                // Whatever path is claimed, an arbitrary member is never taken as the subject.
                Assert.Equal(GroupOutcome.Changed, engine.Release("r3", @"C:\Users\ana\Downloads\child.exe"));
                Assert.DoesNotContain(fake.Calls, c => c.StartsWith("resumefully"));

                engine.CurrentState.Pending.Add(Member(culprit, FreezeKind.Decoy, MemberRole.Culprit, "r4", @"C:\Users\ana\Downloads\x.exe"));
                Assert.False(engine.Status(null).Frozen.Single(g => g.Group == "r4").SubjectMissing);
            }
            finally { child.Kill(); culprit.Kill(); }
        }

        [Fact]
        public void Release_of_a_browser_debug_group_approves_the_launcher()
        {
            var (engine, fake) = NewEngine();
            using var browser = TestHelper.Start("wait");
            using var launcher = TestHelper.Start("wait");
            try
            {
                engine.CurrentState.Pending.Add(Member(browser, FreezeKind.BrowserDebug, MemberRole.Culprit, "g2", @"C:\Program Files\Google\Chrome\Application\chrome.exe", signer: "Google LLC"));
                engine.CurrentState.Pending.Add(Member(launcher, FreezeKind.BrowserDebug, MemberRole.Launcher, "g2", @"C:\Users\ana\Downloads\Launcher.exe", sha: "CCDD"));
                Assert.Equal(GroupOutcome.Done, engine.Release("g2"));
                var approval = Assert.Single(engine.CurrentState.Approvals);
                Assert.Equal(ApprovalKind.Resource, approval.Kind);
                Assert.Equal(DecisionEngine.BrowserDebuggingResource, approval.Resource);
                Assert.Equal(H("CCDD"), approval.Sha256);   // the launcher (unsigned: by hash), not the browser
                Assert.Equal(2, fake.Calls.Count(c => c.StartsWith("resumefully")));
            }
            finally { browser.Kill(); launcher.Kill(); }
        }

        [Fact]
        public void Release_of_a_guarded_file_group_approves_that_file_for_the_culprit()
        {
            var (engine, _) = NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                engine.CurrentState.Pending.Add(Member(p, FreezeKind.GuardedFile, MemberRole.Culprit, "g3", @"C:\Users\ana\Downloads\x.exe", sha: "EEFF", resource: @"C:\Users\ana\Login Data"));
                Assert.Equal(GroupOutcome.Done, engine.Release("g3"));
                var approval = Assert.Single(engine.CurrentState.Approvals);
                Assert.Equal(ApprovalKind.Resource, approval.Kind);
                Assert.Equal(@"C:\Users\ana\Login Data", approval.Resource);
                Assert.Equal(H("EEFF"), approval.Sha256);
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void Release_of_an_old_admin_group_approves_AdminRun()
        {
            var (engine, fake) = NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                var who = UnsignedLive(p, @"C:\Users\ana\Downloads\x.exe") with { IsElevated = true };
                // A group an older FABX froze (nothing freezes an elevated unsigned program any more) that the migration could not resume.
                engine.CurrentState.Pending.Add(new PendingFreeze { Pid = p.Id, StartTimeUtc = who.StartTimeUtc, ImagePath = who.ImagePath, Group = "old-admin", Kind = FreezeKind.AdminRun, Role = MemberRole.Culprit, Sha256 = who.Sha256, SignatureState = "Unsigned" });
                Assert.Equal(GroupOutcome.Done, engine.Release("old-admin"));
                var approval = Assert.Single(engine.CurrentState.Approvals);
                Assert.Equal(ApprovalKind.AdminRun, approval.Kind);
                Assert.Equal(who.Sha256, approval.Sha256);
                Assert.DoesNotContain(engine.CurrentState.Approvals, a => a.Kind == ApprovalKind.Network);
                Assert.Contains($"resumefully {p.Id}", fake.Calls);
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void Close_kills_every_member_and_quarantines_only_the_culprit_file()
        {
            var (engine, fake) = NewEngine();
            var file = TempFiles.NewFile("virus.exe");
            using var culprit = TestHelper.Start("wait");
            using var child = TestHelper.Start("wait");
            try
            {
                engine.CurrentState.Pending.Add(Member(child, FreezeKind.Decoy, MemberRole.Child, "g4", @"C:\Users\ana\Downloads\hijo.exe", sha: "1111"));
                engine.CurrentState.Pending.Add(Member(culprit, FreezeKind.Decoy, MemberRole.Culprit, "g4", file, sha: "ABCD"));
                Assert.Equal(GroupOutcome.Done, engine.Close("g4"));
                Assert.Equal(new[] { $"kill {culprit.Id}", $"kill {child.Id}", $"quarantinefile {file} {H("ABCD")}" }, fake.Calls);   // the culprit first
                Assert.Empty(engine.CurrentState.Pending);
                var stored = Assert.Single(engine.CurrentState.QuarantinedFiles);
                Assert.Equal(file, stored.OriginalPath);
                Assert.Equal(H("ABCD") + ".bin", stored.StoredAs);
                Assert.Contains(fake.Alerts, a => a.Verdict == Verdict.LogOnly && a.Reason.Contains("movido a la cuarentena"));
                Assert.Equal(GroupOutcome.NotFound, engine.Close("g4"));
            }
            finally { culprit.Kill(); child.Kill(); }
        }

        [Fact]
        public void Close_of_a_browser_debug_group_quarantines_the_launcher_not_the_browser()
        {
            var (engine, fake) = NewEngine();
            var launcherFile = TempFiles.NewFile("Launcher.exe");
            using var browser = TestHelper.Start("wait");
            using var launcher = TestHelper.Start("wait");
            try
            {
                engine.CurrentState.Pending.Add(Member(browser, FreezeKind.BrowserDebug, MemberRole.Culprit, "g5", @"C:\Users\ana\AppData\Local\Chrome\chrome.exe", sha: "BBBB", signer: "Google LLC"));
                engine.CurrentState.Pending.Add(Member(launcher, FreezeKind.BrowserDebug, MemberRole.Launcher, "g5", launcherFile, sha: "CCCC"));
                Assert.Equal(GroupOutcome.Done, engine.Close("g5"));
                Assert.Equal(new[] { $"kill {browser.Id}", $"kill {launcher.Id}", $"quarantinefile {launcherFile} {H("CCCC")}" }, fake.Calls);
            }
            finally { browser.Kill(); launcher.Kill(); }
        }

        [Fact]
        public void Close_never_quarantines_a_windows_program()
        {
            var (engine, fake) = NewEngine();
            var powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\WindowsPowerShell\v1.0\powershell.exe");
            using var p = TestHelper.Start("wait");
            try
            {
                engine.CurrentState.Pending.Add(Member(p, FreezeKind.QuarantinedChild, MemberRole.Culprit, "g6", powershell, sha: "AAAA", signer: "Microsoft Windows"));
                Assert.Equal(GroupOutcome.Done, engine.Close("g6"));
                Assert.Equal(new[] { $"kill {p.Id}" }, fake.Calls);
                Assert.Empty(engine.CurrentState.QuarantinedFiles);
                Assert.Contains(fake.Alerts, a => a.Reason.Contains("no mueve archivos"));
            }
            finally { p.Kill(); }
        }

        [Theory]
        [InlineData(FreezeKind.AdminRun)]
        [InlineData(FreezeKind.Other)]
        public void Close_does_not_move_the_file_of_an_admin_run_or_an_unknown_group(FreezeKind kind)
        {
            var (engine, fake) = NewEngine();
            var file = TempFiles.NewFile("instalador.exe");
            using var p = TestHelper.Start("wait");
            try
            {
                engine.CurrentState.Pending.Add(Member(p, kind, MemberRole.Culprit, "g7", file, sha: "AAAA"));
                Assert.Equal(GroupOutcome.Done, engine.Close("g7"));
                Assert.DoesNotContain(fake.Calls, c => c.StartsWith("quarantinefile"));
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void A_file_the_quarantine_refuses_is_said_in_the_history()
        {
            var (engine, fake) = NewEngine();
            fake.FileResult = QuarantineFileResult.Changed;
            var file = TempFiles.NewFile("virus.exe");
            using var p = TestHelper.Start("wait");
            try
            {
                engine.CurrentState.Pending.Add(Member(p, FreezeKind.Decoy, MemberRole.Culprit, "g8", file, sha: "ABCD"));
                Assert.Equal(GroupOutcome.Done, engine.Close("g8"));
                Assert.Empty(engine.CurrentState.QuarantinedFiles);
                Assert.Contains(fake.Alerts, a => a.Reason.Contains("ya no es el que se vio (cambió)"));
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void A_member_whose_pid_was_reused_is_neither_thawed_nor_killed()
        {
            var (engine, fake) = NewEngine();
            using var own = TestHelper.Start("wait");
            using var reused = TestHelper.Start("wait");
            try
            {
                var old = ProcessIdentity.StartTimeOf(reused.Id)!.Value.AddMinutes(-5);   // the frozen process was another one
                engine.CurrentState.Pending.Add(Member(own, FreezeKind.AdminRun, MemberRole.Culprit, "g9", @"C:\Users\ana\Downloads\x.exe"));
                engine.CurrentState.Pending.Add(Member(reused, FreezeKind.AdminRun, MemberRole.Child, "g9", @"C:\Users\ana\Downloads\y.exe", start: old));
                Assert.Equal(GroupOutcome.Done, engine.Release("g9"));
                Assert.Equal(new[] { $"resumefully {own.Id}" }, fake.Calls);
                Assert.Empty(engine.CurrentState.Pending);   // the reused one is dropped, not acted on

                engine.CurrentState.Pending.Add(Member(own, FreezeKind.AdminRun, MemberRole.Culprit, "g10", @"C:\Users\ana\Downloads\x.exe"));
                engine.CurrentState.Pending.Add(Member(reused, FreezeKind.AdminRun, MemberRole.Child, "g10", @"C:\Users\ana\Downloads\y.exe", start: old));
                fake.Calls.Clear();
                Assert.Equal(GroupOutcome.Done, engine.Close("g10"));
                Assert.Equal(new[] { $"kill {own.Id}" }, fake.Calls);
                Assert.Empty(engine.CurrentState.Pending);
            }
            finally { own.Kill(); reused.Kill(); }
        }

        [Fact]
        public void Unknown_group_is_NotFound()
        {
            var (engine, fake) = NewEngine();
            Assert.Equal(GroupOutcome.NotFound, engine.Release("no-existe"));
            Assert.Equal(GroupOutcome.NotFound, engine.Close("no-existe"));
            Assert.Empty(fake.Calls);
        }

        [Fact]
        public void ChooseFile_chooses_what_Close_moves_and_says_why_not()
        {
            var config = FabxConfig.SafeDefault();
            config.ScriptHosts.AddRange(FabxConfig.DefaultScriptHosts());
            config.ScriptHosts.AddRange(new[] { "python.exe", "node.exe" });   // not in the defaults: a user configures them
            var sha = new string('A', 64);
            PendingFreeze M(FreezeKind kind, MemberRole role, string image = @"C:\Users\ana\Downloads\x.exe", string? hash = null) =>
                new() { Kind = kind, Role = role, ImagePath = image, Sha256 = hash ?? sha };
            PendingFreeze Signed(PendingFreeze p) { p.SignatureState = "Valid"; p.Signer = "Python Software Foundation"; return p; }
            string Why(params PendingFreeze[] group) { var c = FabxEngine.ChooseFile(config, group); Assert.Null(c.File); return c.WhyNot; }

            Assert.Equal(MemberRole.Culprit, FabxEngine.FileToQuarantine(config, new[] { M(FreezeKind.Decoy, MemberRole.Culprit), M(FreezeKind.Decoy, MemberRole.Child) })!.Role);
            Assert.Equal(MemberRole.Launcher, FabxEngine.FileToQuarantine(config, new[] { M(FreezeKind.BrowserDebug, MemberRole.Culprit), M(FreezeKind.BrowserDebug, MemberRole.Launcher) })!.Role);
            Assert.Contains("no mueve archivos", Why(M(FreezeKind.AdminRun, MemberRole.Culprit)));
            Assert.Contains("no mueve archivos", Why(M(FreezeKind.QuarantinedChild, MemberRole.Culprit)));
            Assert.Contains("no mueve archivos", Why(M(FreezeKind.Other, MemberRole.Culprit)));
            Assert.Contains("no está en una carpeta del usuario", Why(M(FreezeKind.Decoy, MemberRole.Culprit, image: @"C:\Windows\System32\notepad.exe")));
            // I3: "Cerrar y poner en cuarentena" never promises a move that FileQuarantine refuses as protected
            var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            Assert.Contains("protegido por los administradores", Why(M(FreezeKind.Decoy, MemberRole.Culprit, image: Path.Combine(programData, @"Microsoft\Windows Defender\x.exe"))));
            Assert.Contains("huella", Why(M(FreezeKind.Decoy, MemberRole.Culprit, hash: "")));
            Assert.Contains("huella", Why(M(FreezeKind.Decoy, MemberRole.Culprit, hash: "../x")));
            Assert.Contains("ruta", Why(M(FreezeKind.Decoy, MemberRole.Culprit, image: "")));
            Assert.Contains("lanzó", Why(M(FreezeKind.BrowserDebug, MemberRole.Culprit)));   // no launcher
            // A validly signed interpreter is not moved (the threat is its script); an unsigned file with the same name is.
            Assert.Contains("intérprete", Why(Signed(M(FreezeKind.Decoy, MemberRole.Culprit, image: @"C:\Users\ana\AppData\Local\Programs\Python\python.exe"))));
            Assert.Contains("intérprete", Why(Signed(M(FreezeKind.BrowserDebug, MemberRole.Launcher, image: @"C:\Users\ana\node.exe"))));
            Assert.NotNull(FabxEngine.FileToQuarantine(config, new[] { M(FreezeKind.Decoy, MemberRole.Culprit, image: @"C:\Users\ana\Downloads\cmd.exe") }));
            Assert.NotNull(FabxEngine.FileToQuarantine(config, new[] { M(FreezeKind.Decoy, MemberRole.Culprit, image: @"C:\Users\ana\Downloads\powershell.exe") }));
            var invalid = M(FreezeKind.Decoy, MemberRole.Culprit, image: @"C:\Users\ana\Downloads\rundll32.exe"); invalid.SignatureState = "Invalid"; invalid.Signer = "X";
            Assert.NotNull(FabxEngine.FileToQuarantine(config, new[] { invalid }));
            Assert.Null(FabxEngine.FileToQuarantine(config, Array.Empty<PendingFreeze>()));
        }

        [Fact] // a stealer named like a script host, unsigned, in a user folder: moved like any culprit
        public void Close_moves_an_unsigned_file_named_like_a_script_host()
        {
            var config = FabxConfig.SafeDefault();
            config.ScriptHosts.AddRange(FabxConfig.DefaultScriptHosts());
            var (engine, fake) = NewEngine(config: config);
            var folder = TempFiles.NewDir("Downloads");
            var file = Path.Combine(folder, "cmd.exe");
            File.WriteAllText(file, "no soy cmd");
            Owners.GiveToCurrentUser(file);   // a user's download: elevated, it would belong to Administrators, which FABX never moves
            using var p = TestHelper.Start("wait");
            try
            {
                engine.CurrentState.Pending.Add(Member(p, FreezeKind.Decoy, MemberRole.Culprit, "g15", file, sha: "ABCD"));
                Assert.Equal(GroupOutcome.Done, engine.Close("g15"));
                Assert.Contains($"quarantinefile {file} {H("ABCD")}", fake.Calls);
                Assert.DoesNotContain(fake.Alerts, a => a.Reason.Contains("intérprete"));
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void A_member_that_cannot_be_thawed_stays_pending_and_frozen()
        {
            var (engine, fake) = NewEngine();
            fake.ResumeFullyResult = false;
            using var p = TestHelper.Start("wait");
            try
            {
                engine.CurrentState.Pending.Add(Member(p, FreezeKind.AdminRun, MemberRole.Culprit, "g11", @"C:\Users\ana\Downloads\x.exe"));
                Assert.Equal(GroupOutcome.Done, engine.Release("g11"));
                Assert.Single(engine.CurrentState.Pending, x => x.Pid == p.Id);
                Assert.Contains(fake.Alerts, a => a.Reason.Contains("siguen congelados"));
                fake.ResumeFullyResult = true;   // it can be tried again
                Assert.Equal(GroupOutcome.Done, engine.Release("g11"));
                Assert.Empty(engine.CurrentState.Pending);
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void A_member_that_cannot_be_killed_stays_pending_and_its_file_is_not_moved()
        {
            var (engine, fake) = NewEngine();
            fake.KillResult = false;
            var file = TempFiles.NewFile("virus.exe");
            using var p = TestHelper.Start("wait");
            try
            {
                engine.CurrentState.Pending.Add(Member(p, FreezeKind.Decoy, MemberRole.Culprit, "g12", file, sha: new string('A', 64)));
                Assert.Equal(GroupOutcome.Done, engine.Close("g12"));
                Assert.Single(engine.CurrentState.Pending, x => x.Pid == p.Id);
                Assert.DoesNotContain(fake.Calls, c => c.StartsWith("quarantinefile"));
                Assert.Contains(fake.Alerts, a => a.Reason.Contains("no se pudo cerrar el programa") && a.Reason.Contains("siguen congelados"));
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void Release_of_a_validly_signed_culprit_stores_signer_and_exe_name()
        {
            var (engine, _) = NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                engine.CurrentState.Pending.Add(Member(p, FreezeKind.GuardedFile, MemberRole.Culprit, "g13", @"C:\Program Files\Google\Chrome\Application\chrome.exe", resource: @"C:\x\Login Data", signer: "Google LLC"));
                Assert.Equal(GroupOutcome.Done, engine.Release("g13"));
                var approval = Assert.Single(engine.CurrentState.Approvals);
                Assert.Equal("Google LLC", approval.Signer);
                Assert.Equal("chrome.exe", approval.ExeName);
                Assert.Null(approval.Sha256);
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void Release_without_a_hash_or_valid_signature_stores_no_useless_approval_and_says_so()
        {
            var (engine, fake) = NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                var member = Member(p, FreezeKind.GuardedFile, MemberRole.Culprit, "g14", @"C:\Users\ana\x.exe", resource: @"C:\x\Login Data", sha: "");
                member.SignatureState = "Valid"; member.Signer = "";   // valid signature with no signer name: By hash, and there is none
                engine.CurrentState.Pending.Add(member);
                Assert.Equal(GroupOutcome.Done, engine.Release("g14"));
                Assert.Empty(engine.CurrentState.Approvals);
                Assert.Contains(fake.Alerts, a => a.Reason.Contains("no se pudo recordar la aprobación"));
            }
            finally { p.Kill(); }
        }

        // ---- network notices, learning proposal, approvals and the status snapshot -----------

        private const string ShaA = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        private const string ShaB = "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FabxEngine, FakeActions> Fakes = new();
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FabxEngine, List<(int Pid, DateTime Start, string Path)>> Simulated = new();

        /// <summary>A program an older FABX left without internet: its notice, its rule and its remembered hash (nothing creates them any more).</summary>
        private static ProcessIdentity Started(FabxEngine engine, int pid, string path, string sha, DateTime? start = null)
        {
            var who = new ProcessIdentity(pid, 1, path, sha, SignatureInfo.Unsigned, start ?? DateTime.UtcNow.AddMinutes(-1), false);
            Seed(engine, who);
            return who;
        }

        /// <summary>
        /// What the removed "new unsigned program: no internet" rule left behind, written the way it did: the notice (one per program,
        /// with every path), the hash remembered as quarantined and the firewall rule of the fake actions. The notice says whether its rule applies
        /// from <see cref="FakeActions.QuarantineResult"/>; "unavailable" means there is no firewall, so nothing at all.
        /// </summary>
        private static void Seed(FabxEngine engine, ProcessIdentity who)
        {
            var fake = Fakes.TryGetValue(engine, out var f) ? f : null;
            var result = fake?.QuarantineResult ?? NetworkQuarantineResult.Blocked;
            if (result == NetworkQuarantineResult.Unavailable) return;
            var state = engine.CurrentState;
            var id = who.Sha256.Length > 0 ? who.Sha256 : who.ImagePath.ToUpperInvariant();
            var notice = state.NetworkNotices.FirstOrDefault(n => string.Equals(n.Id, id, StringComparison.OrdinalIgnoreCase));
            if (notice is null) state.NetworkNotices.Add(notice = new NetworkNotice { Id = id });
            var paths = notice.Paths.Concat(new[] { notice.ImagePath }).Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (!paths.Contains(who.ImagePath, StringComparer.OrdinalIgnoreCase)) paths.Add(who.ImagePath);
            notice.Paths = paths;
            notice.ImagePath = who.ImagePath;
            notice.Sha256 = who.Sha256;
            notice.Signer = who.Signature.Signer;
            notice.SignatureState = who.Signature.State.ToString();
            notice.Enforced = result == NetworkQuarantineResult.Blocked;
            notice.Reason = "programa nuevo sin firma: sin internet hasta que lo apruebes";
            notice.TimeUtc = DateTime.UtcNow;
            notice.SessionId = Fabx.Core.Native.NativeMethods.ProcessIdToSessionId((uint)who.Pid, out var session) ? (int)session : -1;
            if (who.Sha256.Length > 0 && !state.QuarantinedNetwork.Contains(who.Sha256)) state.QuarantinedNetwork.Add(who.Sha256);
            Simulated.GetOrCreateValue(engine).Add((who.Pid, who.StartTimeUtc, who.ImagePath));
            if (fake is not null && result != NetworkQuarantineResult.Failed && !fake.Blocked.Contains(who.ImagePath)) fake.Blocked.Add(who.ImagePath);
        }

        [Fact]
        public void A_quarantined_program_gets_one_notice_however_often_it_starts()
        {
            var (engine, fake) = NewEngine();
            const string path = @"C:\Users\ana\Downloads\x.exe";
            for (var i = 0; i < 10; i++) Started(engine, 987_100 + i, path, ShaA);
            var notice = Assert.Single(engine.CurrentState.NetworkNotices);
            Assert.Equal(ShaA, notice.Id);
            Assert.Equal(path, notice.ImagePath);
            Assert.True(notice.Enforced);
            Assert.Equal(path, Assert.Single(engine.Status(null).WithoutInternet).ImagePath);

            // No hash: the id is the path in capitals; a rule that does not apply is shown as not enforced.
            fake.QuarantineResult = NetworkQuarantineResult.NotEnforcing;
            Started(engine, 987_200, @"C:\Users\ana\Downloads\y.exe", "");
            var other = Assert.Single(engine.CurrentState.NetworkNotices, n => n.ImagePath.EndsWith("y.exe"));
            Assert.Equal(@"C:\USERS\ANA\DOWNLOADS\Y.EXE", other.Id);
            Assert.False(other.Enforced);
        }

        [Fact]
        public void Without_a_network_quarantine_there_is_no_notice()
        {
            var (engine, fake) = NewEngine();
            fake.QuarantineResult = NetworkQuarantineResult.Unavailable;
            Started(engine, 987_300, @"C:\Users\ana\Downloads\x.exe", ShaA);
            Assert.Empty(engine.CurrentState.NetworkNotices);
        }

        [Fact]
        public void Status_carries_an_engine_id_that_is_stable_per_engine_and_new_per_instance()
        {
            var (first, _) = NewEngine();
            var (second, _) = NewEngine();
            var id = first.Status(null).EngineId;
            Assert.False(string.IsNullOrEmpty(id));
            Assert.Equal(id, first.Status(null).EngineId);
            Assert.NotEqual(id, second.Status(null).EngineId);
        }

        [Fact]
        public void AllowNetwork_approves_by_hash_unblocks_and_clears_the_notice()
        {
            var (engine, fake) = NewEngine();
            const string path = @"C:\Users\ana\Downloads\x.exe";
            Started(engine, 987_400, path, ShaA);
            Assert.Contains(ShaA, engine.CurrentState.QuarantinedNetwork);
            var before = engine.Status(null).Version;

            Assert.False(engine.AllowNetwork("no-such-notice", false));
            Assert.True(engine.AllowNetwork(ShaA, false));

            var approval = Assert.Single(engine.CurrentState.Approvals);
            Assert.Equal(ApprovalKind.Network, approval.Kind);
            Assert.Equal(ShaA, approval.Sha256);
            Assert.Null(approval.Folder);
            Assert.False(string.IsNullOrEmpty(approval.Id));
            Assert.Equal(new[] { path }, fake.Unblocked);
            Assert.Empty(fake.Blocked);
            Assert.DoesNotContain(ShaA, engine.CurrentState.QuarantinedNetwork);
            Assert.Empty(engine.CurrentState.NetworkNotices);
            Assert.True(engine.Status(null).Version > before);
            Assert.False(engine.AllowNetwork(ShaA, false));   // already decided
        }

        [Fact]
        public void AllowNetwork_refuses_when_the_notice_is_no_longer_the_path_the_user_saw()
        {
            var (engine, fake) = NewEngine();
            const string path = @"C:\Users\ana\Downloads\x.exe";
            Started(engine, 987_410, path, ShaA);

            Assert.Equal(AllowOutcome.Changed, engine.AllowNetwork(ShaA, false, @"C:\Users\ana\Downloads\other.exe"));
            Assert.Equal(AllowOutcome.Changed, engine.AllowNetwork(ShaA, true, @"C:\Users\ana\AppData\Local\Foo\x.exe"));
            Assert.Empty(engine.CurrentState.Approvals);
            Assert.Empty(fake.Unblocked);
            Assert.Single(engine.CurrentState.NetworkNotices);

            Assert.Equal(AllowOutcome.Done, engine.AllowNetwork(ShaA, false, path.ToUpperInvariant()));   // same path, other case
            Assert.Single(engine.CurrentState.Approvals);
        }

        [Fact]
        public void AllowNetwork_without_an_expected_path_and_for_a_missing_notice_keep_their_outcomes()
        {
            var (engine, _) = NewEngine();
            Started(engine, 987_411, @"C:\Users\ana\Downloads\x.exe", ShaA);
            Assert.Equal(AllowOutcome.Failed, engine.AllowNetwork("no-such-notice", false, @"C:\a.exe"));
            Assert.Equal(AllowOutcome.Done, engine.AllowNetwork(ShaA, false, null));
        }

        [Fact]
        public void Status_notices_carry_the_hash_and_the_signature_state()
        {
            var (engine, _) = NewEngine();
            Started(engine, 987_412, @"C:\Users\ana\Downloads\x.exe", ShaA);
            var notice = Assert.Single(engine.Status(null).WithoutInternet);
            Assert.Equal(ShaA, notice.Sha256);
            Assert.False(string.IsNullOrEmpty(notice.SignatureState));
        }

        [Fact]
        public void AllowNetwork_keeps_the_notice_when_the_rule_cannot_be_removed()
        {
            var (engine, fake) = NewEngine();
            Started(engine, 987_450, @"C:\Users\ana\Downloads\x.exe", ShaA);
            fake.UnblockWorks = false;
            Assert.False(engine.AllowNetwork(ShaA, false));
            Assert.Single(engine.CurrentState.NetworkNotices);
            Assert.Contains(ShaA, engine.CurrentState.QuarantinedNetwork);
        }

        [Fact] // M5: approved and saved, but the rule is still there: not the same as a refusal
        public void AllowNetwork_says_the_approval_is_saved_when_only_the_rule_could_not_be_removed()
        {
            var (engine, fake) = NewEngine();
            Started(engine, 987_451, @"C:\Users\ana\Downloads\x.exe", ShaA);
            fake.UnblockWorks = false;
            Assert.Equal(AllowOutcome.RuleLeft, engine.AllowNetwork(ShaA, false, null));
            Assert.Equal(ShaA, Assert.Single(engine.CurrentState.Approvals).Sha256);   // the approval is saved
            Assert.Single(engine.CurrentState.NetworkNotices);                         // the notice stays until the rule is gone
            Assert.Equal(AllowOutcome.Failed, engine.AllowNetwork("no-such-notice", false, null));
        }

        [Fact] // M5: the self-check takes off the rules of programs that are approved by now
        public void Self_check_removes_the_firewall_rules_of_programs_approved_meanwhile()
        {
            var (engine, fake) = NewEngine();
            const string path = @"C:\Users\ana\Downloads\x.exe";
            Started(engine, 987_452, path, ShaA);
            Started(engine, 987_453, @"C:\Users\ana\Downloads\other.exe", ShaB);
            fake.UnblockWorks = false;
            Assert.Equal(AllowOutcome.RuleLeft, engine.AllowNetwork(ShaA, false, null));
            Assert.Contains(path, fake.Blocked);

            fake.UnblockWorks = true;
            engine.SelfCheck();

            Assert.DoesNotContain(path, fake.Blocked);
            Assert.Contains(@"C:\Users\ana\Downloads\other.exe", fake.Blocked);          // not approved: its rule stays
            Assert.DoesNotContain(engine.CurrentState.NetworkNotices, n => n.Id == ShaA);
            Assert.Contains(engine.CurrentState.NetworkNotices, n => n.Id == ShaB);
            Assert.DoesNotContain(ShaA, engine.CurrentState.QuarantinedNetwork);
        }

        [Fact] // M2: a status never grows past what fits in one pipe message
        public void Status_lists_are_capped_to_the_newest_and_say_how_many_were_left_out()
        {
            var (engine, _) = NewEngine();
            var now = DateTime.UtcNow;
            for (var i = 0; i < 120; i++)
                engine.CurrentState.Pending.Add(new PendingFreeze { Pid = 5000 + i, StartTimeUtc = now.AddSeconds(i), ImagePath = $@"C:\Users\ana\Downloads\g{i}.exe", Group = "g" + i, FrozenUtc = now.AddSeconds(i), SessionId = 1 });
            for (var i = 0; i < 250; i++)
                engine.CurrentState.NetworkNotices.Add(new NetworkNotice { Id = "n" + i, ImagePath = $@"C:\Users\ana\Downloads\n{i}.exe", TimeUtc = now.AddSeconds(i), SessionId = 1 });
            for (var i = 0; i < 230; i++)
                engine.CurrentState.Approvals.Add(new Approval { Id = "a" + i, Kind = ApprovalKind.Network, Sha256 = "H" + i, CreatedUtc = now.AddSeconds(i) });

            var status = engine.Status(null);
            Assert.Equal(100, status.Frozen.Count);
            Assert.Equal(20, status.OmittedFrozen);
            Assert.Equal("g20", status.Frozen.First().Group);      // the oldest 20 are the ones left out
            Assert.Equal("g119", status.Frozen.Last().Group);
            Assert.Equal(200, status.WithoutInternet.Count);
            Assert.Equal(50, status.OmittedNotices);
            Assert.Equal("n249", status.WithoutInternet.Last().Id);
            Assert.Equal(200, status.Approvals.Count);
            Assert.Equal(30, status.OmittedApprovals);
            Assert.Equal("a229", status.Approvals.Last().Id);

            // What is under the cap is complete and says nothing.
            var small = NewEngine().Engine.Status(null);
            Assert.Equal((0, 0, 0), (small.OmittedFrozen, small.OmittedNotices, small.OmittedApprovals));
            // The service can still find a group the cap left out (to close it).
            Assert.Contains(engine.Status(null, capped: false).Frozen, g => g.Group == "g0");
        }

        [Fact] // deferred minor: a dead root is not "elsewhere"
        public void CloseProgram_counts_only_live_processes_as_in_other_sessions()
        {
            var (engine, fake) = NewEngine();
            var p = TestHelper.Start("wait");
            var who = StandardUser(p.Id)!;
            Seed(engine, who);   // an old notice
            p.Kill(); p.WaitForExit(); p.Dispose();

            Assert.True(engine.CloseProgram(who.Sha256, Process.GetCurrentProcess().SessionId));
            Assert.Empty(engine.CurrentState.NetworkNotices);   // nothing alive elsewhere: the notice goes
        }

        [Fact] // N2: a retry only touches the paths the approval was meant for
        public void A_folder_approval_whose_rules_stay_never_unblocks_a_path_outside_the_folder_later()
        {
            var profile = TestDecoys.Profile("ana");
            var (engine, fake) = NewEngine(profile: profile);
            var app = Path.Combine(profile.ProfileDir, @"AppData\Local\MyApp");
            var inside = Path.Combine(app, "a.exe");
            var outside = Path.Combine(profile.ProfileDir, "Downloads", "x.exe");
            Started(engine, 987_520, inside, ShaA);
            Started(engine, 987_521, outside, ShaB);
            fake.UnblockWorks = false;
            Assert.Equal(AllowOutcome.RuleLeft, engine.AllowNetwork(ShaA, wholeFolder: true, null));
            var pending = Assert.Single(engine.CurrentState.PendingUnblocks);   // only what was meant: the path inside the folder
            Assert.Equal(inside, pending.Path);
            Assert.Equal(Assert.Single(engine.CurrentState.Approvals).Id, pending.ApprovalId);

            fake.UnblockWorks = true;
            fake.Unblocked.Clear();
            var alertsBefore = fake.Alerts.Count;
            engine.SelfCheck();

            Assert.Equal(new[] { inside }, fake.Unblocked);
            Assert.Contains(outside, fake.Blocked);
            Assert.DoesNotContain(inside, fake.Blocked);
            Assert.Empty(engine.CurrentState.PendingUnblocks);
            Assert.Contains(fake.Alerts, a => a.Reason.Contains("autocomprobación: quitada la regla pendiente de a.exe"));
            Assert.DoesNotContain(fake.Alerts.Skip(alertsBefore), a => a.Reason.Contains("el usuario dio internet"));   // the self-check's own words only
        }

        [Fact] // N2: the path was reused by a program nobody approved
        public void A_pending_unblock_for_a_path_now_used_by_an_unapproved_program_stays_blocked_and_is_dropped()
        {
            var (engine, fake) = NewEngine();
            const string path = @"C:\Users\ana\Downloads\x.exe";
            Started(engine, 987_530, path, ShaA);
            fake.UnblockWorks = false;
            Assert.Equal(AllowOutcome.RuleLeft, engine.AllowNetwork(ShaA, false, null));
            Started(engine, 987_531, path, ShaB);   // another program, unapproved, at the same path
            Assert.Contains(engine.CurrentState.NetworkNotices, n => n.Id == ShaB);

            fake.UnblockWorks = true;
            fake.Unblocked.Clear();
            engine.SelfCheck();

            Assert.Empty(fake.Unblocked);
            Assert.Contains(path, fake.Blocked);
            Assert.Empty(engine.CurrentState.PendingUnblocks);
            Assert.Contains(engine.CurrentState.NetworkNotices, n => n.Id == ShaB);
        }

        [Fact] // N1: a shell joining a group that lost its culprit becomes the culprit
        public void A_shell_joining_a_group_without_a_culprit_becomes_its_culprit()
        {
            var (engine, _) = NewEngine();
            using var parent = TestHelper.Start("wait");
            try
            {
                var who = StandardUser(parent.Id)!;
                Seed(engine, who);
                var key = FabxEngine.QuarantinedGroupKey(who);
                engine.CurrentState.Pending.Add(new PendingFreeze { Pid = 987_540, StartTimeUtc = DateTime.UtcNow, ImagePath = @"C:\Windows\System32\cmd.exe", Group = key, Kind = FreezeKind.QuarantinedChild, Role = MemberRole.Child });
                var shell = Shell(parent, 5);
                engine.Handle(new ProcessStarted(shell.Pid, DateTime.UtcNow, parent.Id), shell);
                Assert.Equal(MemberRole.Culprit, engine.CurrentState.Pending.Single(p => p.Pid == shell.Pid).Role);
                Assert.Equal(shell.Pid, Assert.Single(engine.Status(null).Frozen).Culprit.Pid);
                Assert.False(engine.Status(null).Frozen.Single().SubjectMissing);
            }
            finally { parent.Kill(); }
        }

        [Fact] // N4
        public void A_group_view_lists_at_most_fifty_members_and_says_how_many_it_left_out()
        {
            var (engine, _) = NewEngine();
            var now = DateTime.UtcNow;
            for (var i = 0; i < 80; i++)
                engine.CurrentState.Pending.Add(new PendingFreeze { Pid = 6000 + i, StartTimeUtc = now, ImagePath = $@"C:\Users\ana\Downloads\c{i}.exe", Group = "big", Kind = FreezeKind.Decoy, Role = i == 0 ? MemberRole.Culprit : MemberRole.Child, FrozenUtc = now });
            var view = Assert.Single(engine.Status(null).Frozen);
            Assert.Equal(50, view.Members.Count);
            Assert.Equal(30, view.OmittedMembers);
            Assert.Equal(6000, view.Members[0].Pid);   // the culprit stays in
            Assert.Equal(0, NewEngineWithOneGroup().OmittedMembers);

            FrozenGroupView NewEngineWithOneGroup()
            {
                var (e, _) = NewEngine();
                e.CurrentState.Pending.Add(new PendingFreeze { Pid = 1, StartTimeUtc = now, ImagePath = @"C:\a.exe", Group = "s", FrozenUtc = now });
                return e.Status(null).Frozen.Single();
            }
        }

        [Fact] // N6: the texts say only what is true
        public void The_view_says_whether_release_can_remember_and_whether_an_admin_program_has_no_internet()
        {
            var (engine, _) = NewEngine();
            var now = DateTime.UtcNow;
            PendingFreeze M(int pid, string group, FreezeKind kind, string image, string sha = "", string signer = "") => new()
            {
                Pid = pid, StartTimeUtc = now, ImagePath = image, Group = group, Kind = kind, Role = MemberRole.Culprit, Sha256 = sha, FrozenUtc = now,
                SignatureState = signer.Length > 0 ? "Valid" : "Unsigned", Signer = signer.Length > 0 ? signer : null,
            };
            engine.CurrentState.Pending.Add(M(1, "guard-ok", FreezeKind.GuardedFile, @"C:\Users\ana\Downloads\a.exe", ShaA));
            engine.CurrentState.Pending.Add(M(2, "guard-unknown", FreezeKind.GuardedFile, @"C:\Users\ana\Downloads\b.exe"));   // no hash, no signature
            engine.CurrentState.Pending.Add(M(3, "admin-user", FreezeKind.AdminRun, @"C:\Users\ana\Downloads\c.exe", ShaB));
            engine.CurrentState.Pending.Add(M(4, "admin-trusted-folder", FreezeKind.AdminRun, @"C:\Program Files\Foo\d.exe", new string('C', 64)));
            engine.CurrentState.Pending.Add(M(5, "admin-approved", FreezeKind.AdminRun, @"C:\Users\ana\Downloads\e.exe", new string('D', 64)));
            engine.CurrentState.Approvals.Add(new Approval { Id = "n", Kind = ApprovalKind.Network, Sha256 = new string('D', 64), CreatedUtc = now });
            engine.CurrentState.NetworkNotices.Add(new NetworkNotice { Id = ShaB, ImagePath = @"C:\Users\ana\Downloads\c.exe", Sha256 = ShaB, Enforced = true });

            var groups = engine.Status(null, capped: false).Frozen.ToDictionary(g => g.Group);
            Assert.True(groups["guard-ok"].CanRemember);
            Assert.False(groups["guard-unknown"].CanRemember);
            Assert.True(groups["admin-user"].CanRemember);
            Assert.True(groups["admin-user"].StaysWithoutInternet);
            Assert.False(groups["admin-trusted-folder"].StaysWithoutInternet);   // not in a user folder: never quarantined
            Assert.False(groups["admin-approved"].StaysWithoutInternet);         // it has internet by approval
        }

        [Fact] // N3: the owner check reads the disk, so it never runs under the engine's lock
        public void The_owner_check_never_runs_under_the_engines_lock_and_only_for_the_groups_that_are_shown()
        {
            var (engine, _) = NewEngine();
            var now = DateTime.UtcNow;
            for (var i = 0; i < 120; i++)
                engine.CurrentState.Pending.Add(new PendingFreeze { Pid = 7000 + i, StartTimeUtc = now.AddSeconds(i), ImagePath = $@"C:\Users\ana\Downloads\o{i}.exe", Group = "o" + i, Kind = FreezeKind.Decoy, Sha256 = ShaA, FrozenUtc = now.AddSeconds(i) });
            var calls = 0;
            engine.OwnerCheck = _ =>
            {
                Interlocked.Increment(ref calls);
                Assert.False(Monitor.IsEntered(engine.GateForTests), "the owner is read under the engine's lock");
                return false;
            };
            var status = engine.Status(null);
            Assert.Equal(100, status.Frozen.Count);
            Assert.Equal(100, calls);   // not for the 20 groups the cap left out
            Assert.All(status.Frozen, g => Assert.True(g.QuarantinesFile));

            engine.OwnerCheck = path => { Assert.False(Monitor.IsEntered(engine.GateForTests)); return true; };
            Assert.All(engine.Status(null).Frozen, g => Assert.False(g.QuarantinesFile));   // an administrator-owned file is not promised
            Assert.Equal(GroupOutcome.Done, engine.Close("o119"));
            Assert.DoesNotContain(engine.CurrentState.QuarantinedFiles, f => f.OriginalPath.EndsWith("o119.exe"));
        }

        [Fact] // item 4: CloseProgram keeps a group whole only when its file can really move, owner included
        public void CloseProgram_keeps_a_group_for_its_file_only_when_the_owner_rule_lets_it_move()
        {
            foreach (var adminOwned in new[] { false, true })
            {
                var (engine, fake) = NewEngine();
                engine.OwnerCheck = _ => adminOwned;
                var who = Started(engine, 987_560, @"C:\Users\ana\Downloads\x.exe", ShaA);   // the quarantined program is also the frozen culprit
                engine.CurrentState.Pending.Add(new PendingFreeze { Pid = 987_560, StartTimeUtc = who.StartTimeUtc, ImagePath = @"C:\Users\ana\Downloads\x.exe", Group = "keep", Kind = FreezeKind.Decoy, Role = MemberRole.Culprit, Sha256 = ShaA, FrozenUtc = DateTime.UtcNow });
                fake.KillResult = true;
                Assert.True(engine.CloseProgram(ShaA, null));
                Assert.Contains(fake.Killed, k => k.Pid == 987_560);
                // The program was ended, but its group goes only when there is no file to move.
                Assert.Equal(!adminOwned, engine.CurrentState.Pending.Any(p => p.Group == "keep"));
            }
        }

        [Fact] // item 1: failing to ask the firewall is "unknown", never "no rules"
        public void A_failed_firewall_enumeration_is_unknown_not_empty()
        {
            var (engine, fake) = NewEngine();
            const string path = @"C:\Users\ana\Downloads\x.exe";
            Started(engine, 987_570, path, ShaA);
            fake.BlockedPathsFail = true;
            Assert.Equal(AllowOutcome.RuleLeft, engine.AllowNetwork(ShaA, false, null));   // unblocked, but nothing can confirm it
            Assert.Single(engine.CurrentState.Approvals);
            Assert.Equal(path, Assert.Single(engine.CurrentState.PendingUnblocks).Path);
            Assert.Single(engine.CurrentState.NetworkNotices);                              // not cleared on a guess

            engine.SelfCheck();   // still cannot ask: the entry and the notice stay
            Assert.Equal(path, Assert.Single(engine.CurrentState.PendingUnblocks).Path);
            Assert.Single(engine.CurrentState.NetworkNotices);

            fake.BlockedPathsFail = false;
            fake.Blocked.Clear();   // the rule is really gone
            engine.SelfCheck();
            Assert.Empty(engine.CurrentState.PendingUnblocks);
            Assert.Empty(engine.CurrentState.NetworkNotices);
        }

        [Fact] // item 7: a dropped pending unblock is said in the history
        public void A_pending_unblock_that_is_dropped_is_written_to_the_history()
        {
            var (engine, fake) = NewEngine();
            const string path = @"C:\Users\ana\Downloads\x.exe";
            Started(engine, 987_580, path, ShaA);
            fake.UnblockWorks = false;
            Assert.Equal(AllowOutcome.RuleLeft, engine.AllowNetwork(ShaA, false, null));
            Assert.True(engine.RemoveApproval(Assert.Single(engine.CurrentState.Approvals).Id!));   // the approval is gone: the rule must stay
            fake.UnblockWorks = true;
            engine.SelfCheck();
            Assert.Empty(engine.CurrentState.PendingUnblocks);
            Assert.Contains(path, fake.Blocked);
            Assert.Contains(fake.Alerts, a => a.Reason.Contains("autocomprobación") && a.Reason.Contains("x.exe") && a.Reason.Contains("se queda"));
        }

        [Fact] // item 6: a status always fits in one pipe message, whatever the state holds
        public void A_status_of_a_huge_state_serializes_well_under_one_megabyte()
        {
            var (engine, _) = NewEngine();
            var now = DateTime.UtcNow;
            var longPath = @"C:\Users\ana\Downloads\" + new string('d', 200) + ".exe";
            var longReason = new string('r', 150);
            for (var g = 0; g < 400; g++)
                for (var m = 0; m < 60; m++)
                    engine.CurrentState.Pending.Add(new PendingFreeze
                    {
                        Pid = 10_000 + g * 100 + m, StartTimeUtc = now, ImagePath = longPath, Reason = longReason, Group = "g" + g, Kind = FreezeKind.Decoy,
                        Role = m == 0 ? MemberRole.Culprit : MemberRole.Child, Sha256 = ShaA, Signer = new string('s', 60), SignatureState = "Valid", FrozenUtc = now.AddSeconds(g), SessionId = 1,
                    });
            for (var i = 0; i < 500; i++)
                engine.CurrentState.NetworkNotices.Add(new NetworkNotice { Id = "n" + i, ImagePath = longPath, Reason = longReason, Signer = new string('s', 60), TimeUtc = now.AddSeconds(i), SessionId = 1 });
            for (var i = 0; i < 500; i++)
                engine.CurrentState.Approvals.Add(new Approval { Id = "a" + i, Kind = ApprovalKind.Network, Signer = new string('s', 60), ExeName = new string('e', 100), Sha256 = ShaA, Folder = longPath, CreatedUtc = now.AddSeconds(i) });

            var status = engine.Status(null);
            var bytes = Fabx.Core.Ipc.Messages.Serialize(new Fabx.Core.Ipc.PipeResponse { Ok = true, Status = status });
            Assert.True(bytes.Length < 700_000, "status is " + bytes.Length + " bytes");
            Assert.True(status.Frozen.Sum(f => f.Members.Count) <= FabxEngine.MaxStatusTotalMembers);
            Assert.Equal(400, status.Frozen.Count + status.OmittedFrozen);
            Assert.Equal("g399", status.Frozen.Last().Group);   // the oldest groups are the ones left out
        }

        [Fact] // item 3: "stays without internet" only when the block really applies
        public void An_admin_program_is_said_to_stay_without_internet_only_when_its_rule_applies()
        {
            var (engine, _) = NewEngine();
            var now = DateTime.UtcNow;
            PendingFreeze Admin(int pid, string group, string sha) => new() { Pid = pid, StartTimeUtc = now, ImagePath = @"C:\Users\ana\Downloads\" + group + ".exe", Group = group, Kind = FreezeKind.AdminRun, Role = MemberRole.Culprit, Sha256 = sha, SignatureState = "Unsigned", FrozenUtc = now };
            engine.CurrentState.Pending.Add(Admin(1, "enforced", ShaA));
            engine.CurrentState.Pending.Add(Admin(2, "fwoff", ShaB));
            engine.CurrentState.Pending.Add(Admin(3, "nonotice", new string('C', 64)));
            engine.CurrentState.NetworkNotices.Add(new NetworkNotice { Id = ShaA, ImagePath = @"C:\Users\ana\Downloads\enforced.exe", Sha256 = ShaA, Enforced = true });
            engine.CurrentState.NetworkNotices.Add(new NetworkNotice { Id = ShaB, ImagePath = @"C:\Users\ana\Downloads\fwoff.exe", Sha256 = ShaB, Enforced = false });
            var groups = engine.Status(null, capped: false).Frozen.ToDictionary(g => g.Group);
            Assert.True(groups["enforced"].StaysWithoutInternet);
            Assert.False(groups["enforced"].KeepsInternet);
            Assert.False(groups["fwoff"].StaysWithoutInternet);   // the rule exists but Windows does not apply it
            Assert.True(groups["fwoff"].KeepsInternet);
            Assert.False(groups["nonotice"].StaysWithoutInternet);   // no rule could be made
            Assert.True(groups["nonotice"].KeepsInternet);
        }

        [Fact] // N3: the owner check reads the disk, so it never runs under the engine's lock; the path rules stay inside
        public void The_status_promise_follows_the_path_rule()
        {
            var (engine, _) = NewEngine();
            var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            var now = DateTime.UtcNow;
            engine.CurrentState.Pending.Add(new PendingFreeze { Pid = 1, StartTimeUtc = now, ImagePath = Path.Combine(programData, @"Microsoft\x\y.exe"), Group = "pd", Kind = FreezeKind.Decoy, Sha256 = ShaA, FrozenUtc = now });
            engine.CurrentState.Pending.Add(new PendingFreeze { Pid = 2, StartTimeUtc = now, ImagePath = @"C:\Users\ana\Downloads\x.exe", Group = "ok", Kind = FreezeKind.Decoy, Sha256 = ShaA, FrozenUtc = now });
            var groups = engine.Status(null).Frozen.ToDictionary(g => g.Group);
            Assert.False(groups["pd"].QuarantinesFile);
            Assert.True(groups["ok"].QuarantinesFile);
            // A real file owned by this (non-elevated) user is moved by the rule too: the owner check says no to "protected".
            var mine = TempFiles.NewFile("mio.exe");
            Assert.False(FileQuarantine.IsOwnedByAdmins(mine));   // NewFile makes the current user the owner, elevated or not
        }

        [Fact]
        public void AllowNetwork_for_a_whole_folder_refuses_Downloads_and_unblocks_every_program_inside_an_app_folder()
        {
            var profile = TestDecoys.Profile("ana");
            var (engine, fake) = NewEngine(profile: profile);
            var downloads = Path.Combine(profile.ProfileDir, "Downloads", "x.exe");
            var app = Path.Combine(profile.ProfileDir, @"AppData\Local\MyApp");
            var a = Path.Combine(app, "a.exe");
            var b = Path.Combine(app, @"sub\b.exe");
            var elsewhere = Path.Combine(profile.ProfileDir, @"AppData\Local\MyAppOther\c.exe");
            Started(engine, 987_501, downloads, ShaA);
            Started(engine, 987_502, a, ShaB);
            Started(engine, 987_503, b, new string('C', 64));
            Started(engine, 987_504, elsewhere, new string('D', 64));
            var views = engine.Status(null).WithoutInternet;
            Assert.True(views.Single(v => v.ImagePath == a).FolderApprovable);
            Assert.False(views.Single(v => v.ImagePath == downloads).FolderApprovable);

            Assert.False(engine.AllowNetwork(ShaA, wholeFolder: true));   // Downloads is too general
            Assert.Empty(engine.CurrentState.Approvals);
            Assert.Empty(fake.Unblocked);
            Assert.Equal(4, engine.CurrentState.NetworkNotices.Count);

            Assert.True(engine.AllowNetwork(ShaB, wholeFolder: true));
            var approval = Assert.Single(engine.CurrentState.Approvals);
            Assert.Equal(ApprovalKind.Network, approval.Kind);
            Assert.Equal(app, approval.Folder);
            Assert.Equal(new[] { a, b }.OrderBy(x => x), fake.Unblocked.OrderBy(x => x));
            Assert.Equal(new[] { downloads, elsewhere }.OrderBy(x => x), fake.Blocked.OrderBy(x => x));   // the neighbour folder keeps its rule
            Assert.Equal(new[] { downloads, elsewhere }.OrderBy(x => x), engine.CurrentState.NetworkNotices.Select(n => n.ImagePath).OrderBy(x => x));
            Assert.DoesNotContain(ShaB, engine.CurrentState.QuarantinedNetwork);
            Assert.DoesNotContain(new string('C', 64), engine.CurrentState.QuarantinedNetwork);
            Assert.Contains(ShaA, engine.CurrentState.QuarantinedNetwork);
        }

        [Fact]
        public void CloseProgram_kills_only_the_same_process()
        {
            var (engine, fake) = NewEngine();
            const string path = @"C:\Users\ana\Downloads\x.exe";
            var start1 = DateTime.UtcNow.AddMinutes(-5);
            var start2 = DateTime.UtcNow.AddMinutes(-4);
            var childStart = DateTime.UtcNow.AddMinutes(-3);
            Started(engine, 987_601, path, ShaA, start1);
            Started(engine, 987_602, path, ShaA, start2);                                  // a second copy of the same program
            Started(engine, 987_603, @"C:\Users\ana\Downloads\other.exe", ShaB);            // another program: untouched
            engine.Tree.Started(987_601, 1, start1);
            engine.Tree.Started(987_650, 987_601, childStart);                              // a child of the first copy
            engine.Tree.Started(987_651, 987_650, childStart.AddSeconds(1));                // and its own child

            Assert.True(engine.CloseProgram(ShaA, null));

            Assert.Equal(new[] { (987_601, start1), (987_602, start2), (987_650, childStart), (987_651, childStart.AddSeconds(1)) }.OrderBy(k => k.Item1),
                fake.Killed.OrderBy(k => k.Pid).Select(k => (k.Pid, k.Start)));
            Assert.DoesNotContain(fake.Calls, c => c.StartsWith("quarantinefile"));   // the file stays
            Assert.DoesNotContain(engine.CurrentState.NetworkNotices, n => n.Id == ShaA);
            Assert.Contains(engine.CurrentState.NetworkNotices, n => n.Id == ShaB);
            Assert.Contains(ShaA, engine.CurrentState.QuarantinedNetwork);              // the rule stays
            Assert.False(engine.CloseProgram(ShaA, null));
        }

        [Fact]
        public void KeepBlocked_with_a_session_only_decides_notices_of_that_session()
        {
            var (engine, _) = NewEngine();
            engine.CurrentState.NetworkNotices.Add(new NetworkNotice { Id = ShaA, ImagePath = @"C:\Users\ana\Downloads\x.exe", Sha256 = ShaA, SessionId = 5, TimeUtc = DateTime.UtcNow });
            engine.CurrentState.NetworkNotices.Add(new NetworkNotice { Id = ShaB, ImagePath = @"C:\Users\ana\Downloads\y.exe", Sha256 = ShaB, SessionId = -1, TimeUtc = DateTime.UtcNow });
            Assert.False(engine.KeepBlocked(ShaA, 6));                       // another session's notice is not theirs
            Assert.False(engine.CurrentState.NetworkNotices.First(n => n.Id == ShaA).Dismissed);
            Assert.True(engine.KeepBlocked(ShaA, 5));
            Assert.True(engine.KeepBlocked(ShaB, 5));                        // a notice with no known session is visible to every session
            Assert.True(engine.CurrentState.NetworkNotices.All(n => n.Dismissed));
        }

        [Fact]
        public void KeepBlocked_keeps_the_rule_and_remembers_the_decision()
        {
            var (engine, fake) = NewEngine();
            Started(engine, 987_700, @"C:\Users\ana\Downloads\x.exe", ShaA);
            var before = engine.Status(null).Version;
            Assert.True(engine.KeepBlocked(ShaA));
            var notice = Assert.Single(engine.CurrentState.NetworkNotices);
            Assert.True(notice.Dismissed);
            Assert.True(Assert.Single(engine.Status(null).WithoutInternet).Dismissed);
            Assert.Empty(fake.Unblocked);
            Assert.Single(fake.Blocked);
            Assert.Contains(ShaA, engine.CurrentState.QuarantinedNetwork);
            Assert.Empty(engine.CurrentState.Approvals);
            Assert.True(engine.Status(null).Version > before);
            Assert.Contains(fake.Alerts, a => a.Verdict == Verdict.LogOnly && a.Reason.Contains("bloqueado"));
            Assert.False(engine.KeepBlocked(ShaA));   // nothing changed

            // The program starts again: the notice is updated, not shown as new.
            var seen = notice.TimeUtc;
            Thread.Sleep(20);
            Started(engine, 987_701, @"C:\Users\ana\Downloads\x.exe", ShaA);
            Assert.Same(notice, Assert.Single(engine.CurrentState.NetworkNotices));
            Assert.True(notice.Dismissed);
            Assert.True(notice.TimeUtc > seen);

            // A dismissed notice can still be allowed.
            Assert.True(engine.AllowNetwork(ShaA, false));
            Assert.Empty(engine.CurrentState.NetworkNotices);
        }

        [Fact]
        public void A_program_seen_at_several_paths_is_one_notice_and_AllowNetwork_unblocks_every_path()
        {
            var (engine, fake) = NewEngine();
            const string one = @"C:\Users\ana\Downloads\x.exe";
            const string two = @"C:\Users\ana\Desktop\copy\x.exe";
            Started(engine, 987_710, one, ShaA);
            Started(engine, 987_711, two, ShaA);
            var notice = Assert.Single(engine.CurrentState.NetworkNotices);
            Assert.Equal(new[] { one, two }.OrderBy(x => x), notice.Paths.OrderBy(x => x));
            Assert.Equal(two, notice.ImagePath);   // the latest
            Assert.True(engine.AllowNetwork(ShaA, false));
            Assert.Equal(new[] { one, two }.OrderBy(x => x), fake.Unblocked.OrderBy(x => x));
            Assert.Empty(fake.Blocked);
            Assert.Empty(engine.CurrentState.NetworkNotices);
        }

        [Fact]
        public void CloseProgram_ends_the_processes_started_from_any_path_of_the_notice()
        {
            var (engine, fake) = NewEngine();
            var start1 = DateTime.UtcNow.AddMinutes(-5);
            var start2 = DateTime.UtcNow.AddMinutes(-4);
            Started(engine, 987_720, @"C:\Users\ana\Downloads\x.exe", ShaA, start1);
            Started(engine, 987_721, @"C:\Users\ana\Desktop\x.exe", ShaA, start2);
            Assert.True(engine.CloseProgram(ShaA, null));
            Assert.Equal(new[] { (987_720, start1), (987_721, start2) }, fake.Killed.OrderBy(k => k.Pid).Select(k => (k.Pid, k.Start)));
        }

        [Fact]
        public void CloseProgram_does_not_follow_a_tree_node_of_another_process_with_the_same_pid()
        {
            var (engine, fake) = NewEngine();
            var start = DateTime.UtcNow.AddMinutes(-5);
            Started(engine, 987_740, @"C:\Users\ana\Downloads\x.exe", ShaA, start);
            engine.Tree.Started(987_740, 1, start.AddMinutes(3));          // the PID now belongs to a newer process
            engine.Tree.Started(987_741, 987_740, start.AddMinutes(4));    // whose child is not ours
            Assert.True(engine.CloseProgram(ShaA, null));
            Assert.Equal(new[] { 987_740 }, fake.Killed.Select(k => k.Pid));   // the action itself checks the start of the root
        }

        [Fact]
        public void CloseProgram_finds_running_processes_by_path_after_a_restart()
        {
            var (engine, fake) = NewEngine();
            var folder = TempFiles.NewDir("app");
            var copy = Path.Combine(folder, "restarted.exe");
            File.Copy(TestHelper.Path, copy);
            foreach (var extra in Directory.GetFiles(Path.GetDirectoryName(TestHelper.Path)!, "FABX.TestHelper.exe.config")) File.Copy(extra, Path.Combine(folder, "restarted.exe.config"));
            Process? copied = null;
            using var bystander = TestHelper.Start("wait");   // the original helper: a different path, never touched
            try
            {
                copied = Process.Start(new ProcessStartInfo(copy, "wait") { UseShellExecute = false, CreateNoWindow = true })!;
                Thread.Sleep(300);
                var start = ProcessIdentity.StartTimeOf(copied.Id)!.Value;
                // As after a restart: the notice is saved, but this engine never saw the program start.
                engine.CurrentState.NetworkNotices.Add(new NetworkNotice { Id = ShaA, ImagePath = copy, Sha256 = ShaA });
                Assert.True(engine.CloseProgram(ShaA, null));
                var killed = Assert.Single(fake.Killed);
                Assert.Equal(copied.Id, killed.Pid);
                Assert.Equal(start, killed.Start);
                Assert.DoesNotContain(fake.Killed, k => k.Pid == bystander.Id);
                Assert.DoesNotContain(fake.Alerts, a => a.Reason.Contains("ningún proceso"));
            }
            finally
            {
                try { copied?.Kill(); } catch (InvalidOperationException) { }
                try { bystander.Kill(); } catch (InvalidOperationException) { }
                copied?.Dispose();
            }
        }

        /// <summary>A copy of the test helper in its own temp folder, started: the engine never saw it start.</summary>
        private static Process StartCopy(string name)
        {
            var folder = TempFiles.NewDir("app");
            var copy = Path.Combine(folder, name);
            File.Copy(TestHelper.Path, copy);
            foreach (var extra in Directory.GetFiles(Path.GetDirectoryName(TestHelper.Path)!, "FABX.TestHelper.exe.config")) File.Copy(extra, copy + ".config");
            var process = Process.Start(new ProcessStartInfo(copy, "wait") { UseShellExecute = false, CreateNoWindow = true })!;
            Thread.Sleep(300);
            return process;
        }

        [Fact]
        public void CloseProgram_keeps_the_group_of_a_decoy_culprit_so_its_file_can_still_be_quarantined()
        {
            var (engine, fake) = NewEngine();
            const string path = @"C:\Users\ana\Downloads\x.exe";
            var start = DateTime.UtcNow.AddMinutes(-5);
            Started(engine, 987_800, path, ShaA, start);
            engine.CurrentState.Pending.Add(new PendingFreeze { Pid = 987_800, StartTimeUtc = start, ImagePath = path, Group = "g-decoy", Kind = FreezeKind.Decoy, Role = MemberRole.Culprit, Sha256 = ShaA, SignatureState = "Unsigned" });
            Assert.True(engine.CloseProgram(ShaA, null));
            Assert.Contains(fake.Killed, k => k.Pid == 987_800);
            var group = Assert.Single(engine.Status(null).Frozen);
            Assert.Equal("g-decoy", group.Group);
            Assert.True(group.QuarantinesFile);
            // "Cerrar y poner en cuarentena" later still moves the file (the process is already gone).
            Assert.Equal(GroupOutcome.Done, engine.Close("g-decoy"));
            Assert.Contains(fake.Calls, call => call.StartsWith("quarantinefile " + path));
        }

        [Fact]
        public void CloseProgram_with_a_session_only_ends_processes_of_that_session()
        {
            var (engine, fake) = NewEngine();
            var own = Process.GetCurrentProcess().SessionId;
            Process? copied = null;
            try
            {
                copied = StartCopy("sessions.exe");
                var path = ProcessIdentity.ImagePathOf(copied.Id)!;
                void Notice() { engine.CurrentState.NetworkNotices.RemoveAll(n => n.Id == ShaA); engine.CurrentState.NetworkNotices.Add(new NetworkNotice { Id = ShaA, ImagePath = path, Sha256 = ShaA }); }

                Notice();
                Assert.True(engine.CloseProgram(ShaA, own + 100));   // another session's tray
                Assert.Empty(fake.Killed);
                Assert.Single(engine.CurrentState.NetworkNotices);   // a copy still runs in another session: its prompt stays
                Assert.Contains(fake.Alerts, a => a.Verdict == Verdict.LogOnly && a.Reason.Contains("en esta sesión") && a.Reason.Contains("otras sesiones"));

                Notice();
                Assert.True(engine.CloseProgram(ShaA, own));
                Assert.Equal(copied.Id, Assert.Single(fake.Killed).Pid);
                Assert.Empty(engine.CurrentState.NetworkNotices);   // nothing runs elsewhere: the notice goes

                fake.Killed.Clear();
                Notice();
                Assert.True(engine.CloseProgram(ShaA, null));   // the elevated helper: every session
                Assert.Equal(copied.Id, Assert.Single(fake.Killed).Pid);
            }
            finally { try { copied?.Kill(); } catch (InvalidOperationException) { } copied?.Dispose(); }
        }

        [Fact]
        public void CloseProgram_without_a_tree_node_only_follows_children_that_started_after_the_root()
        {
            var (engine, fake) = NewEngine();
            Process? copied = null;
            try
            {
                copied = StartCopy("nodeless.exe");
                var start = ProcessIdentity.StartTimeOf(copied.Id)!.Value;
                engine.Tree.Started(987_810, copied.Id, start.AddMinutes(-10));   // an older process that had this parent PID
                engine.Tree.Started(987_811, copied.Id, start.AddSeconds(5));     // a real child
                engine.CurrentState.NetworkNotices.Add(new NetworkNotice { Id = ShaA, ImagePath = ProcessIdentity.ImagePathOf(copied.Id)!, Sha256 = ShaA });
                Assert.True(engine.CloseProgram(ShaA, null));
                Assert.Equal(new[] { copied.Id, 987_811 }.OrderBy(x => x), fake.Killed.Select(k => k.Pid).OrderBy(x => x));
            }
            finally { try { copied?.Kill(); } catch (InvalidOperationException) { } copied?.Dispose(); }
        }

        [Fact]
        public void CloseProgram_leaves_the_frozen_bookkeeping_of_the_members_it_drops()
        {
            var (engine, fake) = NewEngine();
            Process? copied = null;
            try
            {
                copied = StartCopy("bookkeeping.exe");
                var path = ProcessIdentity.ImagePathOf(copied.Id)!;
                var start = ProcessIdentity.StartTimeOf(copied.Id)!.Value;
                // Frozen before a restart: the engine remembers it as frozen and already acted on (no group file to move: AdminRun).
                engine.CurrentState.Pending.Add(new PendingFreeze { Pid = copied.Id, StartTimeUtc = start, ImagePath = path, Group = "g-bk", Kind = FreezeKind.AdminRun, Role = MemberRole.Culprit });
                engine.RecoverPending();
                engine.CurrentState.NetworkNotices.Add(new NetworkNotice { Id = ShaA, ImagePath = path, Sha256 = ShaA });
                Assert.True(engine.CloseProgram(ShaA, null));
                Assert.Empty(engine.CurrentState.Pending);
                // The fake does not really end it: a new reading of a decoy is acted on again, which it would not be if the entry stayed.
                engine.Handle(new DecoyOpened(copied.Id, DateTime.UtcNow, @"C:\cebo", "cebo"), StandardUser(copied.Id));
                Assert.Single(fake.Frozen);
            }
            finally { try { copied?.Kill(); } catch (InvalidOperationException) { } copied?.Dispose(); }
        }

        [Fact]
        public void CloseProgram_says_so_when_nothing_was_running_and_writes_the_history()
        {
            var (engine, fake) = NewEngine();
            engine.CurrentState.NetworkNotices.Add(new NetworkNotice { Id = ShaB, ImagePath = @"C:\Users\ana\Downloads\y.exe", Sha256 = ShaB });   // as after a restart
            Assert.True(engine.CloseProgram(ShaB, null));
            Assert.Empty(fake.Killed);
            Assert.Contains(fake.Alerts, a => a.Verdict == Verdict.LogOnly && a.Reason.Contains("ningún proceso"));
            Assert.DoesNotContain(fake.Alerts, a => a.Reason.Contains("reinici"));
        }

        [Fact]
        public void A_process_closed_through_its_notice_leaves_its_frozen_group()
        {
            var (engine, fake) = NewEngine();
            var start = DateTime.UtcNow.AddMinutes(-5);
            Started(engine, 987_750, @"C:\Users\ana\Downloads\x.exe", ShaA, start);
            engine.CurrentState.Pending.Add(new PendingFreeze { Pid = 987_750, StartTimeUtc = start, ImagePath = @"C:\Users\ana\Downloads\x.exe", Group = "g-adm", Kind = FreezeKind.AdminRun, Role = MemberRole.Culprit });
            engine.CurrentState.Pending.Add(new PendingFreeze { Pid = 987_751, StartTimeUtc = start, ImagePath = @"C:\Users\ana\Downloads\y.exe", Group = "g-other", Kind = FreezeKind.Decoy, Role = MemberRole.Culprit });
            Assert.True(engine.CloseProgram(ShaA, null));
            Assert.Equal("g-other", Assert.Single(engine.Status(null).Frozen).Group);
            fake.KillResult = false;
            Started(engine, 987_752, @"C:\Users\ana\Downloads\z.exe", ShaB, start);
            engine.CurrentState.Pending.Add(new PendingFreeze { Pid = 987_752, StartTimeUtc = start, ImagePath = @"C:\Users\ana\Downloads\z.exe", Group = "g-z", Kind = FreezeKind.AdminRun, Role = MemberRole.Culprit });
            Assert.True(engine.CloseProgram(ShaB, null));
            Assert.Contains(engine.Status(null).Frozen, f => f.Group == "g-z");   // it could not be killed: still frozen
        }

        [Fact]
        public void The_self_check_alerts_reach_the_recent_alerts_and_the_notices_follow_the_firewall()
        {
            var (engine, fake) = NewEngine();
            Started(engine, 987_760, @"C:\Users\ana\Downloads\x.exe", ShaA);
            fake.QuarantineResult = NetworkQuarantineResult.Failed;
            Started(engine, 987_761, @"C:\Users\ana\Downloads\no-rule.exe", ShaB);   // no rule at all
            Assert.True(engine.CurrentState.NetworkNotices.Single(n => n.Id == ShaA).Enforced);
            var before = engine.Status(null).Version;

            fake.NextSelfCheck = new SelfCheckResult(false, new[] { new EngineAlert(Verdict.AlertOnly, "el firewall de prueba está apagado", null, null, DateTime.UtcNow) });
            engine.SelfCheck();
            var status = engine.Status(null);
            Assert.Contains(status.RecentAlerts, a => a.Reason.Contains("firewall de prueba"));
            Assert.True(status.Version > before);
            Assert.All(engine.CurrentState.NetworkNotices, n => Assert.False(n.Enforced));

            fake.NextSelfCheck = new SelfCheckResult(true, Array.Empty<EngineAlert>());
            engine.SelfCheck();
            Assert.True(engine.CurrentState.NetworkNotices.Single(n => n.Id == ShaA).Enforced);
            Assert.False(engine.CurrentState.NetworkNotices.Single(n => n.Id == ShaB).Enforced);   // a rule that was never created does not start to apply
        }

        [Fact]
        public void ProgramApprovable_is_false_without_a_hash_or_a_valid_signer()
        {
            var (engine, fake) = NewEngine();
            Started(engine, 987_770, @"C:\Users\ana\Downloads\x.exe", ShaA);
            Started(engine, 987_771, @"C:\Users\ana\Downloads\nohash.exe", "");
            var views = engine.Status(null).WithoutInternet;
            Assert.True(views.Single(v => v.ImagePath.EndsWith("x.exe")).ProgramApprovable);
            Assert.False(views.Single(v => v.ImagePath.EndsWith("nohash.exe")).ProgramApprovable);
        }

        [Fact]
        public void WaitForChange_clamps_its_timeout()
        {
            var (engine, _) = NewEngine();
            var version = engine.Status(null).Version;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Assert.False(engine.WaitForChange(version, TimeSpan.FromMilliseconds(-5)));   // negative: no wait
            Assert.True(watch.ElapsedMilliseconds < 500);

            bool? woke = null;
            var waiter = new Thread(() => woke = engine.WaitForChange(version, Timeout.InfiniteTimeSpan));   // an infinite wait is a day, not a bug
            waiter.Start();
            Thread.Sleep(200);
            Assert.Null(woke);
            engine.CurrentState.Approvals.Add(new Approval { Id = "x", Kind = ApprovalKind.Resource, Resource = @"C:\cebo", Sha256 = "AA" });
            Assert.True(engine.RemoveApproval("x"));   // a change the tray shows
            Assert.True(waiter.Join(TimeSpan.FromSeconds(10)));
            Assert.True(woke);
        }

        [Fact]
        public void Disposing_the_engine_wakes_WaitForChange()
        {
            var (engine, _) = NewEngine();
            var version = engine.Status(null).Version;
            bool? woke = null;
            var waiter = new Thread(() => woke = engine.WaitForChange(version, TimeSpan.FromSeconds(30)));
            waiter.Start();
            Thread.Sleep(200);
            engine.Dispose();
            Assert.True(waiter.Join(TimeSpan.FromSeconds(10)));
            Assert.False(woke);
        }

        [Fact]
        public void Recent_alerts_belong_to_a_session_like_the_groups()
        {
            var (engine, _) = NewEngine(configError: "roto");
            engine.ReportStartupProblems();   // a machine alert: no process
            using var p = TestHelper.Start("wait");
            try
            {
                engine.Handle(new DecoyOpened(p.Id, DateTime.UtcNow, @"C:\cebo", "cebo"), SignedLive(p, @"C:\Program Files\Acme\x.exe", "Acme Corp"));   // signed: it only warns
                var own = engine.Status(null).RecentAlerts.Single(a => a.ImagePath is not null);
                Assert.True(own.SessionId >= 0);
                var machine = engine.Status(null).RecentAlerts.Single(a => a.ImagePath is null);
                Assert.Equal(-1, machine.SessionId);
                Assert.Equal(2, engine.Status(own.SessionId).RecentAlerts.Count);
                var other = engine.Status(own.SessionId + 100).RecentAlerts;
                Assert.Equal(machine.Seq, Assert.Single(other).Seq);
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void Status_of_a_session_hides_other_sessions()
        {
            var (engine, _) = NewEngine();
            var now = DateTime.UtcNow;
            var file = @"C:\Users\ana\Downloads\x.exe";
            PendingFreeze Pending(int pid, string group, int session, MemberRole role, FreezeKind kind = FreezeKind.Decoy, string path = "") => new()
            {
                Pid = pid, StartTimeUtc = now.AddMinutes(-1), ImagePath = path.Length > 0 ? path : file, Reason = "motivo " + pid, FrozenUtc = now,
                Group = group, Kind = kind, Role = role, Resource = @"C:\cebo", ResourceLabel = "cartera", Sha256 = ShaA,
                SignatureState = "Unsigned", SessionId = session,
            };
            engine.CurrentState.Pending.Add(Pending(1001, "g-one", 1, MemberRole.Culprit));
            engine.CurrentState.Pending.Add(Pending(1002, "g-one", 1, MemberRole.Child, path: @"C:\Users\ana\Downloads\child.exe"));
            engine.CurrentState.Pending.Add(Pending(2001, "g-two", 2, MemberRole.Culprit));
            engine.CurrentState.Pending.Add(Pending(3001, "g-unknown", -1, MemberRole.Culprit, FreezeKind.AdminRun));
            engine.CurrentState.Pending.Add(new PendingFreeze { Pid = 4001, StartTimeUtc = now, ImagePath = file, SessionId = 1 });   // Plan 3: no group
            engine.CurrentState.NetworkNotices.Add(new NetworkNotice { Id = "n1", ImagePath = file, SessionId = 1 });
            engine.CurrentState.NetworkNotices.Add(new NetworkNotice { Id = "n2", ImagePath = file, SessionId = 2 });
            engine.CurrentState.NetworkNotices.Add(new NetworkNotice { Id = "n3", ImagePath = file, SessionId = -1 });

            var one = engine.Status(1);
            Assert.Equal(new[] { "g-one", "g-unknown", "4001-" + now.Ticks }.OrderBy(x => x), one.Frozen.Select(f => f.Group).OrderBy(x => x));
            Assert.Equal(new[] { "n1", "n3" }, one.WithoutInternet.Select(n => n.Id).OrderBy(x => x));
            Assert.Equal(new[] { "g-one", "g-two", "g-unknown", "4001-" + now.Ticks }.OrderBy(x => x), engine.Status(null).Frozen.Select(f => f.Group).OrderBy(x => x));
            Assert.Equal(new[] { "g-two", "g-unknown" }.OrderBy(x => x), engine.Status(2).Frozen.Select(f => f.Group).OrderBy(x => x));

            var group = one.Frozen.Single(f => f.Group == "g-one");
            Assert.Equal(FreezeKind.Decoy, group.Kind);
            Assert.Equal(1001, group.Culprit.Pid);
            Assert.Equal(MemberRole.Culprit, group.Culprit.Role);
            Assert.Null(group.Launcher);
            Assert.Equal(2, group.Members.Count);
            Assert.Equal("motivo 1001", group.Reason);
            Assert.Equal("cartera", group.ResourceLabel);
            Assert.Equal(1, group.SessionId);
            Assert.True(group.QuarantinesFile);                                   // a decoy culprit in a user folder with a hash
            Assert.False(one.Frozen.Single(f => f.Group == "g-unknown").QuarantinesFile);   // AdminRun never moves a file
            var plan3 = one.Frozen.Single(f => f.Group.StartsWith("4001"));
            Assert.Equal(4001, plan3.Culprit.Pid);
            Assert.Single(plan3.Members);
        }

        [Fact]
        public void Status_launcher_and_the_move_promise_follow_what_Close_does()
        {
            var (engine, _) = NewEngine();
            var now = DateTime.UtcNow;
            PendingFreeze Member(int pid, MemberRole role, string path, string signer = "", FreezeKind kind = FreezeKind.BrowserDebug) => new()
            {
                Pid = pid, StartTimeUtc = now, ImagePath = path, Group = "g", Kind = kind, Role = role, Sha256 = ShaA, FrozenUtc = now,
                Signer = signer.Length > 0 ? signer : null, SignatureState = signer.Length > 0 ? "Valid" : "Unsigned",
            };
            engine.CurrentState.Pending.Add(Member(1, MemberRole.Culprit, @"C:\Program Files\Google\Chrome\Application\chrome.exe", "Google LLC"));
            engine.CurrentState.Pending.Add(Member(2, MemberRole.Launcher, @"C:\Users\ana\Downloads\launcher.exe"));
            var view = Assert.Single(engine.Status(null).Frozen);
            Assert.Equal(2, view.Launcher!.Pid);
            Assert.Equal(1, view.Culprit.Pid);
            Assert.True(view.QuarantinesFile);   // the launcher's file moves for a browser driven through debugging
            Assert.Equal(Fabx.Core.Engine.FabxEngine.FileToQuarantine(FabxConfig.SafeDefault(), engine.CurrentState.Pending) is not null, view.QuarantinesFile);

            engine.CurrentState.Pending.Clear();
            engine.CurrentState.Pending.Add(Member(3, MemberRole.Culprit, @"C:\Program Files\Python\python.exe", "Python Software Foundation", FreezeKind.Decoy));
            Assert.False(Assert.Single(engine.Status(null).Frozen).QuarantinesFile);   // a signed interpreter is never moved
        }

        [Fact]
        public void WaitForChange_returns_at_the_next_freeze_and_times_out_without_one()
        {
            var (engine, _) = NewEngine();
            var version = engine.Status(null).Version;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Assert.False(engine.WaitForChange(version, TimeSpan.FromMilliseconds(300)));
            Assert.True(watch.ElapsedMilliseconds >= 250);
            Assert.Equal(version, engine.Status(null).Version);

            using var p = TestHelper.Start("wait");
            try
            {
                bool? woke = null;
                var waiter = new Thread(() => woke = engine.WaitForChange(version, TimeSpan.FromSeconds(20)));
                waiter.Start();
                Thread.Sleep(200);
                Assert.Null(woke);
                engine.Handle(new DecoyOpened(p.Id, DateTime.UtcNow, @"C:\cebo", "cebo"), StandardUser(p.Id));
                Assert.True(waiter.Join(TimeSpan.FromSeconds(10)));
                Assert.True(woke);
                var status = engine.Status(null);
                Assert.True(status.Version > version);
                Assert.Single(status.Frozen);
                Assert.True(engine.WaitForChange(version, TimeSpan.Zero));   // already past: no wait
                Assert.False(engine.WaitForChange(status.Version, TimeSpan.FromMilliseconds(100)));
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void Approvals_get_an_id_and_RemoveApproval_removes_it()
        {
            var dir = TempFiles.NewDir("state");
            var seed = new FabxState();
            seed.Approvals.Add(new Approval { Kind = ApprovalKind.Network, Sha256 = ShaA, CreatedUtc = DateTime.UtcNow });
            seed.Approvals.Add(new Approval { Id = "keepme", Kind = ApprovalKind.Resource, Signer = "Google LLC", ExeName = "chrome.exe", Resource = @"C:\x", CreatedUtc = DateTime.UtcNow });
            new StateStore(dir).Save(seed);

            var (engine, fake) = NewEngine(stateDir: dir);
            Assert.All(engine.CurrentState.Approvals, a => Assert.False(string.IsNullOrEmpty(a.Id)));
            Assert.Contains(engine.CurrentState.Approvals, a => a.Id == "keepme");
            var generated = engine.CurrentState.Approvals.Single(a => a.Id != "keepme").Id;
            Assert.Equal(32, generated!.Length);   // a GUID without dashes
            Assert.Equal(engine.CurrentState.Approvals.Select(a => a.Id).OrderBy(x => x), new StateStore(dir).Load().Approvals.Select(a => a.Id).OrderBy(x => x));   // saved

            var status = engine.Status(null);
            Assert.Equal(2, status.Approvals.Count);
            var view = status.Approvals.Single(a => a.Id == "keepme");
            Assert.Equal(ApprovalKind.Resource, view.Kind);
            Assert.Equal("Google LLC", view.Signer);
            Assert.Equal("chrome.exe", view.ExeName);
            Assert.Equal(@"C:\x", view.Resource);

            Assert.False(engine.RemoveApproval("nope"));
            Assert.True(engine.RemoveApproval(generated));
            Assert.False(engine.RemoveApproval(generated));
            Assert.Equal("keepme", Assert.Single(engine.Status(null).Approvals).Id);
            Assert.Equal("keepme", Assert.Single(new StateStore(dir).Load().Approvals).Id);
            Assert.True(engine.Status(null).Version > status.Version);
        }

        [Fact]
        public void RecentAlerts_keep_the_last_50_AlertOnly_with_increasing_Seq()
        {
            var (engine, fake) = NewEngine();   // a validly signed program opening a decoy is an alert only
            for (var i = 0; i < 60; i++)
            {
                var who = new ProcessIdentity(988_000 + i, 1, $@"C:\Users\ana\Downloads\x{i}.exe", "AB" + i, new SignatureInfo(SignatureState.Valid, "Acme Corp"), DateTime.UtcNow.AddMinutes(-1), false);
                engine.Handle(new DecoyOpened(who.Pid, DateTime.UtcNow, @"C:\cebo", "cebo"), who);
            }
            var alerts = engine.Status(null).RecentAlerts;
            Assert.Equal(50, alerts.Count);
            Assert.Equal(alerts.Select(a => a.Seq).OrderBy(x => x), alerts.Select(a => a.Seq));
            Assert.Equal(alerts.Select(a => a.Seq).Distinct().Count(), alerts.Count);
            Assert.EndsWith("x59.exe", alerts.Last().ImagePath);
            Assert.EndsWith("x10.exe", alerts.First().ImagePath);
            Assert.Equal(@"C:\cebo", alerts.Last().Resource);
            Assert.Contains("un programa firmado", alerts.Last().Reason);
            Assert.DoesNotContain(fake.Alerts, a => a.Verdict == Verdict.Freeze);
        }

        // ---- the new principle: nothing gets in the way of installing programs; secrets are protected from the first day ----

        private static ProcessIdentity SignedAs(int pid, string path, string signer, string sha) =>
            new(pid, 1, path, sha, new SignatureInfo(SignatureState.Valid, signer), DateTime.UtcNow.AddMinutes(-1), false);

        [Fact]
        public void An_unsigned_program_opening_a_decoy_is_frozen_on_the_first_day()
        {
            var (engine, fake) = NewEngine();   // installed just now, freezing never turned on
            Assert.False(engine.CurrentState.FreezingEnabled);
            using var p = TestHelper.Start("wait");
            try
            {
                engine.Handle(new DecoyOpened(p.Id, DateTime.UtcNow, @"C:\cebo", "cebo"), StandardUser(p.Id));
                Assert.Equal(p.Id, fake.Frozen.Single().Single());
                Assert.Equal(FreezeKind.Decoy, Assert.Single(engine.CurrentState.Pending).Kind);
                Assert.Empty(fake.Quarantined);   // frozen, not cut off from the internet
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void A_signed_program_opening_a_decoy_only_warns_and_is_not_frozen()
        {
            var (engine, fake) = NewEngine();
            var who = SignedAs(988_500, @"C:\Program Files\Acme\backup.exe", "Acme Corp", "AC01");
            engine.Handle(new DecoyOpened(who.Pid, DateTime.UtcNow, @"C:\cebo", "cartera"), who);
            Assert.Empty(fake.Frozen);
            Assert.Empty(engine.CurrentState.Pending);
            var alert = Assert.Single(fake.Alerts, a => a.Verdict == Verdict.AlertOnly);
            Assert.Contains("un programa firmado (Acme Corp) abrió un cebo", alert.Reason);
            Assert.Single(engine.Status(null).RecentAlerts);
        }

        [Fact]
        public void A_signed_program_reading_a_guarded_file_only_warns()
        {
            var (engine, fake) = NewEngine();
            var who = SignedAs(988_501, @"C:\Program Files\Acme\backup.exe", "Acme Corp", "AC01");
            engine.Handle(new GuardedFileOpened(who.Pid, DateTime.UtcNow, ChromeSpec.Path, ChromeSpec), who);
            Assert.Empty(fake.Frozen);
            Assert.Contains(fake.Alerts, a => a.Verdict == Verdict.AlertOnly && a.Reason.Contains("leyó contraseñas de Chrome; no se congela"));
        }

        [Fact]
        public void A_validly_signed_script_host_opening_a_decoy_is_frozen()
        {
            var (engine, fake) = NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                var powershell = SignedLive(p, @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", "Microsoft Windows");
                engine.Handle(new DecoyOpened(p.Id, DateTime.UtcNow, @"C:\cebo", "cebo"), powershell);
                Assert.Single(fake.Frozen);
                Assert.Single(engine.CurrentState.Pending);
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void The_same_signed_program_warns_about_the_same_resource_once_every_24_hours()
        {
            var (engine, fake) = NewEngine();
            var now = DateTime.UtcNow;
            engine.Clock = () => now;
            // Same program (hash), different processes: each is a new alert for the engine, but the tray hears of it once.
            for (var i = 0; i < 3; i++)
                engine.Handle(new DecoyOpened(988_600 + i, DateTime.UtcNow, @"C:\cebo", "cartera"), SignedAs(988_600 + i, @"C:\Program Files\Acme\backup.exe", "Acme Corp", "AC02"));
            Assert.Single(engine.Status(null).RecentAlerts);
            Assert.Single(fake.Alerts, a => a.Verdict == Verdict.AlertOnly);
            Assert.Equal(2, fake.Alerts.Count(a => a.Verdict == Verdict.LogOnly && a.Reason.Contains("un programa firmado (Acme Corp) abrió un cebo")));   // the repeats are in the history

            // Another resource, or another program, is a new warning.
            engine.Handle(new DecoyOpened(988_610, DateTime.UtcNow, @"C:\otro-cebo", "otra"), SignedAs(988_610, @"C:\Program Files\Acme\backup.exe", "Acme Corp", "AC02"));
            engine.Handle(new DecoyOpened(988_611, DateTime.UtcNow, @"C:\cebo", "cartera"), SignedAs(988_611, @"C:\Program Files\Beta\sync.exe", "Beta Inc", "BE02"));
            Assert.Equal(3, engine.Status(null).RecentAlerts.Count);

            // A day later it warns again.
            now = now.AddHours(24).AddMinutes(1);
            engine.Handle(new DecoyOpened(988_620, DateTime.UtcNow, @"C:\cebo", "cartera"), SignedAs(988_620, @"C:\Program Files\Acme\backup.exe", "Acme Corp", "AC02"));
            Assert.Equal(4, engine.Status(null).RecentAlerts.Count);
        }

        [Fact]
        public void Without_a_hash_a_signed_program_is_the_same_by_signer_and_exe_name()
        {
            var (engine, _) = NewEngine();
            for (var i = 0; i < 2; i++)
                engine.Handle(new DecoyOpened(988_700 + i, DateTime.UtcNow, @"C:\cebo", "cartera"), SignedAs(988_700 + i, @"C:\Program Files\Acme\backup.exe", "Acme Corp", ""));
            Assert.Single(engine.Status(null).RecentAlerts);
        }

        [Fact]
        public void Log_only_entries_never_reach_the_tray_alerts()
        {
            var (engine, fake) = NewEngine();
            var who = SignedAs(988_800, @"C:\Program Files\Acme\backup.exe", "Acme Corp", "AC03");
            engine.CurrentState.Approvals.Add(Approvals.For(ApprovalKind.Resource, who, @"C:\cebo"));
            engine.Handle(new DecoyOpened(who.Pid, DateTime.UtcNow, @"C:\cebo", "cartera"), who);   // approved: LogOnly
            var unsignedAdmin = new ProcessIdentity(988_801, 1, @"C:\Users\ana\Downloads\x.exe", "AD01", SignatureInfo.Unsigned, DateTime.UtcNow.AddMinutes(-1), IsElevated: true);
            engine.Handle(new ProcessStarted(unsignedAdmin.Pid, DateTime.UtcNow, 1), unsignedAdmin);   // LogOnly
            Assert.Equal(2, fake.Alerts.Count(a => a.Verdict == Verdict.LogOnly));
            Assert.Empty(engine.Status(null).RecentAlerts);
        }

        [Fact]
        public void An_unsigned_program_run_as_administrator_is_only_logged()
        {
            var (engine, fake) = NewEngine();
            var who = new ProcessIdentity(988_900, 1, @"C:\Users\ana\AppData\Local\Temp\is-ABCDE.tmp\Setup.tmp", "AD02", SignatureInfo.Unsigned, DateTime.UtcNow.AddMinutes(-1), IsElevated: true);
            engine.Handle(new ProcessStarted(who.Pid, DateTime.UtcNow, 1), who);
            Assert.Empty(fake.Frozen);
            Assert.Empty(fake.Quarantined);
            Assert.Empty(engine.CurrentState.Pending);
            Assert.Empty(engine.CurrentState.NetworkNotices);
            Assert.Contains(fake.Alerts, a => a.Verdict == Verdict.LogOnly && a.Reason.Contains("sin firma como administrador"));
        }

        [Fact]
        public void A_new_unsigned_program_in_a_user_folder_is_neither_held_nor_cut_off()
        {
            var (engine, fake) = NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(100);
                engine.Handle(new ProcessStarted(p.Id, DateTime.UtcNow, 1), null);   // identified by the engine itself, as the watcher reports it
                Assert.Empty(fake.Calls);   // not frozen while identified, no rule, nothing thawed
                Assert.DoesNotContain(fake.Alerts, a => a.Verdict != Verdict.LogOnly);
                Assert.Empty(engine.CurrentState.NetworkNotices);
                Assert.Empty(engine.CurrentState.QuarantinedNetwork);
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void A_browser_debug_launch_by_a_signed_program_only_warns()
        {
            var (engine, fake) = NewEngine();
            using var browser = TestHelper.Start("wait");
            try
            {
                var chrome = SignedLive(browser, @"C:\Program Files\Google\Chrome\Application\chrome.exe", "Google LLC");
                var ide = SignedAs(988_950, @"C:\Program Files\IDE\ide.exe", "Acme IDE", "ID01");
                engine.Handle(new ProcessStarted(browser.Id, DateTime.UtcNow, ide.Pid, "chrome.exe --remote-debugging-port=9222", ide), chrome);
                Assert.Empty(fake.Frozen);
                Assert.Contains(fake.Alerts, a => a.Verdict == Verdict.AlertOnly && a.Reason.Contains("lo lanzó un programa firmado"));
            }
            finally { browser.Kill(); }
        }

        [Fact]
        public void A_session_0_group_is_shown_to_every_session()
        {
            var (engine, _) = NewEngine();
            engine.CurrentState.Pending.Add(new PendingFreeze { Pid = 7, StartTimeUtc = DateTime.UtcNow, ImagePath = @"C:\Users\ana\Downloads\x.exe", Group = "s0", Kind = FreezeKind.Decoy, SessionId = 0 });
            engine.CurrentState.Pending.Add(new PendingFreeze { Pid = 8, StartTimeUtc = DateTime.UtcNow, ImagePath = @"C:\Users\ana\Downloads\y.exe", Group = "s2", Kind = FreezeKind.Decoy, SessionId = 2 });
            Assert.Equal(new[] { "s0", "s2" }, engine.Status(2).Frozen.Select(g => g.Group).OrderBy(x => x));
            Assert.Equal(new[] { "s0" }, engine.Status(1).Frozen.Select(g => g.Group));
        }

        [Fact]
        public void Status_always_says_freezing_is_on_and_there_is_no_learning()
        {
            var (engine, _) = NewEngine();
            var status = engine.Status(null);
            Assert.False(status.Learning);
            Assert.False(status.ProposeFreezing);
            Assert.True(status.FreezingEnabled);
            Assert.Equal(DateTime.MinValue, status.LearningEndsUtc);
        }

        // ---- the migration of an install upgraded from 0.2.0 ----

        private static PendingFreeze PendingOf(Process p, string group, FreezeKind kind, string path) =>
            new() { Pid = p.Id, StartTimeUtc = ProcessIdentity.StartTimeOf(p.Id)!.Value, ImagePath = path, Group = group, Kind = kind, Role = MemberRole.Culprit, SignatureState = "Unsigned" };

        [Fact]
        public void The_migration_lifts_every_notice_resumes_old_admin_groups_and_keeps_the_other_groups()
        {
            var dir = TempFiles.NewDir("state");
            var (engine, fake) = NewEngine(stateDir: dir);
            using var admin = TestHelper.Start("wait");
            using var thief = TestHelper.Start("wait");
            try
            {
                const string a = @"C:\Users\ana\Downloads\a.exe";
                const string b = @"C:\Users\ana\AppData\Local\Temp\is-X.tmp\Setup.tmp";
                Started(engine, 987_900, a, ShaA);
                Started(engine, 987_901, b, ShaB);
                engine.CurrentState.Pending.Add(PendingOf(admin, "old-admin", FreezeKind.AdminRun, b));
                engine.CurrentState.Pending.Add(PendingOf(thief, "thief", FreezeKind.Decoy, @"C:\Users\ana\Downloads\thief.exe"));
                Assert.Equal(2, fake.Blocked.Count);

                engine.MigrateRemovedRules();

                Assert.Empty(engine.CurrentState.NetworkNotices);
                Assert.Empty(engine.CurrentState.QuarantinedNetwork);
                Assert.Empty(fake.Blocked);
                Assert.Contains(a, fake.Unblocked);
                Assert.Contains(b, fake.Unblocked);
                Assert.Empty(engine.CurrentState.PendingUnblocks);
                Assert.Single(fake.Alerts, x => x.Verdict == Verdict.LogOnly && x.Reason == "FABX ya no deja sin internet a los programas por precaución: vuelve a tener internet: " + a);
                Assert.Single(fake.Alerts, x => x.Verdict == Verdict.LogOnly && x.Reason == "FABX ya no deja sin internet a los programas por precaución: vuelve a tener internet: " + b);
                // The group frozen for being elevated and unsigned is resumed and dropped; the one frozen for touching a decoy stays frozen.
                Assert.Contains($"resumefully {admin.Id}", fake.Calls);
                Assert.DoesNotContain($"resumefully {thief.Id}", fake.Calls);
                Assert.DoesNotContain(engine.CurrentState.Pending, x => x.Group == "old-admin");
                Assert.Contains(engine.CurrentState.Pending, x => x.Group == "thief");
                Assert.Single(fake.Alerts, x => x.Reason == "ya no se congelan los programas sin firma que se ejecutan como administrador: reanudado " + b);
                Assert.Empty(engine.Status(null).WithoutInternet);

                // The next start has nothing to lift: nothing happens and nothing is written.
                var stateFile = Path.Combine(dir, "state.json");
                var written = File.GetLastWriteTimeUtc(stateFile);
                var alerts = fake.Alerts.Count;
                var unblocks = fake.Unblocked.Count;
                var calls = fake.Calls.Count;
                Thread.Sleep(50);
                engine.MigrateRemovedRules();
                Assert.Equal(alerts, fake.Alerts.Count);
                Assert.Equal(unblocks, fake.Unblocked.Count);
                Assert.Equal(calls, fake.Calls.Count);
                Assert.Equal(written, File.GetLastWriteTimeUtc(stateFile));
            }
            finally { admin.Kill(); thief.Kill(); }
        }

        [Fact]
        public void A_rule_the_migration_cannot_remove_stays_in_the_retry_list_and_the_self_check_removes_it()
        {
            var (engine, fake) = NewEngine();
            const string path = @"C:\Users\ana\Downloads\a.exe";
            Started(engine, 987_910, path, ShaA);
            fake.UnblockWorks = false;
            engine.MigrateRemovedRules();
            Assert.Empty(engine.CurrentState.NetworkNotices);   // the notice goes whatever came of the rule
            var pending = Assert.Single(engine.CurrentState.PendingUnblocks);
            Assert.Equal(path, pending.Path);
            Assert.Equal(FabxEngine.MigrationApprovalId, pending.ApprovalId);

            fake.UnblockWorks = true;
            engine.SelfCheck();
            Assert.Empty(fake.Blocked);
            Assert.Empty(engine.CurrentState.PendingUnblocks);
        }

        [Fact]
        public void The_migration_also_removes_a_rule_of_the_group_that_no_notice_explains()
        {
            var (engine, fake) = NewEngine();
            fake.Blocked.Add(@"C:\Users\ana\Downloads\stray.exe");
            engine.MigrateRemovedRules();
            Assert.Empty(fake.Blocked);
            Assert.Contains(fake.Alerts, a => a.Verdict == Verdict.LogOnly && a.Reason.Contains("quitadas 1 reglas del firewall de FABX"));
        }

        [Fact]
        public void The_migration_forgets_the_hashes_that_froze_the_shells_of_programs_without_internet()
        {
            var (engine, _) = NewEngine();
            engine.CurrentState.QuarantinedNetwork.Add(ShaA);
            engine.MigrateRemovedRules();
            Assert.Empty(engine.CurrentState.QuarantinedNetwork);
        }

        // ---- helpers -----------------------------------------------------------------------

        /// <summary>
        /// The live process as an ordinary (not elevated) program, whatever the test runs as. On a GitHub runner every process is
        /// elevated, and an elevated unsigned program is the AdminRun case, not the ordinary case these tests mean.
        /// </summary>
        internal static ProcessIdentity? StandardUser(int pid, DateTime? notStartedAfterUtc = null) =>
            ProcessIdentity.Capture(pid, notStartedAfterUtc) is { } captured ? captured with { IsElevated = false } : null;

        /// <summary>The live test helper, presented with another path and a valid signature.</summary>
        internal static ProcessIdentity SignedLive(Process p, string imagePath, string signer) =>
            StandardUser(p.Id)! with { ImagePath = imagePath, Signature = new SignatureInfo(SignatureState.Valid, signer), IsElevated = false };

        /// <summary>The live test helper, presented with another path and no signature.</summary>
        internal static ProcessIdentity UnsignedLive(Process p, string imagePath) =>
            StandardUser(p.Id)! with { ImagePath = imagePath, Signature = SignatureInfo.Unsigned, IsElevated = false };

        internal static EngineAlert SampleAlert(string reason) =>
            new EngineAlert(Verdict.Freeze, reason, new ProcessIdentity(42, 1, @"C:\Users\José Núñez\Downloads\x.exe", "AA", SignatureInfo.Unsigned, DateTime.UtcNow), @"C:\cebo", DateTime.UtcNow);

        private static readonly GuardedFileSpec ChromeSpec = new GuardedFileSpec
        {
            Path = @"C:\Users\ana\AppData\Local\Google\Chrome\User Data\Default\Login Data",
            Label = "contraseñas de Chrome",
            Owners = { new OwnerSpec { Signer = "Google LLC", ExeName = "chrome.exe" } },
        };

        private static bool IsSuspended(Process p) => Suspension.IsFrozen(p);

        private static (FabxEngine Engine, FakeActions Fake) NewEngine(string? configError = null, bool corruptState = false,
            FabxConfig? config = null, UserProfile? profile = null, int? onlyDescendantsOf = null, string? stateDir = null)
        {
            config ??= FabxConfig.SafeDefault();
            var dir = stateDir ?? TempFiles.NewDir("state");
            if (corruptState) File.WriteAllText(Path.Combine(dir, "state.json"), "{ roto");
            var fake = new FakeActions();
            var options = new EngineOptions("FABX-Test-f-" + Guid.NewGuid().ToString("N"), "FABX-Test-p-" + Guid.NewGuid().ToString("N"),
                profile is null ? Array.Empty<UserProfile>() : new[] { profile }, configError, onlyDescendantsOf);
            var engine = new FabxEngine(config, new StateStore(dir), fake, options);
            Fakes.Add(engine, fake);
            // "Cerrar" finds a program's running processes by path: the programs seeded below count as running (they are made up).
            engine.RunningFinder = paths => FabxEngine.RunningFrom(paths)
                .Concat(Simulated.GetOrCreateValue(engine).Where(r => paths.Contains(r.Path, StringComparer.OrdinalIgnoreCase)).Select(r => (r.Pid, r.Start)))
                .GroupBy(r => r.Pid).Select(g => g.First()).ToList();
            return (engine, fake);
        }
    }

    /// <summary>Records what the engine asked for and does nothing.</summary>
    internal sealed class FakeActions : IEngineActions
    {
        public List<IReadOnlyList<int>> Frozen { get; } = new();
        public List<int> Resumed { get; } = new();
        public List<ProcessIdentity> Quarantined { get; } = new();
        public List<EngineAlert> Alerts { get; } = new();
        /// <summary>"freeze &lt;pids&gt;", "resume &lt;pid&gt;", "quarantine &lt;pid&gt;", in order.</summary>
        public List<string> Calls { get; } = new();

        public bool Freeze(IReadOnlyList<int> pids) { lock (Frozen) { Frozen.Add(pids.ToList()); Calls.Add("freeze " + string.Join(" ", pids)); } return true; }
        public bool Resume(int pid) { lock (Frozen) { Resumed.Add(pid); Calls.Add("resume " + pid); } return true; }
        /// <summary>What the next thaws and kills report (false: the process could not be thawed or ended).</summary>
        public bool ResumeFullyResult { get; set; } = true;
        public bool KillResult { get; set; } = true;
        public bool ResumeFully(int pid, DateTime startUtc) { lock (Frozen) Calls.Add("resumefully " + pid); return ResumeFullyResult; }
        public bool Kill(int pid, DateTime startUtc) { lock (Frozen) { Calls.Add("kill " + pid); Killed.Add((pid, startUtc)); } return KillResult; }
        public List<(int Pid, DateTime Start)> Killed { get; } = new();
        /// <summary>The paths with a firewall rule: added by the quarantines that worked, removed by <see cref="Unblock"/>.</summary>
        public List<string> Blocked { get; } = new();
        public List<string> Unblocked { get; } = new();
        public bool UnblockWorks { get; set; } = true;
        public bool Unblock(string imagePath)
        {
            lock (Frozen)
            {
                Unblocked.Add(imagePath);
                if (!UnblockWorks) return false;
                return Blocked.RemoveAll(b => string.Equals(b, imagePath, StringComparison.OrdinalIgnoreCase)) > 0;
            }
        }
        public int BlockedPathsCalls;
        /// <summary>The firewall cannot be asked: <see cref="BlockedPaths"/> says "unknown" (null), which is not "no rules".</summary>
        public bool BlockedPathsFail { get; set; }
        public IReadOnlyList<string>? BlockedPaths() { Interlocked.Increment(ref BlockedPathsCalls); lock (Frozen) return BlockedPathsFail ? null : Blocked.ToArray(); }
        /// <summary>What the next file quarantines report.</summary>
        public QuarantineFileResult FileResult { get; set; } = QuarantineFileResult.Moved;
        public FileQuarantineOutcome QuarantineFile(string path, string sha256)
        {
            lock (Frozen) Calls.Add($"quarantinefile {path} {sha256}");
            return new FileQuarantineOutcome(FileResult, FileResult == QuarantineFileResult.Moved ? sha256.ToUpperInvariant() + ".bin" : null);
        }
        /// <summary>What the next quarantines report.</summary>
        public NetworkQuarantineResult QuarantineResult { get; set; } = NetworkQuarantineResult.Blocked;
        /// <summary>Runs inside the quarantine call, before its rule exists (a decision made in the meantime).</summary>
        public Action<ProcessIdentity>? OnQuarantine { get; set; }
        public NetworkQuarantineResult QuarantineNetwork(ProcessIdentity who)
        {
            OnQuarantine?.Invoke(who);
            lock (Frozen)
            {
                Quarantined.Add(who); Calls.Add("quarantine " + who.Pid);
                if (QuarantineResult != NetworkQuarantineResult.Unavailable && QuarantineResult != NetworkQuarantineResult.Failed && !Blocked.Contains(who.ImagePath)) Blocked.Add(who.ImagePath);
            }
            return QuarantineResult;
        }
        public void Alert(EngineAlert alert) { lock (Alerts) Alerts.Add(alert); }
        public int SelfChecks;
        public IReadOnlyCollection<string> LastRunningQuarantined { get; private set; } = Array.Empty<string>();
        /// <summary>What the next self-check reports (firewall state and alerts).</summary>
        public SelfCheckResult NextSelfCheck { get; set; } = new SelfCheckResult(null, Array.Empty<EngineAlert>());
        public SelfCheckResult SelfCheck(IReadOnlyCollection<string> runningQuarantined)
        {
            LastRunningQuarantined = runningQuarantined;
            Interlocked.Increment(ref SelfChecks);
            return NextSelfCheck;
        }
    }

    /// <summary>
    /// Records what the engine asked for and lets the real actions do it, but freezes only this test's
    /// helper program. An engine in an admin test watches every process on the machine: left alone it
    /// froze the service tests' FABX.Service.exe (unsigned, run as administrator) running alongside, and it
    /// would freeze any such program the user starts meanwhile.
    /// </summary>
    internal sealed class RecordingActions : IEngineActions
    {
        private readonly IEngineActions _inner;
        public RecordingActions(IEngineActions inner) => _inner = inner;

        public List<IReadOnlyList<int>> Frozen { get; } = new();
        public List<EngineAlert> Alerts { get; } = new();

        public bool Freeze(IReadOnlyList<int> pids)
        {
            lock (Frozen) Frozen.Add(pids.ToList());
            // Someone else's culprit is refused like a protected process: the engine then reports it unfrozen.
            if (pids.Count == 0 || !IsTestHelper(pids[0])) return false;
            return _inner.Freeze(pids.Where(IsTestHelper).ToList());
        }

        private static bool IsTestHelper(int pid) =>
            string.Equals(ProcessIdentity.ImagePathOf(pid), Path.GetFullPath(TestHelper.Path), StringComparison.OrdinalIgnoreCase);

        public bool Resume(int pid) => _inner.Resume(pid);
        public bool ResumeFully(int pid, DateTime startUtc) => _inner.ResumeFully(pid, startUtc);
        public bool Kill(int pid, DateTime startUtc) => _inner.Kill(pid, startUtc);
        public bool Unblock(string imagePath) => _inner.Unblock(imagePath);
        public IReadOnlyList<string>? BlockedPaths() => _inner.BlockedPaths();
        public FileQuarantineOutcome QuarantineFile(string path, string sha256) => _inner.QuarantineFile(path, sha256);
        public NetworkQuarantineResult QuarantineNetwork(ProcessIdentity who) => _inner.QuarantineNetwork(who);
        public void Alert(EngineAlert alert) { lock (Alerts) Alerts.Add(alert); _inner.Alert(alert); }
        public SelfCheckResult SelfCheck(IReadOnlyCollection<string> runningQuarantined) => _inner.SelfCheck(runningQuarantined);
    }

    public class FabxEngineIntegrationTests
    {
        [Fact, Trait("Category", "RequiresAdmin")]
        public void Stealer_opening_a_decoy_is_frozen_before_it_reads()
        {
            Elevation.RequireAdmin();
            var profile = Profiles.NewProfile("José Núñez", @"AppData\Roaming\Exodus\exodus.wallet\seed.seco");
            var config = FabxConfig.SafeDefault(); config.LearningDays = 0;
            config.Decoys.Add(new DecoySpec { Path = @"{AppData}\Exodus\exodus.wallet\seed.seco", Label = "cartera Exodus" });
            var fake = new RecordingActions(new DefaultEngineActions(new History(TempFiles.NewDir("h"))));
            var options = new EngineOptions("FABX-Test-f-" + Guid.NewGuid().ToString("N"), "FABX-Test-p-" + Guid.NewGuid().ToString("N"), new[] { profile });
            var decoy = Path.Combine(profile.ProfileDir, @"AppData\Roaming\Exodus\exodus.wallet\seed.seco");
            var store = StoreWithDecoy(decoy);
            using var engine = new FabxEngine(config, store, fake, options);
            engine.Start(); Thread.Sleep(800);
            var result = TempFiles.NewPath();
            using var p = TestHelper.Start("open", decoy, result);
            try
            {
                Thread.Sleep(2500);
                Assert.Contains(fake.Frozen, pids => pids.Contains(p.Id));
                // Frozen because of the decoy, not because of another rule.
                Assert.Contains(fake.Alerts, a => a.Verdict == Verdict.Freeze && a.Who?.Pid == p.Id && string.Equals(a.Resource, decoy, StringComparison.OrdinalIgnoreCase));
                Assert.False(File.Exists(result));   // frozen inside the open: never read a byte
            }
            finally { ProcessFreezer.Resume(p.Id); p.Kill(); }
        }

        [Fact, Trait("Category", "RequiresAdmin")]   // an install upgraded from 0.2.0 starts with its old notices lifted
        public void Starting_lifts_the_notices_an_older_fabx_left()
        {
            Elevation.RequireAdmin();
            const string path = @"C:\Users\ana\Downloads\old.exe";
            using var engine = StartedEngine(FabxConfig.SafeDefault(), out var fake, seed: state =>
            {
                state.NetworkNotices.Add(new NetworkNotice { Id = "AA", ImagePath = path, Sha256 = "AA", SignatureState = "Unsigned", Enforced = true });
                state.QuarantinedNetwork.Add("AA");
            });
            Assert.Empty(engine.CurrentState.NetworkNotices);
            Assert.Empty(engine.CurrentState.QuarantinedNetwork);
            Assert.Contains(fake.Alerts, a => a.Reason.EndsWith("vuelve a tener internet: " + path));
        }

        [Fact, Trait("Category", "RequiresAdmin")]
        public void Stopped_etw_session_is_restarted_and_decoys_still_work()
        {
            Elevation.RequireAdmin();
            var profile = TestDecoys.Profile("José Núñez");
            var fileSession = "FABX-Test-" + Guid.NewGuid().ToString("N");
            using var engine = StartedEngine(TestDecoys.Config(TestDecoys.Exodus), out var fake, profile, fileSession);   // Start plants the decoy
            Microsoft.Diagnostics.Tracing.Session.TraceEventSession.GetActiveSession(fileSession)!.Stop();
            Thread.Sleep(500);
            engine.SelfCheck();
            Assert.Contains(fake.Alerts, a => a.Reason.Contains("reiniciado el vigilante de archivos"));
            Thread.Sleep(800);
            var decoy = Path.Combine(profile.ProfileDir, @"AppData\Roaming\Exodus\exodus.wallet\seed.seco");
            var result = TempFiles.NewPath();
            using var p = TestHelper.Start("open", decoy, result);
            try
            {
                Thread.Sleep(2500);
                Assert.False(File.Exists(result));
                Assert.Contains(fake.Frozen, f => f.Contains(p.Id));
            }
            finally { ProcessFreezer.Resume(p.Id); p.Kill(); }
        }

        [Fact, Trait("Category", "RequiresAdmin")]
        public void Real_file_reader_is_frozen_before_reading_while_its_app_is_closed()
        {
            Elevation.RequireAdmin();
            var real = TempFiles.NewFile(@"José Núñez\Login Data");
            var config = GuardedConfig(real, ownerExe: "fabx-dueño-ausente.exe");   // absolute path, no tokens
            using var engine = StartedEngine(config, out var fake, Profiles.NewProfile("ana"));
            var result = TempFiles.NewPath();
            using var p = TestHelper.Start("open", real, result);
            try
            {
                Thread.Sleep(2500);
                Assert.False(File.Exists(result));
                Assert.Contains(fake.Frozen, f => f.Contains(p.Id));
            }
            finally { ProcessFreezer.Resume(p.Id); p.Kill(); }
        }

        [Fact, Trait("Category", "RequiresAdmin")]
        public void Real_file_is_not_held_while_its_app_runs()
        {
            Elevation.RequireAdmin();
            var real = TempFiles.NewFile("Cookies");
            using var owner = TestHelper.Start("wait");   // the "owner" (by name) is open
            var config = GuardedConfig(real, ownerExe: "FABX.TestHelper.exe");
            using var engine = StartedEngine(config, out _, Profiles.NewProfile("ana"));
            var result = TempFiles.NewPath();
            using var p = TestHelper.Start("open", real, result);
            try
            {
                Assert.True(SpinWait.SpinUntil(() => File.Exists(result), 2000));
                Assert.True(SpinWait.SpinUntil(() => TempFiles.ReadAllLinesShared(result).Length == 2, 1000));
                Assert.NotEqual("-1", TempFiles.ReadAllLinesShared(result)[1]);
            }
            finally { ProcessFreezer.Resume(p.Id); if (!p.HasExited) p.Kill(); owner.Kill(); }
        }

        [Fact, Trait("Category", "RequiresAdmin")] // review M2
        public void A_program_named_like_the_app_but_not_signed_by_it_does_not_free_the_files()
        {
            Elevation.RequireAdmin();
            var real = TempFiles.NewFile(@"José Núñez\Login Data");
            var impostorName = "fabx-impostor-" + Guid.NewGuid().ToString("N") + ".exe";
            var config = GuardedConfig(real, ownerExe: impostorName);   // the real app is signed by "Nadie"
            using var engine = StartedEngine(config, out var fake, Profiles.NewProfile("ana"));
            using var impostor = RealFileGuardsTests.StartCopy(impostorName);   // unsigned: not the app
            var result = TempFiles.NewPath();
            Process? p = null;
            try
            {
                Thread.Sleep(2000);   // seen starting (the files are let go at once), then identified
                p = TestHelper.Start("open", real, result);
                Thread.Sleep(2500);
                Assert.False(File.Exists(result));
                Assert.Contains(fake.Frozen, f => f.Contains(p.Id));
            }
            finally
            {
                if (p is not null) { ProcessFreezer.Resume(p.Id); if (!p.HasExited) p.Kill(); p.Dispose(); }
                impostor.Kill();
            }
        }

        /// <summary><see cref="FabxConfig.SafeDefault"/> guarding one file by absolute path, owned by a program nobody signs.</summary>
        internal static FabxConfig GuardedConfig(string path, string ownerExe)
        {
            var config = FabxConfig.SafeDefault();
            config.GuardedFiles.Add(new GuardedFileSpec { Path = path, Label = "archivo real de prueba", Owners = { new OwnerSpec { ExeName = ownerExe, Signer = "Nadie" } } });
            return config;
        }

        [Fact, Trait("Category", "RequiresAdmin")] // review (minor): one watcher failing must not take layer 3 down with it
        public void A_watcher_that_cannot_start_does_not_stop_the_others()
        {
            Elevation.RequireAdmin();
            var fake = new RecordingActions(new DefaultEngineActions(new History(TempFiles.NewDir("h"))));
            var badFileSession = "FABX-Test-" + new string('x', 1100);   // longer than ETW allows
            var options = new EngineOptions(badFileSession, "FABX-Test-p-" + Guid.NewGuid().ToString("N"), Array.Empty<UserProfile>());
            using var engine = new FabxEngine(FabxConfig.SafeDefault(), new StateStore(TempFiles.NewDir("s")), fake, options);
            engine.Start();
            Assert.Contains(fake.Alerts, a => a.Verdict == Verdict.AlertOnly && a.Reason.Contains("archivos"));
        }

        /// <summary>A state store whose inventory says FABX created this decoy (as Plan 3 will record it).</summary>
        internal static StateStore StoreWithDecoy(string decoy, string? directory = null)
        {
            var store = new StateStore(directory ?? TempFiles.NewDir("s"));
            var state = store.Load();
            state.Inventory.Add(new CreatedItem { Path = decoy, Sha256 = ProcessIdentity.Sha256Of(decoy), CreatedUtc = DateTime.UtcNow });
            store.Save(state);
            return store;
        }

        /// <summary>A started engine that freezes only this test's helper. <paramref name="seed"/> prepares the saved state before it starts.</summary>
        internal static FabxEngine StartedEngine(FabxConfig config, out RecordingActions fake, UserProfile? profile = null, string? fileSession = null, Action<FabxState>? seed = null)
        {
            var store = new StateStore(TempFiles.NewDir("s"));
            var state = store.Load();
            seed?.Invoke(state);
            store.Save(state);
            fake = new RecordingActions(new DefaultEngineActions(new History(TempFiles.NewDir("h"))));
            var options = new EngineOptions(fileSession ?? "FABX-Test-f-" + Guid.NewGuid().ToString("N"), "FABX-Test-p-" + Guid.NewGuid().ToString("N"),
                profile is null ? Array.Empty<UserProfile>() : new[] { profile });
            var engine = new FabxEngine(config, store, fake, options);
            engine.Start();
            Thread.Sleep(800);
            return engine;
        }
    }
}
