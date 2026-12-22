using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Fabx.Core.Engine;
using Xunit;

namespace Fabx.Core.Tests
{
    public class FuzzHistoryTests
    {
        private static EngineAlert Alert(string reason) =>
            new EngineAlert(Verdict.LogOnly, reason, null, @"C:\Users\José Núñez\año.txt", new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc));

        /// <summary>A line as History writes it, without its end of line.</summary>
        private static byte[] RealLine(string reason)
        {
            var dir = TempFiles.NewDir("line");
            new History(dir).Append(Alert(reason));
            var bytes = File.ReadAllBytes(Path.Combine(dir, "history.jsonl"));
            return bytes.Take(bytes.Length - 1).ToArray();
        }

        private static byte[] DamagedLine(Random r, byte[] real)
        {
            switch (r.Next(9))
            {
                case 0: return real.Take(r.Next(real.Length - 1)).ToArray();                    // cut by a crash
                case 1: return r.Bytes(r.Next(200)).Where(b => b != '\n').ToArray();            // binary
                case 2: return real.Take(Array.IndexOf(real, (byte)0xC3) + 1).ToArray();       // half a UTF-8 character
                case 3: return Array.Empty<byte>();
                case 4: return Encoding.UTF8.GetBytes(r.Pick("{}", "null", "[]", "7", "\"x\"", "\r", "   ", "{\"timeUtc\":null,\"verdict\":\"x\"}", "{\"timeUtc\":\"nunca\",\"verdict\":\"x\"}"));
                case 5: return Encoding.UTF8.GetBytes(new string('[', r.Pick(100, 5000, 300_000)));
                case 6: return new byte[r.Next(1, 5000)];                                       // the zeros a power cut can leave
                case 7: return r.Damage(real).Where(b => b != '\n').ToArray();
                default: return Encoding.UTF8.GetBytes("{\"reason\":\"" + new string('x', r.Pick(70_000, 1_100_000)));
            }
        }

        [Fact]
        public void Good_lines_are_read_in_order_among_damaged_ones()
        {
            var template = RealLine("plantilla ñ");
            Fuzz.ForEachSeed(new[] { 1, 2, 3 }, (r, input) =>
            {
                var good = new List<string>();
                var file = new MemoryStream();
                for (var i = 0; i < 50; i++)
                {
                    byte[] line;
                    if (r.Next(2) == 0)
                    {
                        // Some long ones, so a line crosses the chunks the reader takes.
                        good.Add("good-" + i + "-" + new string('ñ', r.Next(20) == 0 ? 40_000 : r.Next(30)));
                        line = RealLine(good[good.Count - 1]);
                    }
                    else line = DamagedLine(r, template);
                    file.Write(line, 0, line.Length);
                    file.WriteByte((byte)'\n');
                }
                var dir = TempFiles.NewDir("history");
                File.WriteAllBytes(Path.Combine(dir, "history.jsonl"), file.ToArray());
                input($"{file.Length} bytes, {good.Count} good lines");
                var history = new History(dir);

                // A damaged line can still be an entry (a changed letter): only the good ones are looked at.
                var wanted = new HashSet<string>(good);
                List<string> Good(int n) => history.ReadLastEntries(n).Select(e => e.Reason).Where(wanted.Contains).ToList();
                Assert.Equal(good, Good(int.MaxValue));
                var few = Good(3);
                Assert.True(few.Count <= 3);
                Assert.Equal(good.Skip(good.Count - few.Count), few);
                Assert.True(history.ReadLast(10).Count <= 10);
            });
        }

        /// <summary>A crash can leave the last line without its end: the next entry must not be glued to it and lost.</summary>
        [Fact]
        public void An_entry_written_after_a_cut_line_is_read()
        {
            var dir = TempFiles.NewDir("cut");
            var history = new History(dir);
            history.Append(Alert("antes"));
            var real = RealLine("cortada");
            using (var stream = new FileStream(Path.Combine(dir, "history.jsonl"), FileMode.Append))
                stream.Write(real, 0, real.Length / 2);
            history.Append(Alert("después"));
            history.Append(Alert("y otra"));
            Assert.Equal(new[] { "antes", "después", "y otra" }, history.ReadLastEntries(10).Select(e => e.Reason));
        }

        [Fact]
        public void Random_files_never_throw()
        {
            Fuzz.ForEachSeed(new[] { 11, 12, 13 }, (r, input) =>
            {
                var dir = TempFiles.NewDir("noise");
                var history = new History(dir);
                for (var i = 0; i < 10; i++)
                {
                    var bytes = r.Bytes(r.Next(20_000));
                    for (var n = r.Next(200); n > 0 && bytes.Length > 0; n--) bytes[r.Next(bytes.Length)] = (byte)'\n';
                    File.WriteAllBytes(Path.Combine(dir, r.Pick("history.jsonl", "history.1.jsonl", "history.2.jsonl")), bytes);
                    input(bytes.Length + " random bytes");
                    Assert.Empty(history.ReadLastEntries(50));
                    Assert.True(history.ReadLast(50).Count <= 50);
                }
            });
        }
    }
}
