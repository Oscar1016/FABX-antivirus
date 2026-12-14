using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Fabx.Core.Engine;

namespace Fabx.Ui
{
    /// <summary>
    /// Writes the history as CSV for the user to keep or share (always the user's decision). The cells are the text the list
    /// shows. The user name is hidden: every <c>&lt;profiles root&gt;\&lt;folder&gt;</c> (any user's profile, except Public and Default)
    /// becomes <c>&lt;profiles root&gt;\%USERNAME%</c>, and the account name and the profile folder's name (also their 8.3 forms) become
    /// <c>%USERNAME%</c> wherever they appear as whole words.
    /// </summary>
    public static class HistoryExport
    {
        public const string UserNamePlaceholder = "%USERNAME%";

        /// <param name="profileFolderName">Name of the current profile folder when it differs from <paramref name="userName"/>.</param>
        /// <param name="shortNameOf">8.3 form of a folder name under the profiles root, null when there is none (default: ask Windows).</param>
        /// <param name="listProfiles">Names of the folders under the profiles root (default: read the folder).</param>
        public static void Write(IEnumerable<HistoryEntry> entries, TextWriter writer, string userName, string profilesRoot, Texts? texts = null,
            string? profileFolderName = null, Func<string, string?>? shortNameOf = null, Func<IEnumerable<string>>? listProfiles = null)
        {
            var t = texts ?? Texts.Current;
            var privacy = new ExportPrivacy(userName, profilesRoot, profileFolderName, shortNameOf, listProfiles);
            WriteRow(writer, t.ColDate, t.ColWhat, t.ColProgram, t.ColResource);
            foreach (var e in entries)
            {
                // Raw values first (the privacy step must see the real names, hidden characters included); markers go on last.
                WriteRow(writer, Fmt.LocalDateTime(e.TimeUtc),
                    Safe(privacy, string.IsNullOrWhiteSpace(e.Reason) ? e.Verdict : e.Reason), Safe(privacy, e.ImagePath), Safe(privacy, e.Resource));
            }
            writer.Flush();
        }

        public static void WriteFile(string path, IEnumerable<HistoryEntry> entries, string userName, string profilesRoot, Texts? texts = null, string? profileFolderName = null)
        {
            using var writer = new StreamWriter(path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));   // BOM: Excel reads accents
            Write(entries, writer, userName, profilesRoot, texts, profileFolderName);
        }

        private static string Safe(ExportPrivacy privacy, string? raw) =>
            Neutralize(Fmt.Visible(privacy.Apply(string.IsNullOrWhiteSpace(raw) ? Texts.Dash : raw!)));

        /// <summary>A cell that starts like a formula would run in a spreadsheet: an apostrophe makes it plain text.</summary>
        private static string Neutralize(string s) => s.Length > 0 && "=+-@\t\r".IndexOf(s[0]) >= 0 ? "'" + s : s;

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

    /// <summary>The hiding rules of <see cref="HistoryExport"/>, built once per export.</summary>
    internal sealed class ExportPrivacy
    {
        private static readonly string[] KeptProfiles = { "Public", "Default" };
        private const int MinWholeWordLength = 3;   // "a" or "me" as a user name must not rewrite ordinary words

        private readonly Regex? _profilePaths;
        private readonly Regex? _wholeNames;
        private readonly Regex? _shortNames;   // names too short for whole-word matching: only as a path part

        public ExportPrivacy(string userName, string profilesRoot, string? profileFolderName, Func<string, string?>? shortNameOf, Func<IEnumerable<string>>? listProfiles)
        {
            var root = (profilesRoot ?? "").Trim().TrimEnd('\\', '/');
            var current = new List<string>();
            void AddCurrent(string? name) { if (!string.IsNullOrWhiteSpace(name) && !current.Contains(name!.Trim(), StringComparer.OrdinalIgnoreCase)) current.Add(name.Trim()); }
            AddCurrent(userName);
            AddCurrent(profileFolderName);
            var shortOf = shortNameOf ?? (name => ShortName(root, name));
            foreach (var name in current.ToList()) AddCurrent(SafeShort(shortOf, name));

            if (root.Length > 0)
            {
                // Longest first, so "Bob Smith" wins over "Bob"; the generic segment catches the profiles that are not listed.
                var known = current.Concat(SafeList(listProfiles, root))
                    .Where(n => !string.IsNullOrWhiteSpace(n) && !KeptProfiles.Contains(n, StringComparer.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(n => n.Length).Select(Regex.Escape).ToList();
                known.Add(@"[^\\/\s:*?""<>|,;]+");
                _profilePaths = new Regex("(?<root>" + AnySlash(root) + @")(?<sep>[\\/])(?<seg>" + string.Join("|", known) + @")(?![\w~])",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
            var whole = current.Where(n => n.Length >= MinWholeWordLength).OrderByDescending(n => n.Length).Select(Regex.Escape).ToList();
            if (whole.Count > 0)
                _wholeNames = new Regex(@"(?<![\w~])(?:" + string.Join("|", whole) + @")(?![\w~])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            var shortOnes = current.Where(n => n.Length < MinWholeWordLength).Select(Regex.Escape).ToList();
            if (shortOnes.Count > 0)
                _shortNames = new Regex(@"(?<=[\\/])(?:" + string.Join("|", shortOnes) + @")(?![\w~])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        /// <summary>The root as a pattern in which a backslash and a forward slash are the same: Windows accepts both in a path.</summary>
        private static string AnySlash(string root) =>
            string.Join(@"[\\/]", root.Split('\\', '/').Select(Regex.Escape));

        public string Apply(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var result = text;
            if (_profilePaths != null)
                result = _profilePaths.Replace(result, m =>
                    KeptProfiles.Contains(m.Groups["seg"].Value, StringComparer.OrdinalIgnoreCase)
                        ? m.Value
                        : m.Groups["root"].Value + m.Groups["sep"].Value + HistoryExport.UserNamePlaceholder);
            if (_wholeNames != null) result = _wholeNames.Replace(result, HistoryExport.UserNamePlaceholder);
            if (_shortNames != null) result = _shortNames.Replace(result, HistoryExport.UserNamePlaceholder);
            return result;
        }

        private static string? SafeShort(Func<string, string?> shortOf, string name)
        {
            try { return shortOf(name); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        }

        private static IEnumerable<string> SafeList(Func<IEnumerable<string>>? listProfiles, string root)
        {
            try
            {
                var names = new List<string>();
                if (listProfiles != null) names.AddRange(listProfiles());
                else if (Directory.Exists(root)) foreach (var directory in Directory.GetDirectories(root)) names.Add(Path.GetFileName(directory));
                return names.Where(n => !string.IsNullOrEmpty(n)).ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return Enumerable.Empty<string>(); }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetShortPathNameW")]
        private static extern int GetShortPathName(string longPath, StringBuilder shortPath, int size);

        /// <summary>The 8.3 form of <c>root\name</c>'s last part when the folder exists and has one different from its name.</summary>
        private static string? ShortName(string root, string name)
        {
            if (root.Length == 0) return null;
            var full = Path.Combine(root, name);
            if (!Directory.Exists(full)) return null;
            var buffer = new StringBuilder(520);
            if (GetShortPathName(full, buffer, buffer.Capacity) <= 0) return null;
            var leaf = Path.GetFileName(buffer.ToString());
            return string.Equals(leaf, name, StringComparison.OrdinalIgnoreCase) || leaf.IndexOf('~') < 0 ? null : leaf;
        }
    }
}
