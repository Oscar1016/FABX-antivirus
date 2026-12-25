using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Fabx.Core.Analysis;
using Fabx.Core.Native;
using Xunit;

namespace Fabx.Core.Tests
{
    /// <summary>Invented files, never real malware: words FABX looks for, put where a thief would have them.</summary>
    public class ProgramReaderTests
    {
        private static readonly TraitList Traits = new()
        {
            Traits =
            {
                new Trait { Id = "passwords", Es = "contraseñas", En = "passwords", All = new List<string> { "Login Data" }, Any = new List<string> { "encrypted_key", "os_crypt" } },
                new Trait { Id = "channel", Es = "canal", En = "channel", All = new List<string> { "api/webhooks" } },
            },
        };

        private static string Write(byte[] content, string name = "hack.exe")
        {
            var path = Path.Combine(TempFiles.NewDir("lectura"), name);
            File.WriteAllBytes(path, content);
            return path;
        }

        private static ProgramReport Read(string path, string sha256 = "", string? commandLine = null) => new ProgramReader(Traits).Read(path, sha256, commandLine);
        private static string[] Ids(ProgramReport report) => report.Traits.Select(t => t.Id).ToArray();
        private static byte[] Text(string text) => Encoding.ASCII.GetBytes(text);
        private static byte[] Noise(int count, int seed = 7) { var bytes = new byte[count]; new Random(seed).NextBytes(bytes); return bytes; }
        /// <summary>Bytes that look like code: varied, not packed.</summary>
        private static byte[] Code(int count) => Noise(count).Select(b => (byte)(b & 0x3F)).ToArray();
        private static byte[] Join(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
        private static string Sha(byte[] bytes) { using var sha = SHA256.Create(); return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", ""); }

        [Fact]
        public void Words_are_found_as_plain_and_as_Windows_text_whatever_the_case()
        {
            var plain = Read(Write(Join(Code(5000), Text(@"\User Data\Default\LOGIN DATA"), Code(500), Text("\"encrypted_key\""), Code(5000))));
            Assert.Equal(ReadOutcome.Read, plain.Outcome);
            Assert.Equal(new[] { "passwords" }, Ids(plain));
            var wide = Read(Write(Join(Code(5001), Encoding.Unicode.GetBytes("https://discord.com/API/webhooks/123"), Code(5000))));
            Assert.Equal(new[] { "channel" }, Ids(wide));
        }

        [Fact] // one word alone says nothing: a browser has it too
        public void A_trait_needs_all_its_words_and_one_of_the_others()
        {
            Assert.Empty(Read(Write(Join(Code(100), Text("Login Data")))).Traits);
            Assert.Empty(Read(Write(Join(Code(100), Text("os_crypt")))).Traits);
            Assert.Equal(new[] { "passwords", "channel" }, Ids(Read(Write(Text("api/webhooks os_crypt Login Data")))));   // in the order of the list
        }

        [Fact] // the file is read in pieces of 64 KB
        public void A_word_across_two_pieces_is_found()
        {
            for (var cut = 0; cut <= 12; cut++)
                Assert.Equal(new[] { "channel" }, Ids(Read(Write(Join(Code(64 * 1024 - cut), Text("api/webhooks"), Code(3000))))));
        }

        [Fact]
        public void The_finder_agrees_with_a_plain_search()
        {
            var random = new Random(3);
            string Word() => new(Enumerable.Range(0, random.Next(3, 7)).Select(_ => "abAB"[random.Next(4)]).ToArray());
            for (var round = 0; round < 60; round++)
            {
                var words = Enumerable.Range(0, 12).Select(_ => Word()).ToList();
                var text = string.Concat(Enumerable.Range(0, 30).Select(_ => Word()));
                var finder = new WordFinder(words);
                var bytes = round % 2 == 0 ? Text(text) : Encoding.Unicode.GetBytes(text);
                foreach (var piece in bytes.Select((b, i) => (b, i)).GroupBy(x => x.i / 7)) finder.Feed(piece.Select(x => x.b).ToArray(), piece.Count());
                foreach (var word in words) Assert.Equal(text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0, finder.Has(word));
            }
        }

        /// <summary>The end of a program made with PyInstaller: its files, the list of them and the mark.</summary>
        private static byte[] PythonProgram(params (string Name, char Type, byte[] Content, bool Packed)[] files)
        {
            byte[] Int(int n) => new[] { (byte)(n >> 24), (byte)(n >> 16), (byte)(n >> 8), (byte)n };
            byte[] Zlib(byte[] content)
            {
                using var packed = new MemoryStream();
                packed.Write(new byte[] { 0x78, 0x9C }, 0, 2);
                using (var deflate = new DeflateStream(packed, CompressionMode.Compress, leaveOpen: true)) deflate.Write(content, 0, content.Length);
                packed.Write(new byte[4], 0, 4);   // the checksum, which nobody reads
                return packed.ToArray();
            }
            var body = new List<byte>();
            var list = new List<byte>();
            foreach (var (name, type, content, isPacked) in files)
            {
                var stored = isPacked ? Zlib(content) : content;
                var nameBytes = Text(name + "\0");
                list.AddRange(Join(Int(18 + nameBytes.Length), Int(body.Count), Int(stored.Length), Int(content.Length), new[] { (byte)(isPacked ? 1 : 0), (byte)type }, nameBytes));
                body.AddRange(stored);
            }
            var package = body.Count + list.Count + 88;
            return Join(Code(70_000), body.ToArray(), list.ToArray(),
                new byte[] { 0x4D, 0x45, 0x49, 0x0C, 0x0B, 0x0A, 0x0B, 0x0E }, Int(package), Int(body.Count), Int(list.Count), Int(311), new byte[64]);
        }

        [Fact] // most thieves of Discord and Roblox are made this way: their words are packed
        public void The_scripts_inside_a_Python_program_are_read()
        {
            var script = Join(Text("import os\n"), Text("url = 'https://discord.com/api/webhooks/1'\nlogin = 'Login Data'\nkey = 'encrypted_key'\n"));
            var report = Read(Write(PythonProgram(("struct", 'm', Noise(200_000), false), ("pyi_rth_x", 's', Text("api/webhooks"), true), ("main", 's', script, true))));
            Assert.Equal(new[] { "passwords", "channel" }, Ids(report));
            Assert.False(report.Hidden, "its scripts could be read");
            // PyInstaller's own scripts and what is not a script say nothing.
            Assert.Empty(Read(Write(PythonProgram(("pyi_rth_x", 's', Text("api/webhooks"), true), ("b", 'b', Text("nothing"), true)))).Traits);
        }

        [Fact]
        public void A_packed_program_is_said_to_be_hidden_and_an_ordinary_one_is_not()
        {
            Assert.True(Read(Write(Noise(2_000_000))).Hidden);
            Assert.False(Read(Write(Code(2_000_000))).Hidden);
        }

        [Fact]
        public void The_filling_of_a_padded_program_is_counted_and_what_is_after_it_is_read()
        {
            var path = Write(Code(200_000));
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Write))
            {
                file.SetLength(300L * 1024 * 1024);   // zeros, written by nobody
                file.Position = file.Length - 100;
                var word = Text("api/webhooks");
                file.Write(word, 0, word.Length);
            }
            var watch = Stopwatch.StartNew();
            var report = Read(path, new string('A', 64));   // too big to be hashed whole: it is not called another file
            Assert.Equal(new[] { "channel" }, Ids(report));
            Assert.InRange(report.PaddingBytes, 290L * 1024 * 1024, 300L * 1024 * 1024);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), "it took " + watch.Elapsed);
            File.Delete(path);
        }

        [Fact] // a big game is not a padded thief
        public void A_big_program_that_says_something_everywhere_is_not_padded()
        {
            var path = Write(new byte[0]);
            var piece = Code(1024 * 1024);
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Write))
                for (var i = 0; i < 160; i++) file.Write(piece, 0, piece.Length);
            var report = Read(path);
            File.Delete(path);
            Assert.Equal(0, report.PaddingBytes);
            Assert.False(report.Hidden);
        }

        [Fact]
        public void Another_file_in_its_place_says_nothing_about_the_program()
        {
            var bytes = Join(Code(1000), Text("api/webhooks"));
            var path = Write(bytes);
            Assert.Equal(ReadOutcome.Read, Read(path, Sha(bytes)).Outcome);
            var changed = Read(path, Sha(Code(5)));
            Assert.Equal(ReadOutcome.Changed, changed.Outcome);
            Assert.Empty(changed.Traits);
        }

        [Fact]
        public void A_file_that_is_gone_or_cannot_be_read_is_said_to_be()
        {
            Assert.Equal(ReadOutcome.Missing, Read(Path.Combine(TempFiles.NewDir("lectura"), "no.exe")).Outcome);
            Assert.Equal(ReadOutcome.Missing, Read(Path.Combine(TempFiles.NewDir("lectura"), "no", "no.exe")).Outcome);
            Assert.Equal(ReadOutcome.NotReadable, Read("").Outcome);
            var path = Write(Code(10));
            using var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Assert.Equal(ReadOutcome.NotReadable, Read(path).Outcome);
        }

        [Fact] // the interpreter is not the thief: its script is
        public void The_script_of_an_interpreter_is_read()
        {
            const string python = @"C:\Python\python.exe";
            var script = Write(Text("requests.post('https://discord.com/api/webhooks/1')"), "robo listo.py");
            Assert.Equal(new[] { "channel" }, Ids(Read(python, "AB", $"\"{python}\" -u \"{script}\" --uno")));
            Assert.Equal(ReadOutcome.UnknownScript, Read(python, "", $"\"{python}\" relativo.py").Outcome);   // FABX does not know in which folder
            Assert.Equal(ReadOutcome.UnknownScript, Read(python, "", null).Outcome);

            const string powershell = @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe";
            const string order = "Invoke-RestMethod https://discord.com/api/webhooks/1 -Method Post";
            Assert.Equal(new[] { "channel" }, Ids(Read(powershell, "", $"powershell -Command \"{order}\"")));
            Assert.Equal(new[] { "channel" }, Ids(Read(powershell, "", "powershell -enc " + Convert.ToBase64String(Encoding.Unicode.GetBytes(order)))));
        }

        [Theory]
        [InlineData("[ZoneTransfer]\r\nZoneId=3\r\nReferrerUrl=https://a.example/x\r\nHostUrl=https://cdn.discordapp.com/attachments/1/2/Hack.exe?ex=1\r\n", "cdn.discordapp.com")]
        [InlineData("[ZoneTransfer]\r\nZoneId=3\r\nReferrerUrl=https://a.example/x\r\n", "a.example")]
        [InlineData("[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=about:internet\r\n", null)]
        [InlineData("HostUrl=file:///C:/x", null)]
        [InlineData("HostUrl=", null)]
        [InlineData("", null)]
        public void The_site_is_the_one_the_browser_wrote_down(string mark, string? site) => Assert.Equal(site, ProgramReader.SiteIn(mark));

        [Fact]
        public void The_mark_of_a_downloaded_file_is_read()
        {
            var path = Write(Code(10));
            Assert.Null(Read(path).FromSite);
            using (var handle = NativeMethods.CreateFile(path + ":Zone.Identifier", NativeMethods.GENERIC_WRITE, 0, IntPtr.Zero, 2 /* CREATE_ALWAYS */, 0, IntPtr.Zero))
            using (var stream = new FileStream(handle, FileAccess.Write))
            {
                var mark = Text("[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=https://hacks.example/x.exe\r\n");
                stream.Write(mark, 0, mark.Length);
            }
            Assert.Equal("hacks.example", Read(path).FromSite);
        }

        [Fact] // the file is a stranger's: whatever is in it, FABX does not fall
        public void Broken_files_never_throw()
        {
            var good = PythonProgram(("main", 's', Text("api/webhooks Login Data os_crypt"), true), ("x", 'b', Noise(100), true));
            for (var seed = 0; seed < 150; seed++)
            {
                var random = new Random(seed);
                var bytes = (byte[])good.Clone();
                // Most of the damage where the sizes are.
                for (var i = random.Next(1, 12); i > 0; i--) bytes[bytes.Length - 1 - random.Next(random.Next(2) == 0 ? 240 : bytes.Length)] = (byte)random.Next(256);
                if (random.Next(4) == 0) bytes = bytes.Take(random.Next(bytes.Length)).ToArray();
                Assert.Equal(ReadOutcome.Read, Read(Write(bytes)).Outcome);
            }
        }

        [Fact]
        public void It_can_be_told_to_stop()
        {
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            Assert.Throws<OperationCanceledException>(() => new ProgramReader(Traits).Read(Write(Code(100)), "", null, stop.Token));
        }

        [Theory]
        [InlineData("")]
        [InlineData("{\"traits\":[{\"id\":\"x\",\"es\":\"a\",\"en\":\"b\",\"all\":[\"uno\"]}")]
        [InlineData("{\"traits\":null}")]
        [InlineData("[]")]
        public void Without_a_good_list_there_is_nothing_to_recognise(string json)
        {
            Assert.Empty(TraitList.Load(Write(Encoding.UTF8.GetBytes(json), "rasgos.json")).Traits);
            Assert.Empty(TraitList.Load(@"C:\no\hay\nada.json").Traits);
        }

        [Fact] // a trait without words would be in every program
        public void Traits_that_say_nothing_are_left_out()
        {
            const string json = "{\"traits\":[null,{\"id\":\"a\",\"es\":\"x\",\"en\":\"y\"},{\"id\":\"b\",\"es\":\"x\",\"en\":\"y\",\"any\":[\"ab\"]},{\"id\":\"c\",\"es\":\"x\",\"any\":[\"abc\"]},{\"id\":\"d\",\"es\":\"x\",\"en\":\"y\",\"any\":[\"abc\"]}]}";
            Assert.Equal(new[] { "d" }, TraitList.Load(Write(Encoding.UTF8.GetBytes(json), "rasgos.json")).Traits.Select(t => t.Id));
        }
    }
}
