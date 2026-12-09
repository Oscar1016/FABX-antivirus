using System;
using Fabx.Core.Config;
using Fabx.Core.Identity;
using Fabx.Core.Rules;
using Xunit;

namespace Fabx.Core.Tests
{
    public class RulesTests
    {
        [Theory]
        [InlineData("\"C:\\x\\chrome.exe\" --remote-debugging-port=9222 --headless", true)]
        [InlineData("chrome.exe --headless=new https://a.b", true)]
        [InlineData("chrome.exe --remote-debugging-pipe", true)]
        [InlineData("firefox.exe -headless", true)]
        [InlineData("firefox.exe --MARIONETTE", true)]
        [InlineData("chrome.exe \"--remote-debugging-port=9222\"", true)]
        [InlineData("chrome.exe --type=renderer --headless", false)]
        [InlineData("chrome.exe https://a.b/?q=--headless", false)]
        [InlineData("chrome.exe --headlessness", false)]
        [InlineData("chrome.exe https://example.com", false)]
        [InlineData("chrome.exe -remote-debugging-port=9222", true)]   // review I4: Chromium takes - and / too
        [InlineData("chrome.exe /headless", true)]
        [InlineData("chrome.exe /Remote-Debugging-Pipe", true)]
        [InlineData("chrome.exe --headless \"about:blank#--type=\"", true)]   // review I4: --type= hidden in a URL
        [InlineData("chrome.exe --headless about:blank#--type=renderer", true)]
        [InlineData("chrome.exe /type=renderer --headless", false)]
        [InlineData(null, false)]
        public void Browser_debug_launch(string? commandLine, bool expected) =>
            Assert.Equal(expected, ProcessRules.IsBrowserDebugLaunch(FabxConfig.SafeDefault(), commandLine));

