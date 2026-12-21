using System;
using System.Globalization;
using System.Linq;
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

        public static byte[] Create(DecoySpec spec) => Create(spec, DateTime.UtcNow);

        /// <param name="nowUtc">The "now" the {unix} and {date} placeholders look back from.</param>
        public static byte[] Create(DecoySpec spec, DateTime nowUtc)
        {
            switch (spec.Content)
            {
                case Sqlite: return EmptySqliteDatabase();
                case Text: return Utf8NoBom.GetBytes(FillTemplate(PickTemplate(spec), nowUtc));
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

        private const string UnixToken = "{unix}";
        private const string DateToken = "{date}";
        private const string DigitToken = "{n}";
        private const int LookBackDays = 730;

        /// <summary>One of the spec's texts (<see cref="DecoySpec.Text"/> and <see cref="DecoySpec.Texts"/>), at random: no fixed string betrays the decoys.</summary>
        private static string PickTemplate(DecoySpec spec)
        {
            var candidates = new System.Collections.Generic.List<string>();
            if (!string.IsNullOrEmpty(spec.Text)) candidates.Add(spec.Text);
            candidates.AddRange(spec.Texts.Where(t => !string.IsNullOrEmpty(t)));
            return candidates.Count == 0 ? "" : candidates[RandomBelow(candidates.Count)];
        }

        private static string FillTemplate(string template, DateTime nowUtc)
        {
            var text = new StringBuilder(template.Length + 32);
            var at = 0;
            while (at < template.Length)
            {
                var open = template.IndexOf('{', at);
                if (open < 0) break;
                text.Append(template, at, open - at);
                at = open;
                if (StartsWith(template, at, RandToken)) { text.Append(RandomAlphanumerics(RandLength)); at += RandToken.Length; }
                else if (StartsWith(template, at, UnixToken)) { text.Append(RandomUnixTime(nowUtc).ToString(CultureInfo.InvariantCulture)); at += UnixToken.Length; }
                else if (StartsWith(template, at, DateToken)) { text.Append(RandomMoment(nowUtc).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)); at += DateToken.Length; }
                else if (StartsWith(template, at, DigitToken)) { text.Append((char)('1' + RandomBelow(9))); at += DigitToken.Length; }
                else { text.Append('{'); at++; }   // JSON braces and the like
            }
            return text.Append(template, at, template.Length - at).ToString();
        }

        private static bool StartsWith(string text, int at, string token) => string.CompareOrdinal(text, at, token, 0, token.Length) == 0;

        // A random moment between two years ago and now.
        private static DateTime RandomMoment(DateTime nowUtc) => nowUtc.AddSeconds(-RandomBelow(LookBackDays * 86400));

        private static long RandomUnixTime(DateTime nowUtc) => (long)(RandomMoment(nowUtc).ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;

        /// <summary>A uniformly random number from 0 to <paramref name="limit"/> - 1 (no modulo bias).</summary>
        internal static int RandomBelow(int limit)
        {
            if (limit <= 1) return 0;
            var bytes = new byte[4];
            var ceiling = uint.MaxValue - (uint.MaxValue % (uint)limit);
            using var rng = RandomNumberGenerator.Create();
            while (true)
            {
                rng.GetBytes(bytes);
                var value = BitConverter.ToUInt32(bytes, 0);
                if (value < ceiling) return (int)(value % (uint)limit);
            }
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
