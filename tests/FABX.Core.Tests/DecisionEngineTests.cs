using System;
using Fabx.Core.Config;
using Fabx.Core.Engine;
using Fabx.Core.Identity;
using Fabx.Core.State;
using Xunit;

namespace Fabx.Core.Tests
{
    public class DecisionEngineTests
    {
        private const int OwnPid = 999;
        private const string P = @"C:\cebos\seed.seco";
        private static readonly DateTime Now = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

        private static readonly GuardedFileSpec ChromeSpec = new GuardedFileSpec
        {
            Path = @"C:\Users\ana\AppData\Local\Google\Chrome\User Data\Default\Login Data",
            Label = "contraseñas de Chrome",
            Owners = { new OwnerSpec { Signer = "Google LLC", ExeName = "chrome.exe" } },
        };

        [Fact] public void Own_process_is_ignored() => Assert.Equal(Verdict.Ignore, Engine().Decide(Decoy(pid: OwnPid), Unsigned("fabx.exe", pid: OwnPid), NotLearning(), Now, false).Verdict);
        [Fact] public void Critical_windows_process_is_never_frozen_only_alerted() => Assert.Equal(Verdict.AlertOnly, Engine().Decide(Decoy(), Ms("csrss.exe"), NotLearning(), Now, false).Verdict);
        [Fact] public void Critical_windows_process_starting_is_ignored() => Assert.Equal(Verdict.Ignore, Engine().Decide(Started(), Ms("svchost.exe"), NotLearning(), Now, false).Verdict);
        [Fact] public void Defender_reading_a_decoy_is_only_logged() => Assert.Equal(Verdict.LogOnly, Engine().Decide(Decoy(), Signed("MsMpEng.exe", "Microsoft Windows Publisher"), NotLearning(), Now, false).Verdict);
        [Fact]
        public void Browser_started_with_remote_debugging_is_frozen_with_its_parent()
        {
            var d = Engine().Decide(BrowserStart("chrome.exe --remote-debugging-port=9222", Signed("Code.exe", "Microsoft Corporation")), Signed("chrome.exe", "Google LLC"), NotLearning(), Now, false);
            Assert.Equal(Verdict.Freeze, d.Verdict);
            Assert.True(d.IncludeParent);
            Assert.Contains("robar cookies", d.Reason);
        }

        [Fact] public void During_learning_an_odd_browser_launch_only_alerts() =>
            Assert.Equal(Verdict.AlertOnly, Engine().Decide(BrowserStart("chrome.exe --headless", null), Signed("chrome.exe", "Google LLC"), Learning(), Now, false).Verdict);

        [Fact]
        public void Approved_parent_may_debug_the_browser()
        {
            var parent = Signed("Code.exe", "Microsoft Corporation");
            Assert.Equal(Verdict.LogOnly, Engine().Decide(BrowserStart("chrome.exe --remote-debugging-port=9222", parent), Signed("chrome.exe", "Google LLC"),
                WithApproval(ApprovalKind.Resource, parent, DecisionEngine.BrowserDebuggingResource), Now, false).Verdict);
        }

        [Fact]
        public void Odd_browser_launch_by_a_program_without_internet_is_frozen_even_while_learning()
        {
            var d = Engine().Decide(BrowserStart("chrome.exe --headless", Unsigned(@"C:\Users\ana\Downloads\x.exe")), Signed("chrome.exe", "Google LLC"), Learning(), Now, parentQuarantined: true);
            Assert.Equal(Verdict.Freeze, d.Verdict);
            Assert.True(d.IncludeParent);
        }

        [Fact]
        public void Browser_opened_by_a_program_without_internet_is_frozen()
        {
            var d = Engine().Decide(BrowserStart("chrome.exe https://example.com", null), Signed("chrome.exe", "Google LLC"), Learning(), Now, parentQuarantined: true);
            Assert.Equal(Verdict.Freeze, d.Verdict);
            Assert.False(d.IncludeParent);
            Assert.Equal("un programa sin internet abrió el navegador", d.Reason);
        }

        [Fact] public void Normal_browser_start_is_ignored() =>
            Assert.Equal(Verdict.Ignore, Engine().Decide(BrowserStart("chrome.exe https://example.com", null), Signed("chrome.exe", "Google LLC"), NotLearning(), Now, false).Verdict);

