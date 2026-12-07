using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Fabx.Core.Config
{
    /// <summary>
    /// Expands the path patterns of the configuration for one user profile.
    /// Tokens: {UserProfile}, {AppData}, {LocalAppData}, {Desktop} (also OneDrive\Desktop when it exists),
    /// and the machine folders {ProgramFiles} and {ProgramFilesX86} (the same for every profile).
    /// A '*' covers one whole segment (folder or file name) and only matches what exists; the last
    /// segment matches files. A pattern without '*' is returned even if the file does not exist yet.
    /// </summary>
    public static class PathPattern
    {
        private static readonly Regex UnknownToken = new Regex(@"\{[A-Za-z]+\}", RegexOptions.CultureInvariant);

        /// <summary>Never throws: unreadable folders are skipped, malformed patterns give nothing.</summary>
        public static IReadOnlyList<string> Expand(string pattern, UserProfile profile)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(pattern)) return result;
            foreach (var path in ReplaceTokens(pattern, profile))
            {
                if (UnknownToken.IsMatch(path)) continue;   // a typo in the configuration, not a path ({GUID} folders are fine)
                try
                {
                    if (path.IndexOf('*') < 0) result.Add(Path.GetFullPath(path));
                    else ExpandStars(path, result);
                }
                catch (Exception e) when (IsPathProblem(e)) { }
            }
            return result;
        }

        /// <summary>The expansion for every profile, without duplicates (an absolute path is one file for all).</summary>
        public static IReadOnlyList<string> ExpandForAll(string pattern, IEnumerable<UserProfile> profiles) =>
            profiles.SelectMany(p => Expand(pattern, p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        private static IEnumerable<string> ReplaceTokens(string pattern, UserProfile profile)
        {
            var dir = profile.ProfileDir;
            var path = Replace(pattern, "{UserProfile}", dir);
            path = Replace(path, "{AppData}", Path.Combine(dir, @"AppData\Roaming"));
            path = Replace(path, "{LocalAppData}", Path.Combine(dir, @"AppData\Local"));
            path = Replace(path, "{ProgramFilesX86}", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
            path = Replace(path, "{ProgramFiles}", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            if (path.IndexOf("{Desktop}", StringComparison.OrdinalIgnoreCase) < 0) return new[] { path };

            var desktops = new List<string> { Replace(path, "{Desktop}", Path.Combine(dir, "Desktop")) };
            var oneDrive = Path.Combine(dir, @"OneDrive\Desktop");
            if (SafeDirectoryExists(oneDrive)) desktops.Add(Replace(path, "{Desktop}", oneDrive));
            return desktops;
        }

        private static string Replace(string text, string token, string value) =>
            Regex.Replace(text, Regex.Escape(token), value.Replace("$", "$$"), RegexOptions.IgnoreCase);

        private static void ExpandStars(string path, List<string> result)
        {
            var segments = path.Split(new[] { '\\', '/' }, StringSplitOptions.None);
            var first = Array.FindIndex(segments, s => s.IndexOf('*') >= 0);
            if (first == 0) return;   // a pattern cannot start with a wildcard
            var prefix = string.Join(@"\", segments, 0, first);
            if (prefix.EndsWith(":", StringComparison.Ordinal)) prefix += @"\";
            Walk(prefix, segments, first, result);
        }

        private static void Walk(string folder, string[] segments, int index, List<string> result)
        {
            if (index == segments.Length)
            {
                if (File.Exists(folder)) result.Add(Path.GetFullPath(folder));
                return;
            }
            var segment = segments[index];
            if (segment.IndexOf('*') < 0)
            {
                Walk(Path.Combine(folder, segment), segments, index + 1, result);
                return;
            }

            var isLast = index == segments.Length - 1;
            IEnumerable<string> entries;
            try
            {
                if (!Directory.Exists(folder)) return;
                // Enumerate everything and match ourselves: Windows' own "*.ldb" also matches "*.ldbx".
                entries = (isLast ? Directory.GetFiles(folder) : Directory.GetDirectories(folder));
            }
            catch (Exception e) when (IsPathProblem(e)) { return; }

            var matcher = SegmentRegex(segment);
            foreach (var entry in entries)
            {
                if (!matcher.IsMatch(Path.GetFileName(entry))) continue;
                if (isLast) result.Add(Path.GetFullPath(entry));
                else Walk(entry, segments, index + 1, result);
            }
        }

        /// <summary>Matches one file or folder name against a segment where '*' stands for any text.</summary>
        internal static Regex SegmentRegex(string segment) =>
            new Regex("^" + Regex.Escape(segment).Replace(@"\*", ".*") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static bool SafeDirectoryExists(string path)
        {
            try { return Directory.Exists(path); }
            catch (Exception e) when (IsPathProblem(e)) { return false; }
        }

        private static bool IsPathProblem(Exception e) =>
            e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException;
    }
}
