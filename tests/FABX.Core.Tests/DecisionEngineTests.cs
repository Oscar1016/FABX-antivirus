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

        [Fact] public void Own_process_is_ignored() => Assert.Equal(Verdict.Ignore, Engine().Decide(Decoy(pid: OwnPid), Unsigned("fabx.exe", pid: OwnPid), Fresh(), Now, false).Verdict);
        [Fact] public void Critical_windows_process_is_never_frozen_only_alerted() => Assert.Equal(Verdict.AlertOnly, Engine().Decide(Decoy(), Ms("csrss.exe"), Fresh(), Now, false).Verdict);
        [Fact] public void Critical_windows_process_starting_is_ignored() => Assert.Equal(Verdict.Ignore, Engine().Decide(Started(), Ms("svchost.exe"), Fresh(), Now, false).Verdict);
        [Fact] public void Defender_reading_a_decoy_is_only_logged() => Assert.Equal(Verdict.LogOnly, Engine().Decide(Decoy(), Signed("MsMpEng.exe", "Microsoft Windows Publisher"), Fresh(), Now, false).Verdict);

        // ---- decoys and guarded files: from the first day ----

        [Fact] public void Unsigned_program_opening_a_decoy_is_frozen_on_day_one() => Assert.Equal(Verdict.Freeze, Engine().Decide(Decoy(), Unsigned("Hack Launcher.exe"), Fresh(), Now, false).Verdict);
        [Fact] public void Unsigned_program_reading_a_guarded_file_is_frozen_on_day_one() => Assert.Equal(Verdict.Freeze, Engine().Decide(ChromeLoginData(), Unsigned("x.exe"), Fresh(), Now, false).Verdict);

        [Fact]
        public void Freezing_does_not_depend_on_the_saved_switch_or_the_install_date()
        {
            var state = new FabxState { InstalledUtc = Now, FreezingEnabled = false };
            Assert.Equal(Verdict.Freeze, Engine().Decide(Decoy(), Unsigned("x.exe"), state, Now, false).Verdict);
            Assert.Equal(Verdict.Freeze, Engine().Decide(ChromeLoginData(), Unsigned("x.exe"), state, Now, false).Verdict);
        }

        [Fact] public void Invalid_signature_counts_as_unsigned() => Assert.Equal(Verdict.Freeze, Engine().Decide(Decoy(), Invalid("backup.exe", "Acme"), Fresh(), Now, false).Verdict);

        [Fact]
        public void Signed_program_that_is_not_a_script_host_opening_a_decoy_only_alerts()
        {
            var d = Engine().Decide(Decoy(), Signed("backup.exe", "Acme Corp"), Fresh(), Now, false);
            Assert.Equal(Verdict.AlertOnly, d.Verdict);
            Assert.True(d.SignedProgram);
            Assert.Contains("un programa firmado (Acme Corp) abrió un cebo", d.Reason);
            Assert.Contains("no se congela", d.Reason);
        }

        [Fact]
        public void Signed_program_that_is_not_a_script_host_reading_a_guarded_file_only_alerts()
        {
            var d = Engine().Decide(ChromeLoginData(), Signed("backup.exe", "Acme Corp"), Fresh(), Now, false);
            Assert.Equal(Verdict.AlertOnly, d.Verdict);
            Assert.True(d.SignedProgram);
            Assert.Contains("un programa firmado (Acme Corp) leyó contraseñas de Chrome", d.Reason);
        }

        [Theory]
        [InlineData("powershell.exe")]
        [InlineData("cmd.exe")]
        [InlineData("python.exe")]
        [InlineData("node.exe")]
        [InlineData("robocopy.exe")]
        [InlineData("xcopy.exe")]
        [InlineData("tar.exe")]
        [InlineData("esentutl.exe")]
        [InlineData("AutoIt3_x64.exe")]
        public void Signed_script_hosts_are_frozen_when_they_touch_a_secret(string exe)
        {
            var host = Signed(exe, "Microsoft Windows", @"C:\Windows\System32\" + exe);
            Assert.Equal(Verdict.Freeze, Engine().Decide(Decoy(), host, Fresh(), Now, false).Verdict);
            Assert.Equal(Verdict.Freeze, Engine().Decide(ChromeLoginData(), host, Fresh(), Now, false).Verdict);
        }

        [Fact] public void Approved_decoy_reader_is_logged() => Assert.Equal(Verdict.LogOnly, Engine().Decide(Decoy(path: P), Signed("backup.exe", "Acme"), WithApproval(ApprovalKind.Resource, Signed("backup.exe", "Acme"), P), Now, false).Verdict);
        [Fact] public void Approved_unsigned_decoy_reader_is_logged() => Assert.Equal(Verdict.LogOnly, Engine().Decide(Decoy(path: P), Unsigned("x.exe"), WithApproval(ApprovalKind.Resource, Unsigned("x.exe"), P), Now, false).Verdict);
        [Fact] public void Approved_reader_of_a_guarded_file_is_logged() => Assert.Equal(Verdict.LogOnly, Engine().Decide(ChromeLoginData(), Signed("backup.exe", "Acme"), WithApproval(ApprovalKind.Resource, Signed("backup.exe", "Acme"), ChromeSpec.Path), Now, false).Verdict);
        [Fact] public void Owner_reading_its_own_file_is_ignored() => Assert.Equal(Verdict.Ignore, Engine().Decide(ChromeLoginData(), Signed("chrome.exe", "Google LLC"), Fresh(), Now, false).Verdict);
        [Fact] public void Fake_chrome_with_invalid_signature_is_not_an_owner() => Assert.Equal(Verdict.Freeze, Engine().Decide(ChromeLoginData(), Invalid("chrome.exe", "Google LLC"), Fresh(), Now, false).Verdict);

        [Fact]
        public void Decoy_owner_is_logged_and_the_decoy_retired()
        {
            var d = Engine().Decide(DecoyWithOwner("Exodus.exe", "Exodus Movement, Inc."), Signed("Exodus.exe", "Exodus Movement, Inc."), Fresh(), Now, false);
            Assert.Equal(Verdict.LogOnly, d.Verdict);
            Assert.True(d.RetireDecoy);
        }

        [Fact] public void Unsigned_copy_of_the_decoy_owner_is_frozen() =>
            Assert.Equal(Verdict.Freeze, Engine().Decide(DecoyWithOwner("Exodus.exe", "Exodus Movement, Inc."), Unsigned("Exodus.exe"), Fresh(), Now, false).Verdict);

        // ---- browsers driven for their cookies ----

        [Fact]
        public void Browser_debug_launch_by_an_unsigned_parent_is_frozen_with_it()
        {
            var d = Engine().Decide(BrowserStart("chrome.exe --remote-debugging-port=9222", Unsigned(@"C:\Users\ana\Downloads\steal.exe")), Signed("chrome.exe", "Google LLC"), Fresh(), Now, false);
            Assert.Equal(Verdict.Freeze, d.Verdict);
            Assert.True(d.IncludeParent);
            Assert.Contains("robar cookies", d.Reason);
        }

        [Fact]
        public void Browser_debug_launch_by_a_signed_script_host_is_frozen_with_it()
        {
            var parent = Signed("powershell.exe", "Microsoft Windows", @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe");
            var d = Engine().Decide(BrowserStart("chrome.exe --headless", parent), Signed("chrome.exe", "Google LLC"), Fresh(), Now, false);
            Assert.Equal(Verdict.Freeze, d.Verdict);
            Assert.True(d.IncludeParent);
        }

        [Fact]
        public void Browser_debug_launch_by_a_signed_program_only_alerts()
        {
            var d = Engine().Decide(BrowserStart("chrome.exe --remote-debugging-port=9222", Signed("Code.exe", "Microsoft Corporation")), Signed("chrome.exe", "Google LLC"), Fresh(), Now, false);
            Assert.Equal(Verdict.AlertOnly, d.Verdict);
            Assert.True(d.SignedProgram);
            Assert.False(d.IncludeParent);
            Assert.Contains("lo lanzó un programa firmado: no se congela", d.Reason);
        }

        [Fact]
        public void Browser_debug_launch_with_no_identifiable_parent_is_frozen()
        {
            var d = Engine().Decide(BrowserStart("chrome.exe --headless", null), Signed("chrome.exe", "Google LLC"), Fresh(), Now, false);
            Assert.Equal(Verdict.Freeze, d.Verdict);
            Assert.True(d.IncludeParent);
        }

        [Fact]
        public void Approved_parent_may_debug_the_browser()
        {
            var parent = Signed("Code.exe", "Microsoft Corporation");
            Assert.Equal(Verdict.LogOnly, Engine().Decide(BrowserStart("chrome.exe --remote-debugging-port=9222", parent), Signed("chrome.exe", "Google LLC"),
                WithApproval(ApprovalKind.Resource, parent, DecisionEngine.BrowserDebuggingResource), Now, false).Verdict);
        }

        [Fact]
        public void Odd_browser_launch_by_a_program_without_internet_is_frozen_even_if_the_parent_is_signed()
        {
            var d = Engine().Decide(BrowserStart("chrome.exe --headless", Signed("Code.exe", "Microsoft Corporation")), Signed("chrome.exe", "Google LLC"), Fresh(), Now, parentQuarantined: true);
            Assert.Equal(Verdict.Freeze, d.Verdict);
            Assert.True(d.IncludeParent);
        }

        [Fact]
        public void Browser_opened_by_a_program_without_internet_is_frozen()
        {
            var d = Engine().Decide(BrowserStart("chrome.exe https://example.com", null), Signed("chrome.exe", "Google LLC"), Fresh(), Now, parentQuarantined: true);
            Assert.Equal(Verdict.Freeze, d.Verdict);
            Assert.False(d.IncludeParent);
            Assert.Equal("un programa sin internet abrió el navegador", d.Reason);
        }

        [Fact] public void Script_host_started_by_a_program_without_internet_is_frozen() => Assert.Equal(Verdict.Freeze, Engine().Decide(Started(), Signed("powershell.exe", "Microsoft Windows", @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe"), Fresh(), Now, parentQuarantined: true).Verdict);
        [Fact] public void Normal_browser_start_is_ignored() =>
            Assert.Equal(Verdict.Ignore, Engine().Decide(BrowserStart("chrome.exe https://example.com", null), Signed("chrome.exe", "Google LLC"), Fresh(), Now, false).Verdict);

        // ---- starting programs never gets in the way ----

        [Fact] public void Signed_new_process_is_ignored() => Assert.Equal(Verdict.Ignore, Engine().Decide(Started(), Signed("RobloxPlayerBeta.exe", "Roblox Corporation"), Fresh(), Now, false).Verdict);
        [Fact] public void Unsigned_new_program_in_downloads_is_ignored_not_cut_off() => Assert.Equal(Verdict.Ignore, Engine().Decide(Started(), Unsigned(@"C:\Users\ana\Downloads\Hack Launcher.exe"), Fresh(), Now, false).Verdict);
        [Fact] public void Unsigned_new_program_in_temp_is_ignored() => Assert.Equal(Verdict.Ignore, Engine().Decide(Started(), Unsigned(@"C:\Users\ana\AppData\Local\Temp\is-ABCDE.tmp\Setup.tmp"), Fresh(), Now, false).Verdict);
        [Fact] public void Unsigned_program_in_program_files_is_left_alone() => Assert.Equal(Verdict.Ignore, Engine().Decide(Started(), Unsigned(@"C:\Program Files\Old\old.exe"), Fresh(), Now, false).Verdict);

        [Fact]
        public void Unsigned_elevated_program_is_only_logged()
        {
            var d = Engine().Decide(Started(), Unsigned(@"C:\Users\ana\Downloads\x.exe", elevated: true), Fresh(), Now, false);
            Assert.Equal(Verdict.LogOnly, d.Verdict);
            Assert.Contains("sin firma como administrador", d.Reason);
        }

        [Fact] public void Process_without_a_readable_path_is_only_logged_when_it_starts() => Assert.Equal(Verdict.LogOnly, Engine().Decide(Started(), Unsigned("") with { ImagePath = "" }, Fresh(), Now, false).Verdict);

        // A Windows binary whose catalog signature could not be checked (CryptSvc not ready at boot) must not be frozen.
        [Fact] public void Windows_program_with_unverifiable_signature_starting_elevated_is_ignored() => Assert.Equal(Verdict.Ignore, Engine().Decide(Started(), Unsigned(@"C:\Windows\System32\svchost.exe", elevated: true), Fresh(), Now, false).Verdict);
        [Fact] public void Svchost_with_unverifiable_signature_is_never_frozen() => Assert.Equal(Verdict.AlertOnly, Engine().Decide(Decoy(), Unsigned(@"C:\Windows\System32\svchost.exe"), Fresh(), Now, false).Verdict);
        [Fact] public void Fake_svchost_outside_windows_is_frozen() => Assert.Equal(Verdict.Freeze, Engine().Decide(Decoy(), Unsigned(@"C:\Users\ana\Downloads\svchost.exe"), Fresh(), Now, false).Verdict);

        // System (remote access over SMB shows up as PID 4) and processes without a readable path
        // cannot be frozen: say so instead of logging a failed freeze.
        [Fact] public void System_process_reading_a_decoy_is_alerted_not_frozen() => Assert.Equal(Verdict.AlertOnly, Engine().Decide(Decoy(pid: 4), new ProcessIdentity(4, 0, "", "", SignatureInfo.Unsigned, Now.AddDays(-1)), Fresh(), Now, false).Verdict);
        [Fact] public void Process_without_readable_path_reading_a_decoy_is_alerted_not_frozen() => Assert.Equal(Verdict.AlertOnly, Engine().Decide(Decoy(), Unsigned("x.exe") with { ImagePath = "" }, Fresh(), Now, false).Verdict);

        [Fact]
        public void Reason_names_what_was_opened()
        {
            var d = Engine().Decide(Decoy(), Unsigned("Hack Launcher.exe"), Fresh(), Now, false);
            Assert.Contains("cartera Exodus", d.Reason);
            Assert.Contains("contraseñas de Chrome", Engine().Decide(ChromeLoginData(), Unsigned("x.exe"), Fresh(), Now, false).Reason);
        }

        private const string OwnHelper = @"C:\Program Files\FABX\FABX.Approve.exe";

        [Fact]
        public void An_own_program_starting_elevated_and_unsigned_is_ignored()
        {
            var d = Engine(isOwn: p => p == OwnHelper).Decide(Started(), Unsigned(OwnHelper, elevated: true), Fresh(), Now, false);
            Assert.Equal(Verdict.Ignore, d.Verdict);
            Assert.Equal("programa de FABX", d.Reason);
        }

        [Fact]
        public void The_same_start_when_the_program_is_not_own_is_only_logged()
        {
            var d = Engine(isOwn: _ => false).Decide(Started(), Unsigned(OwnHelper, elevated: true), Fresh(), Now, false);
            Assert.Equal(Verdict.LogOnly, d.Verdict);
        }

        [Fact]
        public void A_predicate_that_throws_counts_as_not_own()
        {
            var d = Engine(isOwn: _ => throw new InvalidOperationException("bad folder")).Decide(Started(), Unsigned(OwnHelper, elevated: true), Fresh(), Now, false);
            Assert.Equal(Verdict.LogOnly, d.Verdict);
        }

        [Fact]
        public void An_own_program_opening_a_decoy_is_still_frozen()
        {
            var d = Engine(isOwn: _ => true).Decide(Decoy(), Unsigned(OwnHelper, elevated: true), Fresh(), Now, false);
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

        // Installed just now, freezing never turned on: nothing depends on either any more.
        private static FabxState Fresh() => new FabxState { InstalledUtc = Now };

        private static FabxState WithApproval(ApprovalKind kind, ProcessIdentity who, string? resource)
        {
            var s = Fresh();
            s.Approvals.Add(Approvals.For(kind, who, resource));
            return s;
        }
    }
}