        [Fact]
        public void Decoy_owner_is_logged_and_the_decoy_retired()
        {
            var d = Engine().Decide(DecoyWithOwner("Exodus.exe", "Exodus Movement, Inc."), Signed("Exodus.exe", "Exodus Movement, Inc."), NotLearning(), Now, false);
            Assert.Equal(Verdict.LogOnly, d.Verdict);
            Assert.True(d.RetireDecoy);
        }

        [Fact] public void Unsigned_copy_of_the_decoy_owner_is_frozen() =>
            Assert.Equal(Verdict.Freeze, Engine().Decide(DecoyWithOwner("Exodus.exe", "Exodus Movement, Inc."), Unsigned("Exodus.exe"), NotLearning(), Now, false).Verdict);

        [Fact] public void Unknown_process_opening_a_decoy_is_frozen() => Assert.Equal(Verdict.Freeze, Engine().Decide(Decoy(), Unsigned("Hack Launcher.exe"), NotLearning(), Now, false).Verdict);
        [Fact] public void Signed_unknown_app_opening_a_decoy_is_frozen_too() => Assert.Equal(Verdict.Freeze, Engine().Decide(Decoy(), Signed("cmd.exe", "Microsoft Windows"), NotLearning(), Now, false).Verdict);
        [Fact] public void During_learning_decoys_only_alert() => Assert.Equal(Verdict.AlertOnly, Engine().Decide(Decoy(), Unsigned("x.exe"), Learning(), Now, false).Verdict);
        [Fact] public void Approved_decoy_reader_is_logged() => Assert.Equal(Verdict.LogOnly, Engine().Decide(Decoy(path: P), Signed("backup.exe", "Acme"), WithApproval(ApprovalKind.Resource, Signed("backup.exe", "Acme"), P), Now, false).Verdict);
        [Fact] public void Owner_reading_its_own_file_is_ignored() => Assert.Equal(Verdict.Ignore, Engine().Decide(ChromeLoginData(), Signed("chrome.exe", "Google LLC"), NotLearning(), Now, false).Verdict);
        [Fact] public void Powershell_copying_browser_passwords_is_frozen() => Assert.Equal(Verdict.Freeze, Engine().Decide(ChromeLoginData(), Signed("powershell.exe", "Microsoft Windows"), NotLearning(), Now, false).Verdict);
        [Fact] public void Fake_chrome_with_invalid_signature_is_not_an_owner() => Assert.Equal(Verdict.Freeze, Engine().Decide(ChromeLoginData(), Invalid("chrome.exe", "Google LLC"), NotLearning(), Now, false).Verdict);
        [Fact] public void Approved_reader_of_a_guarded_file_is_logged() => Assert.Equal(Verdict.LogOnly, Engine().Decide(ChromeLoginData(), Signed("backup.exe", "Acme"), WithApproval(ApprovalKind.Resource, Signed("backup.exe", "Acme"), ChromeSpec.Path), Now, false).Verdict);
        [Fact] public void During_learning_guarded_files_only_alert() => Assert.Equal(Verdict.AlertOnly, Engine().Decide(ChromeLoginData(), Unsigned("x.exe"), Learning(), Now, false).Verdict);
        [Fact] public void Signed_new_process_is_ignored() => Assert.Equal(Verdict.Ignore, Engine().Decide(Started(), Signed("RobloxPlayerBeta.exe", "Roblox Corporation"), NotLearning(), Now, false).Verdict);
        [Fact] public void Unsigned_new_program_in_downloads_loses_internet() => Assert.Equal(Verdict.QuarantineNetwork, Engine().Decide(Started(), Unsigned(@"C:\Users\ana\Downloads\Hack Launcher.exe"), NotLearning(), Now, false).Verdict);
        [Fact] public void Quarantine_applies_during_learning_too() => Assert.Equal(Verdict.QuarantineNetwork, Engine().Decide(Started(), Unsigned(@"C:\Users\ana\Downloads\a.exe"), Learning(), Now, false).Verdict);
        [Fact] public void Approved_unsigned_program_keeps_internet() => Assert.Equal(Verdict.Ignore, Engine().Decide(Started(), Unsigned(@"C:\Users\ana\a.exe", sha: "AA"), WithApproval(ApprovalKind.Network, Unsigned(@"C:\Users\ana\a.exe", sha: "AA"), null), Now, false).Verdict);
        [Fact] public void Unsigned_program_in_program_files_is_left_alone() => Assert.Equal(Verdict.Ignore, Engine().Decide(Started(), Unsigned(@"C:\Program Files\Old\old.exe"), NotLearning(), Now, false).Verdict);
        [Fact] public void Unsigned_elevated_program_is_frozen_with_admin_warning() => Assert.Equal(Verdict.FreezeAndWarnAdmin, Engine().Decide(Started(), Unsigned(@"C:\Users\ana\Downloads\x.exe", elevated: true), NotLearning(), Now, false).Verdict);
        [Fact] public void Approved_elevated_unsigned_program_falls_back_to_network_rule() => Assert.Equal(Verdict.QuarantineNetwork, Engine().Decide(Started(), Unsigned(@"C:\Users\ana\Downloads\x.exe", elevated: true), WithApproval(ApprovalKind.AdminRun, Unsigned(@"C:\Users\ana\Downloads\x.exe"), null), Now, false).Verdict);
        [Fact] public void Script_host_started_by_quarantined_program_is_frozen() => Assert.Equal(Verdict.Freeze, Engine().Decide(Started(), Signed("powershell.exe", "Microsoft Windows", @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe"), NotLearning(), Now, parentQuarantined: true).Verdict);
        [Fact] public void Process_without_a_readable_path_is_only_logged_when_it_starts() => Assert.Equal(Verdict.LogOnly, Engine().Decide(Started(), Unsigned("") with { ImagePath = "" }, NotLearning(), Now, false).Verdict);

        // Review: spec 5.5, when learning ends FABX only proposes turning freezing on.
        [Fact] public void After_learning_freezing_waits_until_the_user_turns_it_on() => Assert.Equal(Verdict.AlertOnly, Engine().Decide(Decoy(), Unsigned("x.exe"), new FabxState { InstalledUtc = Now.AddDays(-10) }, Now, false).Verdict);
        [Fact] public void Layer_three_freezes_even_before_freezing_is_turned_on() => Assert.Equal(Verdict.FreezeAndWarnAdmin, Engine().Decide(Started(), Unsigned(@"C:\Users\ana\Downloads\x.exe", elevated: true), new FabxState { InstalledUtc = Now.AddDays(-10) }, Now, false).Verdict);

        // Review: a Windows binary whose catalog signature could not be checked (CryptSvc not ready at boot) must not be frozen.
        [Fact] public void Windows_program_with_unverifiable_signature_starting_elevated_is_only_alerted() => Assert.Equal(Verdict.AlertOnly, Engine().Decide(Started(), Unsigned(@"C:\Windows\System32\spoolsv.exe", elevated: true), NotLearning(), Now, false).Verdict);
        [Fact] public void Svchost_with_unverifiable_signature_is_never_frozen() => Assert.Equal(Verdict.AlertOnly, Engine().Decide(Decoy(), Unsigned(@"C:\Windows\System32\svchost.exe"), NotLearning(), Now, false).Verdict);
        [Fact] public void Fake_svchost_outside_windows_is_frozen() => Assert.Equal(Verdict.Freeze, Engine().Decide(Decoy(), Unsigned(@"C:\Users\ana\Downloads\svchost.exe"), NotLearning(), Now, false).Verdict);

        // Review (minor): System (remote access over SMB shows up as PID 4) and processes without a readable path
        // cannot be frozen: say so instead of logging a failed freeze.
        [Fact] public void System_process_reading_a_decoy_is_alerted_not_frozen() => Assert.Equal(Verdict.AlertOnly, Engine().Decide(Decoy(pid: 4), new ProcessIdentity(4, 0, "", "", SignatureInfo.Unsigned, Now.AddDays(-1)), NotLearning(), Now, false).Verdict);
        [Fact] public void Process_without_readable_path_reading_a_decoy_is_alerted_not_frozen() => Assert.Equal(Verdict.AlertOnly, Engine().Decide(Decoy(), Unsigned("x.exe") with { ImagePath = "" }, NotLearning(), Now, false).Verdict);

        [Fact]
        public void Reason_names_what_was_opened()
        {
            var d = Engine().Decide(Decoy(), Unsigned("Hack Launcher.exe"), NotLearning(), Now, false);
            Assert.Contains("cartera Exodus", d.Reason);
            Assert.Contains("contraseñas de Chrome", Engine().Decide(ChromeLoginData(), Unsigned("x.exe"), NotLearning(), Now, false).Reason);
        }

        [Fact]
        public void Learning_lasts_learning_days()
        {
            var s = new FabxState { InstalledUtc = Now.AddDays(-2.9) };
            Assert.True(DecisionEngine.InLearning(s, new FabxConfig { LearningDays = 3 }, Now));
            s.InstalledUtc = Now.AddDays(-3.1);
            Assert.False(DecisionEngine.InLearning(s, new FabxConfig { LearningDays = 3 }, Now));
            Assert.False(DecisionEngine.InLearning(new FabxState { InstalledUtc = Now }, new FabxConfig { LearningDays = 0 }, Now));
        }

        private const string OwnHelper = @"C:\Program Files\FABX\FABX.Approve.exe";

        [Fact]
        public void An_own_program_starting_elevated_and_unsigned_is_ignored()
        {
            var d = Engine(isOwn: p => p == OwnHelper).Decide(Started(), Unsigned(OwnHelper, elevated: true), NotLearning(), Now, false);
            Assert.Equal(Verdict.Ignore, d.Verdict);
            Assert.Equal("programa de FABX", d.Reason);
        }

        [Fact]
        public void The_same_start_when_the_program_is_not_own_is_frozen_and_warned()
        {
            var d = Engine(isOwn: _ => false).Decide(Started(), Unsigned(OwnHelper, elevated: true), NotLearning(), Now, false);
            Assert.Equal(Verdict.FreezeAndWarnAdmin, d.Verdict);
        }

        [Fact]
        public void A_predicate_that_throws_counts_as_not_own()
        {
            var d = Engine(isOwn: _ => throw new InvalidOperationException("bad folder")).Decide(Started(), Unsigned(OwnHelper, elevated: true), NotLearning(), Now, false);
            Assert.Equal(Verdict.FreezeAndWarnAdmin, d.Verdict);
        }

        [Fact]
        public void An_own_program_opening_a_decoy_is_still_frozen()
        {
            var d = Engine(isOwn: _ => true).Decide(Decoy(), Unsigned(OwnHelper, elevated: true), NotLearning(), Now, false);
            Assert.Equal(Verdict.Freeze, d.Verdict);
        }

        // ---- helpers -----------------------------------------------------------------------

        private static DecisionEngine Engine(Func<string, bool>? isOwn = null)
        {
            var config = FabxConfig.SafeDefault();
            config.LogOnly.Add(new ProcessMatch { ExeName = "MsMpEng.exe", Signer = "Microsoft Windows Publisher" });
            config.GuardedFiles.Add(ChromeSpec);
            return new DecisionEngine(config, OwnPid, isOwn);
        }

        private static DecoyOpened Decoy(int pid = 100, string path = P) => new DecoyOpened(pid, Now, path, "cartera Exodus");
        private static DecoyOpened DecoyWithOwner(string exe, string signer) =>
            new DecoyOpened(100, Now, P, "cartera Exodus", new DecoySpec { Path = P, Label = "cartera Exodus", Owners = { new OwnerSpec { ExeName = exe, Signer = signer } } });
        private static GuardedFileOpened ChromeLoginData() => new GuardedFileOpened(100, Now, ChromeSpec.Path, ChromeSpec);
        private static ProcessStarted Started() => new ProcessStarted(100, Now, 1);
        private static ProcessStarted BrowserStart(string commandLine, ProcessIdentity? parent) => new ProcessStarted(100, Now, 1, commandLine, parent);

        private static ProcessIdentity Unsigned(string nameOrPath, int pid = 100, string sha = "AA", bool elevated = false) =>
            new ProcessIdentity(pid, 1, nameOrPath.IndexOf('\\') >= 0 ? nameOrPath : @"C:\Users\ana\Downloads\" + nameOrPath, sha, SignatureInfo.Unsigned, Now.AddSeconds(-1), elevated);

        private static ProcessIdentity Signed(string name, string signer, string? path = null) =>
            new ProcessIdentity(100, 1, path ?? @"C:\Program Files\App\" + name, "BB", new SignatureInfo(SignatureState.Valid, signer), Now.AddSeconds(-1));

        private static ProcessIdentity Invalid(string name, string signer) =>
            new ProcessIdentity(100, 1, @"C:\Users\ana\Downloads\" + name, "CC", new SignatureInfo(SignatureState.Invalid, signer), Now.AddSeconds(-1));

        private static ProcessIdentity Ms(string name) => Signed(name, "Microsoft Windows", @"C:\Windows\System32\" + name);

        private static FabxState Learning() => new FabxState { InstalledUtc = Now.AddDays(-1) };
        private static FabxState NotLearning() => new FabxState { InstalledUtc = Now.AddDays(-10), FreezingEnabled = true };

        private static FabxState WithApproval(ApprovalKind kind, ProcessIdentity who, string? resource)
        {
            var s = NotLearning();
            s.Approvals.Add(Approvals.For(kind, who, resource));
            return s;
        }
    }
}
