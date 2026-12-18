using System;
using System.IO;
using System.Linq;
using Fabx.Core.Config;
using Fabx.Core.Identity;
using Xunit;

namespace Fabx.Service.Tests
{
    /// <summary>The configuration that ships next to FABX.Service.exe.</summary>
    public class ShippedConfigTests
    {
        private static string ShippedConfigPath() => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config", "fabx.json");

        [Fact]
        public void Shipped_config_loads_without_errors()
        {
            var r = ConfigLoader.Load(ShippedConfigPath());
            Assert.True(r.Error is null, r.Error);
            Assert.NotEmpty(r.Config.GuardedFiles);
            Assert.NotEmpty(r.Config.Decoys);
            Assert.All(r.Config.GuardedFiles, g => Assert.NotEmpty(g.Owners));
        }

        [Fact]
        public void Owner_signers_match_installed_apps()
        {
            var cfg = ConfigLoader.Load(ShippedConfigPath()).Config;
            var installed = new[]
            {
                ("chrome.exe", @"%ProgramFiles%\Google\Chrome\Application\chrome.exe"),
                ("msedge.exe", @"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe"),
                ("brave.exe", @"%ProgramFiles%\BraveSoftware\Brave-Browser\Application\brave.exe"),
                ("firefox.exe", @"%ProgramFiles%\Mozilla Firefox\firefox.exe"),
                ("opera.exe", @"%LOCALAPPDATA%\Programs\Opera\opera.exe"),
                ("opera.exe", @"%LOCALAPPDATA%\Programs\Opera GX\opera.exe"),
                ("vivaldi.exe", @"%LOCALAPPDATA%\Vivaldi\Application\vivaldi.exe"),
                ("steam.exe", @"%ProgramFiles(x86)%\Steam\steam.exe"),
                ("Telegram.exe", @"%APPDATA%\Telegram Desktop\Telegram.exe"),
                ("filezilla.exe", @"%ProgramFiles%\FileZilla FTP Client\filezilla.exe"),
                ("Discord.exe", @"%LOCALAPPDATA%\Discord\Update.exe"),   // Update.exe is signed like Discord.exe
            };
            foreach (var (exe, path) in installed)
            {
                var full = Environment.ExpandEnvironmentVariables(path);
                if (!File.Exists(full)) continue;
                var signer = FileSignature.Check(full).Signer;
                Assert.Contains(cfg.GuardedFiles.SelectMany(g => g.Owners), o => o.ExeName == exe && o.Signer == signer);
            }
        }

        [Fact] // signed or not, these run or copy whatever they are told: when one touches a secret it is frozen
        public void Shipped_config_lists_the_interpreters_and_copy_tools_as_script_hosts()
        {
            var shipped = ConfigLoader.Load(ShippedConfigPath()).Config.ScriptHosts;
            foreach (var host in new[] { "powershell.exe", "pwsh.exe", "cmd.exe", "curl.exe", "wscript.exe", "cscript.exe", "mshta.exe", "rundll32.exe", "regsvr32.exe", "RegAsm.exe",
                "MSBuild.exe", "InstallUtil.exe", "AppLaunch.exe", "certutil.exe", "bitsadmin.exe",
                "python.exe", "pythonw.exe", "py.exe", "node.exe", "esentutl.exe", "xcopy.exe", "robocopy.exe", "tar.exe", "AutoIt3.exe", "AutoIt3_x64.exe", "wmic.exe" })
                Assert.Contains(host, shipped, StringComparer.OrdinalIgnoreCase);
            // The file itself lists them (not only the defaults the loader adds).
            var text = File.ReadAllText(ShippedConfigPath());
            foreach (var host in new[] { "python.exe", "node.exe", "robocopy.exe", "AutoIt3_x64.exe", "wmic.exe" }) Assert.Contains("\"" + host + "\"", text);
            Assert.DoesNotContain("learningDays", text);
        }

        [Fact]
        public void Decoys_are_well_formed()
        {
            var cfg = ConfigLoader.Load(ShippedConfigPath()).Config;
            foreach (var d in cfg.Decoys)
            {
                Assert.DoesNotContain("*", d.Path);
                Assert.Contains(d.Content, new[] { "sqlite", "text", "binary" });
                Assert.False(string.IsNullOrEmpty(d.Label), d.Path);
                if (d.Content == "text") Assert.False(string.IsNullOrEmpty(d.Text), d.Path);
                if (!d.Path.StartsWith("{Desktop}", StringComparison.OrdinalIgnoreCase))
                    Assert.StartsWith(d.Root + "\\", d.Path, StringComparison.OrdinalIgnoreCase);
            }
        }

