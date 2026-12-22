using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Fabx.Core.Localization
{
    /// <summary>One message of the catalog (<see cref="Reasons"/>): its stable code and its two templates, with arguments {0}, {1}...</summary>
    public sealed class Template
    {
        internal Template(string code, string es, string en)
        {
            Code = code;
            Es = es;
            En = en;
            var count = 0;
            while (es.Contains("{" + count.ToString(CultureInfo.InvariantCulture) + "}")) count++;
            Count = count;
        }

        public string Code { get; }
        public string Es { get; }
        public string En { get; }
        /// <summary>How many arguments the templates take.</summary>
        public int Count { get; }

        /// <summary>The message with its arguments; one that is itself a <see cref="ReasonText"/> is translated with it.</summary>
        public ReasonText With(params object?[] args)
        {
            if (args.Length != Count) throw new ArgumentException($"{Code} takes {Count} arguments, not {args.Length}", nameof(args));
            return new ReasonText(Code, args.Select(a => a is ReasonText r ? r.ToArg() : Convert.ToString(a, CultureInfo.InvariantCulture) ?? "").ToArray());
        }
    }

    /// <summary>
    /// A message with its arguments, not yet in any language. The Spanish text is what history files and logs keep; code and
    /// arguments travel with it so the tray can say it in the user's language.
    /// </summary>
    public sealed class ReasonText : IEquatable<ReasonText>
    {
        // An argument that starts with this is another message (no file name can hold a control character).
        internal const char Nested = '\u001e';
        internal const char Separator = '\u001f';

        internal ReasonText(string code, string[] args)
        {
            Code = code;
            Args = args;
        }

        public string Code { get; }
        public string[] Args { get; }

        public string Es => Render(spanish: true);
        public string En => Render(spanish: false);

        /// <summary>Spanish for the <c>es</c> language, English for any other.</summary>
        public string In(CultureInfo culture) => Render(Reasons.IsSpanish(culture));

        private string Render(bool spanish) => Reasons.TryRender(Code, Args, spanish, out var text) ? text : Code + " " + string.Join(" ", Args);

        /// <summary>The message as an argument of another one: the code, then every argument with its length.</summary>
        internal string ToArg()
        {
            var sb = new StringBuilder().Append(Nested).Append(Code).Append(Separator);
            foreach (var arg in Args) sb.Append(arg.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(arg);
            return sb.ToString();
        }

        /// <summary>The code and arguments of <see cref="ToArg"/>'s text; false when it is not one.</summary>
        internal static bool TryParse(string text, out string code, out List<string> args)
        {
            code = "";
            args = new List<string>();
            var end = text.IndexOf(Separator);
            if (text.Length == 0 || text[0] != Nested || end < 0) return false;
            code = text.Substring(1, end - 1);
            var i = end + 1;
            while (i < text.Length)
            {
                var colon = text.IndexOf(':', i);
                if (colon < 0 || !int.TryParse(text.Substring(i, colon - i), NumberStyles.None, CultureInfo.InvariantCulture, out var length)
                    || length > text.Length - colon - 1) return false;
                args.Add(text.Substring(colon + 1, length));
                i = colon + 1 + length;
            }
            return true;
        }

        public bool Equals(ReasonText? other) => other is not null && ToArg() == other.ToArg();
        public override bool Equals(object? obj) => Equals(obj as ReasonText);
        public override int GetHashCode() => ToArg().GetHashCode();

        /// <summary>The Spanish text.</summary>
        public override string ToString() => Es;
    }
}
