using System;
using System.Linq;
using System.Text;
using Fabx.Core.Config;
using Fabx.Core.Rules;
using Xunit;

namespace Fabx.Core.Tests
{
    public class FuzzCommandLineTests
    {
        private static readonly FabxConfig Config = FabxConfig.SafeDefault();
        private static readonly string[] Flags = { "remote-debugging-port", "remote-debugging-pipe", "headless", "marionette" };
        private const string Exe = "\"C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe\"";

        private static bool Debug(string line) => ProcessRules.IsBrowserDebugLaunch(Config, line);

        private static string Mixed(Random r, string s) => new string(s.Select(c => r.Next(2) == 0 ? char.ToUpperInvariant(c) : c).ToArray());

        /// <summary>One argument, written in one of the ways Windows splits back into <paramref name="argument"/> (no quotes or trailing backslash in it).</summary>
        private static string Quoted(Random r, string argument)
        {
            var blank = argument.IndexOfAny(new[] { ' ', '\t' }) >= 0;
            switch (r.Next(4))
            {
                case 0 when !blank: return argument;
                case 1 when !blank:
                    // quotes around one piece of it, or an empty pair in the middle
                    var from = r.Next(argument.Length + 1);
                    var to = from + r.Next(argument.Length - from + 1);
                    return argument.Substring(0, from) + "\"" + argument.Substring(from, to - from) + "\"" + argument.Substring(to);
                default: return "\"" + argument + "\"";
            }
        }

        /// <summary>A spelling of a debug switch that Chromium takes as that switch.</summary>
        private static string Spelling(Random r, string name)
        {
            var text = r.Pick("--", "-", "/") + Mixed(r, name) + r.Pick("", "=9222", "=0", "=", "=new", "=a=b", "=con espacio", "=ñ");
            // Chromium trims each argument before reading it.
            if (r.Next(5) == 0) text = r.Pick(" ", "  ", "\t") + text;
            if (r.Next(5) == 0) text += r.Pick(" ", "\t");
            return Quoted(r, text);
        }

        private static string Ordinary(Random r) => r.Pick(
            "https://example.org/?a=--headless&b=--type=renderer", "\"C:\\Mis cosas\\año --headless.html\"", "--profile-directory=Default", "-new-window",
            "--user-data-dir=C:\\temp\\perfil", "--user-data-dir=\"C:\\Users\\José Núñez\\x y\"", "--app=https://x.invalid/--remote-debugging-port",
            "--headless-not", "--remote-debugging-ports=1", "remote-debugging-port=9222", "---headless", "\"\"", "--", "--enable-features=a,b", "--typeahead=1");

        private static string Line(Random r, params string[] arguments)
        {
            var line = new StringBuilder(r.Next(8) == 0 ? "chrome.exe" : Exe);
            foreach (var a in arguments) line.Append(r.Pick(" ", "  ", "\t", " \t ")).Append(a);
            if (r.Next(6) == 0) line.Append(r.Pick(" ", "\t", "   "));
            return line.ToString();
        }

        [Fact]
        public void Equivalent_spellings_of_a_debug_switch_give_the_same_verdict()
        {
            Fuzz.ForEachSeed(new[] { 1, 2, 3, 4, 5 }, (r, input) =>
            {
                for (var i = 0; i < 500; i++)
                {
                    var name = r.Pick(Flags);
                    var before = Enumerable.Range(0, r.Next(4)).Select(_ => Ordinary(r)).Where(a => a != "--");
                    var after = Enumerable.Range(0, r.Next(4)).Select(_ => Ordinary(r));
                    var switches = Enumerable.Range(0, r.Pick(1, 1, 1, 2, 3)).Select(_ => Spelling(r, name));
                    var line = Line(r, before.Concat(switches).Concat(after).ToArray());
                    input(line);
                    Assert.True(Debug(line), "not seen");
                }
            });
        }

        [Fact]
        public void Ordinary_arguments_are_not_a_debug_launch()
        {
            Fuzz.ForEachSeed(new[] { 11, 12, 13 }, (r, input) =>
            {
                for (var i = 0; i < 500; i++)
                {
                    var line = Line(r, Enumerable.Range(0, r.Next(8)).Select(_ => Ordinary(r)).ToArray());
                    input(line);
                    Assert.False(Debug(line), "taken for a debug launch");
                }
            });
        }

        /// <summary>
        /// Chromium is a child process only when its last <c>type</c> switch has a value, trims every argument and reads no
        /// switch after "--": none of these may hide a debug switch.
        /// </summary>
        [Theory]
        [InlineData("\" --remote-debugging-port=9222\"", true)]
        [InlineData("\"\t--headless \"", true)]
        [InlineData("--type --remote-debugging-port=9222", true)]
        [InlineData("--type= --remote-debugging-port=9222", true)]
        [InlineData("--type=renderer --type= --headless", true)]
        [InlineData("--remote-debugging-port=9222 -- --type=renderer", true)]
        [InlineData("--type=renderer --remote-debugging-port=9222", false)]
        [InlineData("--headless --type=gpu-process", false)]
        [InlineData("--type= --type=renderer --headless", false)]
        [InlineData("\" --type=renderer\" --headless", false)]
        public void Child_process_marker_and_blanks(string arguments, bool debug) => Assert.Equal(debug, Debug(Exe + " " + arguments));

        [Fact]
        public void Random_and_truncated_lines_never_throw()
        {
            const string alphabet = "-/= \t\"\\abehlnoprstuy.:ñ{}*?|<>\0\r\n\u00A0\u202E\uD800\uDC00";
            string Noise(Random r, int length) => new string(Enumerable.Range(0, length).Select(_ => alphabet[r.Next(alphabet.Length)]).ToArray());
            Fuzz.ForEachSeed(new[] { 21, 22, 23 }, (r, input) =>
            {
                for (var i = 0; i < 600; i++)
                {
                    var full = Line(r, Spelling(r, r.Pick(Flags)), Ordinary(r), "--type=renderer");
                    var line = r.Next(5) switch
                    {
                        0 => Noise(r, r.Next(200)),
                        1 => full.Substring(0, r.Next(full.Length + 1)),
                        2 => Exe + " " + Noise(r, r.Next(300)),
                        3 => Exe + " " + string.Concat(Enumerable.Repeat(r.Pick("--headless ", "\"", "\\", "\\\"", " -", "--type= ", "a "), r.Next(500))),
                        _ => r.Pick("", " ", "\0", "\"", "\t\t", Exe, "--headless"),
                    };
                    input(line);
                    Debug(line);
                }
                // The longest command line Windows allows, and one well past it.
                foreach (var length in new[] { 32767, 200_000 })
                {
                    const string tail = " --headless";
                    var longLine = Exe + " " + new string(r.Pick('a', ' ', '-'), length - Exe.Length - 1 - tail.Length) + tail;
                    input(longLine);
                    Assert.True(Debug(longLine));
                    Debug(Exe + " " + new string(r.Pick('"', '\\', '='), length));
                }
            });
            Assert.False(Debug(""));
            Assert.False(ProcessRules.IsBrowserDebugLaunch(Config, null));
        }
    }
}
