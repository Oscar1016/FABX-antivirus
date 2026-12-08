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
        /// Whether approving this whole folder would let too much through: it is, or contains, a drive root, %TEMP%, or of
        /// each profile its folder, Desktop, Documents, Downloads, AppData\Roaming, \Local, \LocalLow, \Local\Temp or
        /// \Local\Programs. A path that cannot be normalized counts as too broad.
        /// </summary>
        public static bool IsTooBroadToApprove(string folder, System.Collections.Generic.IReadOnlyList<Fabx.Core.Config.UserProfile> profiles)
        {
            string full;
            try
            {
                if (string.IsNullOrWhiteSpace(folder)) return true;
                full = Path.GetFullPath(folder);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException) { return true; }

            var root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root) || string.Equals(WithSlash(full), WithSlash(root), StringComparison.OrdinalIgnoreCase)) return true;

            var broad = new System.Collections.Generic.List<string>();
            try { broad.Add(Path.GetTempPath()); }
            catch (Exception e) when (e is System.Security.SecurityException or InvalidOperationException) { }
            foreach (var profile in profiles)
            {
                foreach (var sub in new[] { "", "Desktop", "Documents", "Downloads", @"AppData\Roaming", @"AppData\Local", @"AppData\LocalLow", @"AppData\Local\Temp", @"AppData\Local\Programs" })
                    broad.Add(sub.Length == 0 ? profile.ProfileDir : Path.Combine(profile.ProfileDir, sub));
                // AppData itself holds Roaming, Local and LocalLow: containing any of them already counts.
            }
            var mine = WithSlash(full);
            foreach (var item in broad)
            {
                string other;
                try { other = WithSlash(Path.GetFullPath(item)); }
                catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
                // The folder is that path or one above it (contains it).
                if (other.StartsWith(mine, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static readonly string WindowsFolder =WithSlash(Environment.GetFolderPath(Environment.SpecialFolder.Windows));

        private static string WithSlash(string path) => path.EndsWith(@"\", StringComparison.Ordinal) ? path : path + @"\";
    }
}
