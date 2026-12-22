using System;
using System.IO;
using System.Linq;
using System.Text;
using Fabx.Core.Config;
using Xunit;

namespace Fabx.Core.Tests
{
    public class FuzzConfigLoaderTests
    {
        private const string Real = @"{
  ""decoys"": [
    { ""path"": ""{AppData}\\Exodus\\seed.seco"", ""label"": ""Cartera Exodus"", ""root"": ""{AppData}\\Exodus"", ""hidden"": false,
      ""realAppMarkers"": [""{LocalAppData}\\exodus""], ""content"": ""binary"", ""size"": 4096 },
    { ""path"": ""{Desktop}\\contraseñas.txt"", ""label"": ""Contraseñas"", ""content"": ""text"", ""text"": ""usuario: {rand}"", ""texts"": [""a {n}"", ""b {date}""],
      ""owners"": [{ ""signer"": ""Ejemplo"", ""exeName"": ""app.exe"" }] }
  ],
  ""guardedFiles"": [ { ""path"": ""{LocalAppData}\\Google\\Chrome\\User Data\\*\\Login Data"", ""label"": ""Chrome"", ""owners"": [{ ""signer"": ""Google LLC"", ""exeName"": ""chrome.exe"" }] } ],
  ""neverFreeze"": [ { ""exeName"": ""MsMpEng.exe"", ""signer"": ""Microsoft Windows Publisher"" } ],
  ""logOnly"": [ { ""exeName"": ""SearchIndexer.exe"", ""signer"": ""Microsoft Windows"" } ],
  ""scriptHosts"": [ ""powershell.exe"" ], ""browsers"": [ ""chrome.exe"" ], ""browserDebugFlags"": [ ""--headless"" ],
  ""learningDays"": 3, ""holdTimeoutMs"": 1500, ""selfCheckMinutes"": 5, ""holdRealFiles"": true
}";

        /// <summary>What holds for any file: it loads with the safety lists, or gives the safe default and the reason.</summary>
        private static ConfigLoadResult Load(byte[] bytes)
        {
            var path = TempFiles.NewPath("fabx.json");
            File.WriteAllBytes(path, bytes);
            var result = ConfigLoader.Load(path);
            var c = result.Config;
            var safe = FabxConfig.SafeDefault();

            Assert.All(safe.NeverFreeze, m => Assert.Contains(c.NeverFreeze, x => string.Equals(x.ExeName, m.ExeName, StringComparison.OrdinalIgnoreCase)));
            Assert.All(safe.ScriptHosts, h => Assert.Contains(h, c.ScriptHosts, StringComparer.OrdinalIgnoreCase));
            Assert.NotEmpty(c.Browsers);
            Assert.NotEmpty(c.BrowserDebugFlags);
            Assert.InRange(c.HoldTimeoutMs, 100, 30000);
            Assert.InRange(c.SelfCheckMinutes, 1, 60);
            Assert.True(c.LearningDays >= 0);
            Assert.All(c.Decoys, d =>
            {
                Assert.False(string.IsNullOrWhiteSpace(d.Path));
                Assert.NotNull(d.Label);
                Assert.NotNull(d.Root);
                Assert.NotNull(d.Text);
                Assert.Contains(d.Content, new[] { "sqlite", "text", "binary" });
                Assert.All(d.Texts, t => Assert.False(string.IsNullOrEmpty(t)));
                Assert.All(d.RealAppMarkers, m => Assert.False(string.IsNullOrWhiteSpace(m)));
                Assert.All(d.Owners, o => { Assert.False(string.IsNullOrWhiteSpace(o.ExeName)); Assert.False(string.IsNullOrWhiteSpace(o.Signer)); });
            });
            Assert.All(c.GuardedFiles, g =>
            {
                Assert.False(string.IsNullOrWhiteSpace(g.Path));
                Assert.NotNull(g.Label);
                Assert.All(g.Owners, o => Assert.False(string.IsNullOrWhiteSpace(o.ExeName)));
            });
            Assert.All(c.NeverFreeze.Concat(c.LogOnly), m => { Assert.False(string.IsNullOrWhiteSpace(m.ExeName)); Assert.NotNull(m.Signer); });
            Assert.All(c.ScriptHosts.Concat(c.Browsers).Concat(c.BrowserDebugFlags), s => Assert.False(string.IsNullOrWhiteSpace(s)));

            if (result.Error is not null)
            {
                Assert.Empty(c.Decoys);
                Assert.Empty(c.GuardedFiles);
                Assert.Empty(c.LogOnly);
                Assert.Equal(safe.NeverFreeze.Count, c.NeverFreeze.Count);
            }
            return result;
        }

        [Fact]
        public void The_template_loads_whole()
        {
            var result = Load(Encoding.UTF8.GetBytes(Real));
            Assert.Null(result.Error);
            Assert.Equal(2, result.Config.Decoys.Count);
            Assert.Single(result.Config.GuardedFiles);
        }

        [Fact]
        public void Damaged_bytes_never_throw()
        {
            var real = Encoding.UTF8.GetBytes(Real);
            Fuzz.ForEachSeed(new[] { 1, 2, 3, 4 }, (r, input) =>
            {
                for (var i = 0; i < 50; i++)
                {
                    var bytes = r.Next(10) == 0 ? r.Bytes(r.Next(400)) : r.Damage(real);
                    if (r.Next(8) == 0) bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(bytes).ToArray();
                    input(Encoding.UTF8.GetString(bytes));
                    Load(bytes);
                }
            });
        }

        [Fact]
        public void A_truncated_file_gives_the_safe_default()
        {
            var real = Encoding.UTF8.GetBytes(Real);
            for (var length = 0; length < real.Length; length += 11)
                Assert.True(Load(real.Take(length).ToArray()).Error is not null, $"loaded {length} of {real.Length} bytes");
        }

        [Fact]
        public void Damaged_structure_never_throws()
        {
            Fuzz.ForEachSeed(new[] { 11, 12, 13, 14 }, (r, input) =>
            {
                for (var i = 0; i < 50; i++)
                {
                    var json = Json.Parse(Real);
                    for (var n = r.Next(1, 5); n > 0; n--) json.Mutate(r, newValues: true);
                    var text = json.ToString();
                    input(text);
                    Load(Encoding.UTF8.GetBytes(text));
                }
            });
        }

        [Fact]
        public void Very_deep_and_very_long_files_never_crash()
        {
            var deep = new string('[', 500_000) + new string(']', 500_000);
            foreach (var text in new[] { "", "null", "[]", "1e999", deep, "{\"decoys\":" + deep + "}", "{\"x\":" + deep + "}", "{\"decoys\":[{\"path\":\"" + new string('a', 3_000_000) + "\"}]}" })
                Load(Encoding.UTF8.GetBytes(text));
        }
    }
}