        [Fact] // every decoy is expanded and planted the same way as at a real start
        public void Decoys_can_be_planted_in_a_fake_profile()
        {
            var cfg = ConfigLoader.Load(ShippedConfigPath()).Config;
            cfg.Decoys.RemoveAll(d => d.Path.IndexOf("{ProgramFiles", StringComparison.OrdinalIgnoreCase) >= 0);   // never outside the test folder
            var profile = Fabx.Core.Tests.TestDecoys.Profile("ana");
            var report = Fabx.Core.Decoys.DecoyPlanter.Plant(cfg, new[] { profile }, new Fabx.Core.State.FabxState(), DateTime.UtcNow);
            Assert.Empty(report.Skipped);
            Assert.Equal(cfg.Decoys.Count, report.Created.Count);
            Assert.All(report.Created, path => Assert.StartsWith(profile.ProfileDir, path, StringComparison.OrdinalIgnoreCase));
        }

        [Fact] // the fake stealer reads this file to show layer 2; Notepad may open it
        public void Fake_stealer_test_file_is_guarded()
        {
            var cfg = ConfigLoader.Load(ShippedConfigPath()).Config;
            var spec = Assert.Single(cfg.GuardedFiles, g => g.Path == @"{LocalAppData}\FABX-Prueba\archivo-vigilado.txt");
            Assert.All(spec.Owners, o => Assert.Equal("notepad.exe", o.ExeName, StringComparer.OrdinalIgnoreCase));
        }

        [Fact]
        public void Guarded_browsers_are_in_the_browser_list()
        {
            var cfg = ConfigLoader.Load(ShippedConfigPath()).Config;
            foreach (var exe in new[] { "chrome.exe", "msedge.exe", "brave.exe", "opera.exe", "vivaldi.exe", "firefox.exe" })
                Assert.Contains(exe, cfg.Browsers, StringComparer.OrdinalIgnoreCase);
            Assert.Contains("--remote-debugging-port", cfg.BrowserDebugFlags);
        }

        [Fact] // Defender's platform updates changed MsMpEng.exe's signer (4.18.26110 is "Microsoft Windows"): both must stay trusted
        public void Defender_is_a_trusted_reader_whichever_signer_its_platform_has()
        {
            var cfg = ConfigLoader.Load(ShippedConfigPath()).Config;
            foreach (var signer in new[] { "Microsoft Windows Publisher", "Microsoft Windows" })
                Assert.Contains(cfg.LogOnly, m => m.ExeName == "MsMpEng.exe" && m.Signer == signer);
        }

        [Fact]
        public void Log_only_signers_match_defender_and_the_indexer()
        {
            var cfg = ConfigLoader.Load(ShippedConfigPath()).Config;
            // Every Defender platform on the machine (updates keep older ones; each is a folder named after its version), and
            // the indexer. Only one level down: Platform also holds folders a standard user cannot list (Temp).
            var defenders = Directory.Exists(DefenderPlatform)
                ? Directory.GetDirectories(DefenderPlatform).Select(version => Path.Combine(version, "MsMpEng.exe")).ToArray()
                : new string[0];
            var indexer = Environment.ExpandEnvironmentVariables(@"%SystemRoot%\System32\SearchProtocolHost.exe");
            foreach (var path in defenders.Concat(new[] { indexer }))
            {
                if (!File.Exists(path)) continue;
                var check = FileSignature.Check(path);
                Assert.True(cfg.LogOnly.Any(m => string.Equals(m.ExeName, Path.GetFileName(path), StringComparison.OrdinalIgnoreCase) && m.Signer == check.Signer),
                    $"{path}: signature {check.State}, signer '{check.Signer}' is not in logOnly for {Path.GetFileName(path)}");
            }
        }

        [Fact] // the executable must not carry any path list: they all live in the configuration
        public void Never_freeze_list_is_the_safe_default_one()
        {
            var cfg = ConfigLoader.Load(ShippedConfigPath()).Config;
            foreach (var m in FabxConfig.SafeDefault().NeverFreeze)
                Assert.Contains(cfg.NeverFreeze, x => x.ExeName == m.ExeName && x.Signer == m.Signer);
        }

        private static string DefenderPlatform => Environment.ExpandEnvironmentVariables(@"%ProgramData%\Microsoft\Windows Defender\Platform");
    }
}
