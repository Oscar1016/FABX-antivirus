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

        private static int BigEndian(byte[] b, int at) => (b[at] << 24) | (b[at + 1] << 16) | (b[at + 2] << 8) | b[at + 3];
    }
}
