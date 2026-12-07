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
            };
            foreach (var (exe, path) in installed)
            {
                var full = Environment.ExpandEnvironmentVariables(path);
                if (!File.Exists(full)) continue;
                var signer = FileSignature.Check(full).Signer;
                Assert.Contains(cfg.GuardedFiles.SelectMany(g => g.Owners), o => o.ExeName == exe && o.Signer == signer);
            }
        }

        [Fact]
        public void Log_only_signers_match_defender_and_the_indexer()
        {
            var cfg = ConfigLoader.Load(ShippedConfigPath()).Config;
            var defender = Directory.Exists(DefenderPlatform) ? Directory.GetFiles(DefenderPlatform, "MsMpEng.exe", SearchOption.AllDirectories).LastOrDefault() : null;
            var indexer = Environment.ExpandEnvironmentVariables(@"%SystemRoot%\System32\SearchProtocolHost.exe");
            foreach (var path in new[] { defender, indexer })
            {
                if (path is null || !File.Exists(path)) continue;
                var signer = FileSignature.Check(path).Signer;
                Assert.Contains(cfg.LogOnly, m => string.Equals(m.ExeName, Path.GetFileName(path), StringComparison.OrdinalIgnoreCase) && m.Signer == signer);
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
