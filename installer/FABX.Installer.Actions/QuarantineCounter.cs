using System;
using System.Collections.Generic;
using System.IO;

namespace Fabx.Installer.Actions
{
    internal static class QuarantineCounter
    {
        /// <summary>
        /// The files under <paramref name="folder"/>, recursively, never following a reparse point (a link is not entered nor
        /// counted). Anything that cannot be read counts as 0 for that part; <paramref name="log"/> says what failed.
        /// </summary>
        public static int Count(string folder, Action<string>? log = null)
        {
            try
            {
                if (!Directory.Exists(folder)) return 0;
                if (IsLink(new DirectoryInfo(folder))) return 0;
                // %ProgramData%\FABX itself must not be a link either: what is behind it is not FABX's quarantine
                var parent = Directory.GetParent(folder);
                if (parent != null && parent.Exists && IsLink(parent))
                {
                    log?.Invoke($"{parent.FullName} is a link: the quarantine is not counted");
                    return 0;
                }
                return CountIn(new DirectoryInfo(folder), log);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException)
            {
                log?.Invoke($"Quarantine count failed for {folder}: {e.Message}");
                return 0;
            }
        }

        private static bool IsLink(FileSystemInfo info) => (info.Attributes & FileAttributes.ReparsePoint) != 0;

        private static int CountIn(DirectoryInfo directory, Action<string>? log)
        {
            var count = 0;
            var pending = new Stack<DirectoryInfo>();
            pending.Push(directory);
            while (pending.Count > 0)
            {
                var current = pending.Pop();
                try
                {
                    foreach (var entry in current.EnumerateFileSystemInfos())
                    {
                        if (IsLink(entry)) continue;
                        if (entry is DirectoryInfo sub) pending.Push(sub); else count++;
                    }
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    log?.Invoke($"Quarantine count: cannot read {current.FullName}: {e.Message}");
                }
            }
            return count;
        }
    }
}