        [Theory]
        [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe", true)]
        [InlineData(@"C:\Program Files (x86)\Microsoft\Edge\Application\MSEDGE.EXE", true)]
        [InlineData(@"C:\Users\ana\AppData\Local\Programs\Opera\opera.exe", true)]
        [InlineData(@"C:\Windows\System32\notepad.exe", false)]
        public void Browsers_are_known_by_exe_name(string path, bool expected) =>
            Assert.Equal(expected, ProcessRules.IsBrowser(FabxConfig.SafeDefault(), new ProcessIdentity(1, 0, path, "AA", SignatureInfo.Unsigned, DateTime.UtcNow)));

        [Theory]
        [InlineData(@"C:\Users\ana\Downloads\Hack Launcher.exe", true)]
        [InlineData(@"C:\ProgramData\x\miner.exe", true)]
        [InlineData(@"E:\usb\tool.exe", true)]
        [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe", false)]
        [InlineData(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", false)]
        [InlineData(@"C:\Windows\System32\cmd.exe", false)]
        [InlineData(@"C:\Program FilesEvil\x.exe", true)]              // prefix trick
        [InlineData(@"C:\Windows\Temp\x.exe", true)]                   // writable by any user despite being under Windows
        [InlineData(@"C:\Windows\System32\spool\drivers\color\x.exe", true)]
        [InlineData(@"c:\windows\tasks\x.exe", true)]
        [InlineData(@"C:\Windows\System32\spool\PRINTERS\x.exe", true)]       // review (minor): more folders any user can write to
        [InlineData(@"C:\Windows\System32\spool\SERVERS\x.exe", true)]
        [InlineData(@"C:\Windows\Registration\CRMLog\x.exe", true)]
        [InlineData(@"C:\Windows\System32\com\dmp\x.exe", true)]
        [InlineData(@"C:\Windows\System32\FxsTmp\x.exe", true)]
        [InlineData(@"C:\Windows\SysWOW64\FxsTmp\x.exe", true)]
        [InlineData(@"C:\Windows\SysWOW64\com\dmp\x.exe", true)]
        [InlineData(@"C:\Windows\debug\WIA\x.exe", true)]
        [InlineData(@"C:\Windows\System32\Microsoft\Crypto\RSA\MachineKeys\x.exe", true)]
        [InlineData(@"C:\Windows\System32\spool\drivers\x64\3\x.dll", false)]
        [InlineData("", true)]
        public void User_writable_paths(string path, bool expected) => Assert.Equal(expected, PathRules.IsUserWritable(path));

        [Fact]
        public void Owner_needs_valid_signature_signer_and_name()
        {
            var spec = new GuardedFileSpec { Owners = { new OwnerSpec { Signer = "Google LLC", ExeName = "chrome.exe" } } };
            Assert.True(ProcessRules.IsOwner(spec, Who("chrome.exe", SignatureState.Valid, "Google LLC")));
            Assert.False(ProcessRules.IsOwner(spec, Who("chrome.exe", SignatureState.Invalid, "Google LLC")));   // self-signed "Google LLC"
            Assert.False(ProcessRules.IsOwner(spec, Who("chrome.exe", SignatureState.Unsigned, null)));
            Assert.False(ProcessRules.IsOwner(spec, Who("chrome_proxy.exe", SignatureState.Valid, "Google LLC")));
            Assert.False(ProcessRules.IsOwner(spec, Who("chrome.exe", SignatureState.Valid, "Evil Corp")));
        }

        [Fact]
        public void Never_freeze_match_requires_microsoft_signature()
        {
            var m = new ProcessMatch { ExeName = "lsass.exe", Signer = "Microsoft Windows" };
            Assert.True(ProcessRules.Matches(m, Who("LSASS.EXE", SignatureState.Valid, "Microsoft Windows")));
            Assert.False(ProcessRules.Matches(m, Who("lsass.exe", SignatureState.Unsigned, null)));   // a fake lsass in Downloads
        }

        [Fact] // an empty signer in the configuration must not mean "any signer"
        public void Match_with_empty_signer_never_matches()
        {
            var m = new ProcessMatch { ExeName = "tool.exe", Signer = "" };
            Assert.False(ProcessRules.Matches(m, Who("tool.exe", SignatureState.Valid, "Anyone")));
        }

        [Fact]
        public void Script_hosts_are_matched_by_exe_name()
        {
            var c = FabxConfig.SafeDefault();
            Assert.True(ProcessRules.IsScriptHost(c, Who("PowerShell.exe", SignatureState.Valid, "Microsoft Windows")));
            Assert.False(ProcessRules.IsScriptHost(c, Who("notepad.exe", SignatureState.Valid, "Microsoft Windows")));
        }

        internal static ProcessIdentity Who(string name, SignatureState state, string? signer) =>
            new ProcessIdentity(1234, 1, @"C:\x\" + name, "AA", new SignatureInfo(state, signer), DateTime.UtcNow);

        private static readonly UserProfile[] Ana = { new UserProfile("S-1-5-21-1", @"C:\Users\ana") };

        [Theory]
        [InlineData(@"C:\Users\ana\AppData\Local\Programs\App", true)]
        [InlineData(@"C:\Users\ana\AppData\Roaming\App\bin", true)]
        [InlineData(@"C:\Users\ana\AppData\Roaming\App", true)]
        [InlineData(@"C:\USERS\ANA\APPDATA\LOCAL\MyApp\", true)]
        [InlineData(@"C:\Users\ana\AppData\LocalLow\App", true)]
        [InlineData(@"C:\Users\ana\AppData\Local\Tempo\App", true)]
        [InlineData(@"C:\Users\ana\AppData\Local\Microsoft\X", false)]
        [InlineData(@"C:\Users\ana\AppData\Local\Microsoft", false)]
        [InlineData(@"C:\Users\ana\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup", false)]
        [InlineData(@"C:\Users\ana\AppData\LocalLow\Microsoft\X", false)]
        [InlineData(@"C:\Users\ana\AppData\Local\Packages\X", false)]
        [InlineData(@"C:\Users\ana\AppData\Local\MicrosoftFoo\X", true)]
        [InlineData(@"C:\Users\ana\AppData\Local\Programs", false)]
        [InlineData(@"C:\Users\ana\AppData\Local\Temp", false)]
        [InlineData(@"C:\Users\ana\AppData\Local\Temp\X", false)]
        [InlineData(@"C:\Users\ana\AppData\Local", false)]
        [InlineData(@"C:\Users\ana\AppData\Roaming", false)]
        [InlineData(@"C:\Users\ana\AppData\LocalLow", false)]
        [InlineData(@"C:\Users\ana\AppData", false)]
        [InlineData(@"C:\Users\ana\AppData\Local\Programs\..\..", false)]
        [InlineData(@"C:\Users\ana\AppData\Roaming\OneDrive\X", false)]
        [InlineData(@"C:\Users\ana\OneDrive\Desktop\X", false)]
        [InlineData(@"C:\Users\ana\OneDrive - Empresa\AppData\Local\X", false)]
        [InlineData(@"C:\Users\ana\Downloads\X", false)]
        [InlineData(@"C:\Users\ana\Desktop\X", false)]
        [InlineData(@"C:\Users\ana\Documents\X", false)]
        [InlineData(@"C:\Users\ana\Tools", false)]
        [InlineData(@"C:\Users\ana", false)]
        [InlineData(@"C:\Users\ana2\AppData\Local\X", false)]
        [InlineData(@"C:\Users\Public\X", false)]
        [InlineData(@"C:\ProgramData\X", false)]
        [InlineData(@"C:\Program Files\MyApp", false)]
        [InlineData(@"C:\Windows\System32", false)]
        [InlineData(@"D:\Games\X", false)]
        [InlineData(@"C:\", false)]
        [InlineData(@"D:\", false)]
        [InlineData("", false)]
        [InlineData(@"C:\a|b", false)]
        public void Only_app_folders_inside_AppData_are_approvable(string folder, bool expected) =>
            Assert.Equal(expected, PathRules.IsFolderApprovable(folder, Ana));

        [Fact]
        public void Approvable_folders_follow_each_profile_and_never_the_temp_folder()
        {
            var two = new[] { Ana[0], new UserProfile("S-1-5-21-2", @"D:\Profiles\bea") };
            Assert.True(PathRules.IsFolderApprovable(@"D:\Profiles\bea\AppData\Local\App", two));
            Assert.False(PathRules.IsFolderApprovable(@"D:\Profiles\bea\Downloads\app", two));
            Assert.False(PathRules.IsFolderApprovable(@"D:\Profiles\bea\AppData\Local\App", Ana));
            Assert.False(PathRules.IsFolderApprovable(@"C:\Users\ana\AppData\Local\App", Array.Empty<UserProfile>()));
            // A temp folder inside a real profile folder of this machine's temp area.
            var profile = new UserProfile("S-1-5-21-3", TempFiles.NewDir("profile"));
            var one = new[] { profile };
            Assert.True(PathRules.IsFolderApprovable(System.IO.Path.Combine(profile.ProfileDir, "AppData", "Local", "some-app"), one));
            Assert.False(PathRules.IsFolderApprovable(System.IO.Path.Combine(profile.ProfileDir, "AppData", "Local", "Temp", "some-app"), one));
        }
    }

    /// <summary>Changes the process's current directory, so nothing else in the test run may run beside it.</summary>
    [CollectionDefinition("CurrentDirectory", DisableParallelization = true)]
    public class CurrentDirectoryCollection { }

    [Collection("CurrentDirectory")]
    public class CurrentDirectoryTests
    {
        [Fact]
        public void A_drive_root_is_never_approvable_even_when_the_current_directory_is_an_approvable_folder()
        {
            var profile = new UserProfile("S-1-5-21-4", TempFiles.NewDir("profile"));
            var app = System.IO.Path.Combine(profile.ProfileDir, "AppData", "Local", "App");
            System.IO.Directory.CreateDirectory(app);
            var previous = System.IO.Directory.GetCurrentDirectory();
            try
            {
                System.IO.Directory.SetCurrentDirectory(app);
                var root = System.IO.Path.GetPathRoot(app)!;   // "C:\" : trimmed to "C:" it would mean the current directory
                Assert.True(PathRules.IsFolderApprovable(app, new[] { profile }));
                Assert.False(PathRules.IsFolderApprovable(root, new[] { profile }));
            }
            finally { System.IO.Directory.SetCurrentDirectory(previous); }
        }
    }
}
