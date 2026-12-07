using System;
using System.Security.Cryptography;
using System.Text;
using Fabx.Core.Config;

namespace Fabx.Core.Decoys
{
    /// <summary>
    /// The bytes of a decoy: a plausible format, never valid data, and different in every file.
    /// Text templates live in the configuration, never in the executable.
    /// </summary>
    public static class DecoyContent
    {
        public const string Sqlite = "sqlite";
        public const string Text = "text";
        public const string Binary = "binary";
        public const int MinSize = 16;
        public const int MaxSize = 1048576;
        public const int DefaultSize = 2048;

        private const string RandToken = "{rand}";
        private const int RandLength = 12;
        private const string Alphanumerics = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
        private const int PageSize = 4096;
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static byte[] Create(DecoySpec spec)
        {
            switch (spec.Content)
            {
                case Sqlite: return EmptySqliteDatabase();
                case Text: return Utf8NoBom.GetBytes(FillTemplate(spec.Text ?? ""));
                default: return RandomBytes(spec.Size is >= MinSize and <= MaxSize ? spec.Size : DefaultSize);
            }
        }

        /// <summary>A valid, empty SQLite 3 database of one 4096-byte page (only the sqlite_master root page).</summary>
        private static byte[] EmptySqliteDatabase()
        {
            var b = new byte[PageSize];
            Encoding.ASCII.GetBytes("SQLite format 3\0", 0, 16, b, 0);
            b[16] = 0x10; b[17] = 0x00;          // page size 4096
            b[18] = 1; b[19] = 1;                // legacy journal, read and write
            b[21] = 64; b[22] = 32; b[23] = 32;  // payload fractions (fixed by the format)
            // A random change counter, repeated in "version valid for", makes every decoy file different.
            var counter = RandomCounter();
            WriteBigEndian(b, 24, counter);
            WriteBigEndian(b, 28, 1);            // database size in pages
            WriteBigEndian(b, 44, 4);            // schema format
            WriteBigEndian(b, 56, 1);            // text encoding UTF-8
            WriteBigEndian(b, 92, counter);
            WriteBigEndian(b, 96, 3046000);      // SQLite version that wrote it
            b[100] = 0x0D;                       // table b-tree leaf, no cells
            b[105] = 0x10; b[106] = 0x00;        // cell content starts at the end of the page
            return b;
        }

        private static int RandomCounter()
        {
            var bytes = RandomBytes(4);
            return (int)((BitConverter.ToUInt32(bytes, 0) % 1000000u) + 1u);
        }

        private static string FillTemplate(string template)
        {
            var text = new StringBuilder(template.Length + 32);
            var at = 0;
            while (true)
            {
                var hit = template.IndexOf(RandToken, at, StringComparison.Ordinal);
                if (hit < 0) break;
                text.Append(template, at, hit - at).Append(RandomAlphanumerics(RandLength));
                at = hit + RandToken.Length;
            }
            return text.Append(template, at, template.Length - at).ToString();
        }

        private static string RandomAlphanumerics(int count)
        {
            var chars = new char[count];
            var filled = 0;
            var buffer = new byte[count * 2];
            using var rng = RandomNumberGenerator.Create();
            while (filled < count)
            {
                rng.GetBytes(buffer);
                foreach (var x in buffer)
                {
                    if (x >= 248) continue;   // 248 = 4 * 62: keeps every character equally likely
                    chars[filled++] = Alphanumerics[x % Alphanumerics.Length];
                    if (filled == count) break;
                }
            }
            return new string(chars);
        }

        private static byte[] RandomBytes(int count)
        {
            var bytes = new byte[count];
            using var rng = RandomNumberGenerator.Create();
            rng.GetBytes(bytes);
            return bytes;
        }

        private static void WriteBigEndian(byte[] b, int at, int value)
        {
            b[at] = (byte)(value >> 24); b[at + 1] = (byte)(value >> 16); b[at + 2] = (byte)(value >> 8); b[at + 3] = (byte)value;
        }
    }
}
