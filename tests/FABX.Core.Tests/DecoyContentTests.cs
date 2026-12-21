using System;
using System.Linq;
using System.Text;
using Fabx.Core.Config;
using Fabx.Core.Decoys;
using Xunit;

namespace Fabx.Core.Tests
{
    public class DecoyContentTests
    {
        [Fact]
        public void Sqlite_decoy_is_a_valid_empty_database()
        {
            var b = DecoyContent.Create(new DecoySpec { Content = "sqlite" });
            Assert.Equal(4096, b.Length);
            Assert.Equal("SQLite format 3\0", Encoding.ASCII.GetString(b, 0, 16));
            Assert.Equal(new byte[] { 0x10, 0x00 }, b.Skip(16).Take(2));
            Assert.Equal(new byte[] { 1, 1 }, b.Skip(18).Take(2));
            Assert.Equal(new byte[] { 64, 32, 32 }, b.Skip(21).Take(3));
            Assert.Equal(1, BigEndian(b, 28));     // database size in pages
            Assert.Equal(4, BigEndian(b, 44));     // schema format
            Assert.Equal(1, BigEndian(b, 56));     // UTF-8
            Assert.Equal(3046000, BigEndian(b, 96));
            Assert.Equal(0x0D, b[100]);            // empty table b-tree leaf: sqlite_master
            Assert.Equal(new byte[] { 0x10, 0x00 }, b.Skip(105).Take(2));   // cell content starts at 4096
        }

        [Fact]
        public void Text_decoy_fills_every_placeholder_with_new_random_text()
        {
            var spec = new DecoySpec { Content = "text", Text = "correo: ana{rand}@ejemplo.com / clave: {rand}\r\n" };
            var a = Encoding.UTF8.GetString(DecoyContent.Create(spec));
            var b = Encoding.UTF8.GetString(DecoyContent.Create(spec));
            Assert.DoesNotContain("{rand}", a);
            Assert.NotEqual(a, b);
            Assert.StartsWith("correo: ana", a);
            Assert.Equal(spec.Text.Length - 2 * "{rand}".Length + 2 * 12, a.Length);
        }

        [Fact]
        public void Text_decoy_has_no_byte_order_mark()
        {
            var b = DecoyContent.Create(new DecoySpec { Content = "text", Text = "ñ{rand}" });
            Assert.NotEqual(0xEF, b[0]);
        }

        [Fact]
        public void Binary_decoy_has_the_configured_size() =>
            Assert.Equal(3000, DecoyContent.Create(new DecoySpec { Content = "binary", Size = 3000 }).Length);

        [Fact]
        public void Binary_decoys_are_random_each_time()
        {
            var spec = new DecoySpec { Content = "binary", Size = 64 };
            Assert.NotEqual(DecoyContent.Create(spec), DecoyContent.Create(spec));
        }

        private static string Make(DecoySpec spec, DateTime? now = null) => Encoding.UTF8.GetString(DecoyContent.Create(spec, now ?? DateTime.UtcNow));

        [Fact]
        public void A_decoy_picks_one_of_its_alternative_texts_and_every_one_comes_up()
        {
            var spec = new DecoySpec { Content = "text", Texts = { "alfa {rand}", "beta {rand}", "gamma {rand}", "delta {rand}", "épsilon {rand}" } };
            var seen = Enumerable.Range(0, 400).Select(_ => Make(spec).Split(' ')[0]).Distinct().OrderBy(x => x).ToList();
            Assert.Equal(new[] { "alfa", "beta", "delta", "gamma", "épsilon" }.OrderBy(x => x), seen);
        }

        [Fact]
        public void The_text_and_the_alternatives_are_all_candidates()
        {
            var spec = new DecoySpec { Content = "text", Text = "uno", Texts = { "dos", "tres" } };
            var seen = Enumerable.Range(0, 300).Select(_ => Make(spec)).Distinct().OrderBy(x => x).ToList();
            Assert.Equal(new[] { "dos", "tres", "uno" }, seen);
        }

        [Fact]
        public void A_text_decoy_without_any_text_is_empty_not_a_crash()
        {
            Assert.Equal("", Make(new DecoySpec { Content = "text" }));
        }

        [Fact]
        public void Unix_date_and_n_placeholders_are_random_values_from_the_last_two_years()
        {
            var now = new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc);
            var spec = new DecoySpec { Content = "text", Text = "{unix}|{date}|{n}|{rand}|{unix}" };
            var unixValues = new System.Collections.Generic.HashSet<long>();
            var digits = new System.Collections.Generic.HashSet<int>();
            for (var i = 0; i < 300; i++)
            {
                var parts = Make(spec, now).Split('|');
                Assert.DoesNotContain("{", string.Join("", parts));
                var from = new DateTimeOffset(now.AddDays(-730)).ToUnixTimeSeconds();
                var to = new DateTimeOffset(now).ToUnixTimeSeconds();
                foreach (var unix in new[] { long.Parse(parts[0]), long.Parse(parts[4]) })
                    Assert.InRange(unix, from, to);
                unixValues.Add(long.Parse(parts[0]));
                var date = DateTime.ParseExact(parts[1], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                Assert.InRange(date, now.AddDays(-731).Date, now.Date);
                digits.Add(int.Parse(parts[2]));
                Assert.Equal(12, parts[3].Length);
            }
            Assert.True(unixValues.Count > 250);   // random, not a constant
            Assert.Equal(Enumerable.Range(1, 9), digits.OrderBy(x => x));
        }

        private static int BigEndian(byte[] b, int at) => (b[at] << 24) | (b[at + 1] << 16) | (b[at + 2] << 8) | b[at + 3];
    }
}
