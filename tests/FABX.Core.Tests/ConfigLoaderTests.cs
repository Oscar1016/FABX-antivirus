using System.Linq;
using Fabx.Core.Config;
using Xunit;

namespace Fabx.Core.Tests
{
    public class ConfigLoaderTests
    {
        [Fact]
        public void Loads_a_valid_file()
        {
            var f = TempFiles.NewFile("fabx.json", @"{""decoys"":[{""path"":""{AppData}\\Exodus\\seed.seco"",""label"":""cartera Exodus"",""hidden"":false}],""learningDays"":5}");
            var r = ConfigLoader.Load(f);
            Assert.True(r.Error is null, r.Error);
            Assert.Equal(@"{AppData}\Exodus\seed.seco", r.Config.Decoys.Single().Path);
            Assert.Equal("cartera Exodus", r.Config.Decoys.Single().Label);
            Assert.Equal(5, r.Config.LearningDays);
            Assert.Equal(1500, r.Config.HoldTimeoutMs);                     // absent → default
            Assert.Empty(r.Config.GuardedFiles);                            // absent list → empty, not null
            Assert.Contains(r.Config.NeverFreeze, m => m.ExeName == "lsass.exe"); // defaults filled
            Assert.Contains("powershell.exe", r.Config.ScriptHosts);
        }

        [Fact] // Review Focus 1
        public void Missing_file_gives_safe_default_and_error()
        {
            var r = ConfigLoader.Load(TempFiles.NewPath("nope.json"));
            Assert.NotNull(r.Error);
            Assert.Empty(r.Config.Decoys);
            Assert.NotEmpty(r.Config.NeverFreeze);
        }

        [Fact] // Review Focus 1
        public void Corrupt_file_gives_safe_default_and_error()
        {
            var r = ConfigLoader.Load(TempFiles.NewFile("bad.json", "{ esto no es json"));
            Assert.NotNull(r.Error);
            Assert.Empty(r.Config.GuardedFiles);
            Assert.NotEmpty(r.Config.NeverFreeze);
        }

        [Fact] // TempFiles.NewFile writes UTF-8 with a BOM (like Notepad); this one checks the plain form too
        public void Loads_utf8_without_bom()
        {
            var f = TempFiles.NewPath("nobom.json");
            System.IO.File.WriteAllText(f, "{\"learningDays\":7}", new System.Text.UTF8Encoding(false));
            var r = ConfigLoader.Load(f);
            Assert.True(r.Error is null, r.Error);
            Assert.Equal(7, r.Config.LearningDays);
        }

        [Fact]
        public void Out_of_range_numbers_are_clamped()
        {
            var r = ConfigLoader.Load(TempFiles.NewFile("x.json", "{\"learningDays\":-2,\"holdTimeoutMs\":999999}"));
            Assert.True(r.Error is null, r.Error);
            Assert.Equal(3, r.Config.LearningDays);
            Assert.Equal(1500, r.Config.HoldTimeoutMs);
        }

        [Fact] // the collection initializers later tasks rely on must work on a fresh and on a loaded config
        public void Guarded_file_owners_are_never_null()
        {
            var r = ConfigLoader.Load(TempFiles.NewFile("g.json", "{\"guardedFiles\":[{\"path\":\"x\",\"label\":\"y\"}]}"));
            Assert.True(r.Error is null, r.Error);
            Assert.Empty(r.Config.GuardedFiles.Single().Owners);
            Assert.Empty(new GuardedFileSpec().Owners);
            Assert.Empty(new FabxConfig().Decoys);
        }

        [Fact] // review (minor): a partial list in the file must not drop the safety defaults
        public void Safety_lists_in_the_file_add_to_the_defaults()
        {
            var r = ConfigLoader.Load(TempFiles.NewFile("n.json", @"{""neverFreeze"":[{""exeName"":""myav.exe"",""signer"":""My AV""}],""scriptHosts"":[""node.exe""]}"));
            Assert.True(r.Error is null, r.Error);
            Assert.Contains(r.Config.NeverFreeze, m => m.ExeName == "lsass.exe");
            Assert.Contains(r.Config.NeverFreeze, m => m.ExeName == "myav.exe");
            Assert.Contains("cmd.exe", r.Config.ScriptHosts);
            Assert.Contains("node.exe", r.Config.ScriptHosts);
            Assert.Equal(r.Config.NeverFreeze.Count, r.Config.NeverFreeze.Select(m => m.ExeName.ToLowerInvariant() + "|" + m.Signer).Distinct().Count());   // no duplicates
        }

        [Fact]
        public void Safe_default_never_freezes_windows_critical_processes()
        {
            var c = FabxConfig.SafeDefault();
            foreach (var exe in new[] { "csrss.exe", "lsass.exe", "winlogon.exe", "wininit.exe", "services.exe", "smss.exe", "svchost.exe", "explorer.exe", "dwm.exe", "fontdrvhost.exe" })
                Assert.Contains(c.NeverFreeze, m => m.ExeName == exe && m.Signer == "Microsoft Windows");
            Assert.Equal(15, c.ScriptHosts.Count);
        }
    }
}
