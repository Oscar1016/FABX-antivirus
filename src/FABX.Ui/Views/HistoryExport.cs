using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Fabx.Core.Engine;

namespace Fabx.Ui
{
    /// <summary>
    /// Writes the history as CSV for the user to keep or share. Exporting is always the user's decision; the user name is
    /// hidden: the profile folder (<c>C:\Users\xia</c>) and any other path part equal to the name become <c>%USERNAME%</c>.
    /// </summary>
    public static class HistoryExport
    {
        public const string UserNamePlaceholder = "%USERNAME%";

        public static void Write(IEnumerable<HistoryEntry> entries, TextWriter writer, string userName, string profilesRoot, Texts? texts = null)
        {
            var t = texts ?? Texts.Current;
            WriteRow(writer, t.ColDate, t.ColWhat, t.ColProgram, t.ColResource);
            foreach (var e in entries)
                WriteRow(writer,
                    Fmt.LocalDateTime(e.TimeUtc),
                    Anonymize(Neutralize(e.Reason), userName, profilesRoot),
                    Anonymize(Neutralize(e.ImagePath), userName, profilesRoot),
                    Anonymize(Neutralize(e.Resource), userName, profilesRoot));
            writer.Flush();
        }

        public static void WriteFile(string path, IEnumerable<HistoryEntry> entries, string userName, string profilesRoot, Texts? texts = null)
        {
            using var writer = new StreamWriter(path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));   // BOM: Excel reads accents
            Write(entries, writer, userName, profilesRoot, texts);
        }

        internal static string Anonymize(string? text, string userName, string profilesRoot)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrWhiteSpace(userName)) return text ?? "";
            var name = Regex.Escape(userName.Trim());
            var result = text!;
            if (!string.IsNullOrWhiteSpace(profilesRoot))
            {
                var prefix = Regex.Escape(profilesRoot.TrimEnd('\\', '/')) + @"[\\/]" + name + @"(?!\w)";
                result = Regex.Replace(result, prefix, UserNamePlaceholder, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
            return Regex.Replace(result, @"(?<=[\\/])" + name + @"(?!\w)", UserNamePlaceholder, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        /// <summary>A cell that starts like a formula would run in a spreadsheet: an apostrophe makes it plain text.</summary>
        private static string Neutralize(string? s) =>
            !string.IsNullOrEmpty(s) && "=+-@\t\r".IndexOf(s![0]) >= 0 ? "'" + s : s ?? "";

        private static void WriteRow(TextWriter w, params string[] cells)
        {
            for (var i = 0; i < cells.Length; i++)
            {
                if (i > 0) w.Write(',');
                w.Write(Quote(cells[i]));
            }
            w.Write("\r\n");
        }

        private static string Quote(string s) =>
            s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }
}
