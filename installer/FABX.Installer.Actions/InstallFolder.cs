using System;
using System.IO;
using System.Text.RegularExpressions;

namespace Fabx.Installer.Actions
{
    /// <summary>
    /// The folder the uninstall runs <c>FABX.Service.exe</c> from, as SYSTEM. A path that is not fully qualified would be searched
    /// through the process search path (and the current folder) by CreateProcess: never run one. Without a usable folder from
    /// the installer, the default install folder under Program Files is tried; if that has no service either, nothing is run.
    /// </summary>
    internal static class InstallFolder
    {
        public const string ServiceExe = "FABX.Service.exe";
        private static readonly Regex FullyQualified = new(@"^([A-Za-z]:\\|\\\\[^\\?.])", RegexOptions.Compiled);

        /// <returns>The folder with a trailing backslash, or null when there is no <c>FABX.Service.exe</c> to run (the reason is logged).</returns>
        public static string? Resolve(string? given, Func<string, bool> fileExists, string programFiles, Action<string> log)
        {
            if (Usable(given, fileExists) is { } folder) return folder;
            log($"The install folder from the installer is not usable ('{given}'): it is missing, not a full path, or has no {ServiceExe}");
            if (!string.IsNullOrWhiteSpace(programFiles) && Usable(Path.Combine(programFiles, "FABX"), fileExists) is { } fallback)
            {
                log("Using the default install folder " + fallback);
                return fallback;
            }
            log($"No {ServiceExe} found in the default install folder either: nothing is run");
            return null;
        }

        private static string? Usable(string? folder, Func<string, bool> fileExists)
        {
            if (string.IsNullOrWhiteSpace(folder) || !FullyQualified.IsMatch(folder!.Trim())) return null;
            try
            {
                var full = Path.GetFullPath(folder.Trim()).TrimEnd('\\') + "\\";
                return fileExists(full + ServiceExe) ? full : null;
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException) { return null; }
        }
    }
}
