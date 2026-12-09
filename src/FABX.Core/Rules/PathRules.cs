using System;
using System.IO;
using System.Linq;

namespace Fabx.Core.Rules
{
    public static class PathRules
    {
        // Folders under Windows that any user can write to: a program dropped there is as suspect
        // as one in Downloads.
        private static readonly string[] WritableUnderWindows =
        {
            @"Temp", @"Tasks", @"tracing", @"System32\Tasks", @"SysWOW64\Tasks", @"System32\spool\drivers\color",
            @"System32\spool\PRINTERS", @"System32\spool\SERVERS", @"Registration\CRMLog", @"System32\com\dmp", @"SysWOW64\com\dmp",
            @"System32\FxsTmp", @"SysWOW64\FxsTmp", @"debug\WIA", @"System32\Microsoft\Crypto\RSA\MachineKeys",
        };

        private static readonly string[] Protected = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        }.Where(p => p.Length > 0).Select(WithSlash).ToArray();

        private static readonly string[] Writable =
            WritableUnderWindows.Select(w => WithSlash(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), w))).ToArray();

        /// <summary>
        /// True unless the file is under the Windows folder or Program Files (which only administrators
        /// can write to). ProgramData, other drives and an empty or unreadable path count as writable.
        /// </summary>
        public static bool IsUserWritable(string imagePath)
        {
            if (string.IsNullOrWhiteSpace(imagePath)) return true;
            string full;
            try { full = Path.GetFullPath(imagePath); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException) { return true; }

            if (Writable.Any(w => full.StartsWith(w, StringComparison.OrdinalIgnoreCase))) return true;
            return !Protected.Any(p => full.StartsWith(p, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Under the Windows folder and not in one of its user-writable subfolders: only administrators
        /// can have put a file there.
        /// </summary>
        public static bool IsProtectedWindowsPath(string imagePath)
        {
            if (string.IsNullOrWhiteSpace(imagePath) || IsUserWritable(imagePath)) return false;
            try { return Path.GetFullPath(imagePath).StartsWith(WindowsFolder, StringComparison.OrdinalIgnoreCase); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException) { return false; }
        }

        /// <summary>Whether <paramref name="path"/> is inside <paramref name="folder"/> (not the folder itself): case-insensitive, whole folder names only.</summary>
        public static bool IsInsideFolder(string path, string folder)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(folder)) return false;
            try { return Path.GetFullPath(path).StartsWith(WithSlash(Path.GetFullPath(folder)), StringComparison.OrdinalIgnoreCase); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException) { return false; }
        }

        /// <summary>
        /// Whether a program folder may be approved for internet as a whole: only an application folder inside a profile's
        /// AppData (Local, Roaming or LocalLow, then the app's folder, or deeper). Never Temp, never AppData\Local\Programs
        /// itself (an app inside it is fine), never at or below a Microsoft folder of AppData (Start Menu\Programs\Startup
        /// lives there) or AppData\Local\Packages, never under OneDrive, never anything outside a profile's AppData
        /// (ProgramData, Public, Desktop, Documents, Downloads, drive roots, other drives, Windows). A path that cannot be
        /// normalized, or is a drive root, is not approvable.
        /// </summary>
        public static bool IsFolderApprovable(string folder, System.Collections.Generic.IReadOnlyList<Fabx.Core.Config.UserProfile> profiles)
        {
            string mine;
            try
            {
                if (string.IsNullOrWhiteSpace(folder)) return false;
                var full = Path.GetFullPath(folder);
                // Never trimmed before this: "C:" without its backslash means the current directory of the drive.
                var root = Path.GetPathRoot(full);
                if (string.IsNullOrEmpty(root) || string.Equals(WithSlash(full), WithSlash(root), StringComparison.OrdinalIgnoreCase)) return false;
                mine = WithSlash(full);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException) { return false; }
            if (mine.Split((char)92).Any(part => part.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase))) return false;

            foreach (var profile in profiles)
            {
                string appData;
                try { appData = WithSlash(Path.GetFullPath(Path.Combine(profile.ProfileDir, "AppData"))); }
                catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException) { continue; }
                // Compared as text, both ending in a backslash: the folder itself and everything below it.
                bool AtOrBelow(params string[] relative) =>
                    mine.StartsWith(appData + string.Join(@"\", relative) + @"\", StringComparison.OrdinalIgnoreCase);
                if (AtOrBelow("Local", "Temp") || AtOrBelow("Local", "Packages")
                    || AtOrBelow("Local", "Microsoft") || AtOrBelow("Roaming", "Microsoft") || AtOrBelow("LocalLow", "Microsoft")) continue;
                if (string.Equals(mine, appData + @"Local\Programs\", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var area in new[] { "Local", "Roaming", "LocalLow" })
                {
                    var below = appData + area + @"\";   // strictly inside: longer than the area folder itself
                    if (mine.Length > below.Length && mine.StartsWith(below, StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            return false;
        }

        private static readonly string WindowsFolder = WithSlash(Environment.GetFolderPath(Environment.SpecialFolder.Windows));

        private static string WithSlash(string path) => path.EndsWith(@"\", StringComparison.Ordinal) ? path : path + @"\";
    }
}
