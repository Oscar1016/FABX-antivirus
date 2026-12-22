using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Xunit;

namespace Fabx.Core.Tests
{
    /// <summary>
    /// The seeded generator behind the Fuzz*Tests. The seeds are a fixed list, so a run repeats; every failure names
    /// its seed. FABX_FUZZ_SEEDS=&lt;n&gt; runs seeds 1..n instead, to search for longer.
    /// </summary>
    internal static class Fuzz
    {
        public static IEnumerable<int> Seeds(params int[] fixedSeeds) =>
            int.TryParse(Environment.GetEnvironmentVariable("FABX_FUZZ_SEEDS"), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0
                ? Enumerable.Range(1, n) : fixedSeeds;

        /// <summary>Runs <paramref name="body"/> once per seed; any failure comes out with the seed and the input.</summary>
        public static void ForEachSeed(int[] fixedSeeds, Action<Random, Action<string>> body)
        {
            foreach (var seed in Seeds(fixedSeeds))
            {
                var input = "";
                try { body(new Random(seed), s => input = s); }
                catch (Exception e)
                {
                    Assert.Fail($"seed {seed}: {e.GetType().Name}: {e.Message}\ninput: {Show(input)}\n{e.StackTrace}");
                }
            }
        }

        public static string Show(string s)
        {
            var b = new StringBuilder();
            foreach (var c in s.Length > 600 ? s.Substring(0, 300) + "..." + s.Substring(s.Length - 300) : s)
                b.Append(c >= ' ' && c < 127 ? c.ToString() : "\\u" + ((int)c).ToString("x4"));
            return b + $" ({s.Length} chars)";
        }

        public static T Pick<T>(this Random r, params T[] options) => options[r.Next(options.Length)];

        public static byte[] Bytes(this Random r, int length)
        {
            var bytes = new byte[length];
            r.NextBytes(bytes);
            return bytes;
        }

        /// <summary>A few bytes of <paramref name="original"/> changed, removed, inserted or repeated, or the end cut off.</summary>
        public static byte[] Damage(this Random r, byte[] original)
        {
            var bytes = original.ToList();
            for (var times = r.Next(1, 6); times > 0 && bytes.Count > 0; times--)
            {
                var at = r.Next(bytes.Count);
                var run = Math.Min(r.Next(1, 40), bytes.Count - at);
                switch (r.Next(6))
                {
                    case 0: bytes[at] ^= (byte)(1 << r.Next(8)); break;
                    case 1: bytes[at] = r.Pick((byte)'"', (byte)'{', (byte)'}', (byte)'[', (byte)']', (byte)',', (byte)':', (byte)'\\', (byte)0, (byte)'\n', (byte)0xC3, (byte)0xFF, (byte)r.Next(256)); break;
                    case 2: bytes.RemoveRange(at, run); break;
                    case 3: bytes.InsertRange(at, r.Bytes(run)); break;
                    case 4: bytes.InsertRange(at, bytes.GetRange(at, run)); break;
                    default: bytes.RemoveRange(at, bytes.Count - at); break;
                }
            }
            return bytes.ToArray();
        }
    }

    /// <summary>Just enough of a JSON tree to damage a document by its structure: the serializer's own output goes in.</summary>
    internal sealed class Json
    {
        public List<(string? Key, Json Value)>? Items;   // null for a scalar
        public bool IsObject;
        public string Raw = "";                          // a scalar, as written

        public static Json Parse(string text)
        {
            var at = 0;
            return Read(text, ref at);
        }

        private static Json Read(string s, ref int at)
        {
            Skip(s, ref at);
            if (s[at] is '{' or '[')
            {
                var node = new Json { IsObject = s[at] == '{', Items = new List<(string?, Json)>() };
                at++;
                while (true)
                {
                    Skip(s, ref at);
                    if (s[at] is '}' or ']') { at++; return node; }
                    if (s[at] == ',') { at++; continue; }
                    string? key = null;
                    if (node.IsObject)
                    {
                        key = Scalar(s, ref at);
                        Skip(s, ref at);
                        at++;   // ':'
                    }
                    node.Items.Add((key, Read(s, ref at)));
                }
            }
            return new Json { Raw = Scalar(s, ref at) };
        }

        private static string Scalar(string s, ref int at)
        {
            var start = at;
            if (s[at] == '"')
            {
                for (at++; s[at] != '"'; at++) if (s[at] == '\\') at++;
                at++;
            }
            else while (at < s.Length && s[at] is not (',' or '}' or ']' or ':') && !char.IsWhiteSpace(s[at])) at++;
            return s.Substring(start, at - start);
        }

        private static void Skip(string s, ref int at)
        {
            while (at < s.Length && char.IsWhiteSpace(s[at])) at++;
        }

        public override string ToString() =>
            Items is null ? Raw
            : (IsObject ? "{" : "[") + string.Join(",", Items.Select(i => (i.Key is null ? "" : i.Key + ":") + i.Value)) + (IsObject ? "}" : "]");

        /// <summary>Every object and array of the tree, the root included.</summary>
        public IEnumerable<Json> Containers() =>
            Items is null ? Enumerable.Empty<Json>() : new[] { this }.Concat(Items.SelectMany(i => i.Value.Containers()));

        private static readonly string[] Odd =
        {
            "null", "true", "false", "0", "-1", "1.5", "99999999999999999999999999999999", "-9223372036854775809", "1e400", "2147483648",
            "\"\"", "\"x\"", "\"\\u0000\"", "\"\\ud800\"", "\"9999-99-99T99:99:99Z\"", "\"0001-01-01T00:00:00+14:00\"",
            "\"9999-12-31T23:59:59.9999999-14:00\"", "\"\\/Date(99999999999999999)\\/\"", "{}", "[]", "[null]", "[[]]", "{\"__type\":\"x:y\"}", "[1,2,3]",
        };

        /// <summary>
        /// One change by structure: a member removed or repeated, or, when <paramref name="newValues"/>, a value of the wrong
        /// type, an extra member or a value nested very deep.
        /// </summary>
        public void Mutate(Random r, bool newValues)
        {
            var all = Containers().Where(c => c.Items!.Count > 0).ToList();
            if (all.Count == 0) return;
            var target = all[r.Next(all.Count)];
            var at = r.Next(target.Items!.Count);
            var (key, value) = target.Items[at];
            switch (r.Next(newValues ? 5 : 2))
            {
                case 0: target.Items.RemoveAt(at); break;
                case 1: target.Items.Insert(at, (key, value)); break;
                case 2: target.Items[at] = (key, new Json { Raw = r.Pick(Odd) }); break;
                case 3: target.Items.Insert(at, (target.IsObject ? r.Pick("\"__type\"", "\"unknown\"", "\"\"") : null, new Json { Raw = r.Pick(Odd) })); break;
                default:
                    var depth = r.Pick(40, 200, 1000, 1000, 5000);
                    var deep = r.Next(2) == 0
                        ? new string('[', depth) + new string(']', depth)
                        : string.Concat(Enumerable.Repeat("{\"a\":", depth)) + "1" + new string('}', depth);
                    target.Items.Insert(at, (target.IsObject ? r.Pick("\"unknown\"", key!) : null, new Json { Raw = deep }));
                    break;
            }
        }
    }
}
