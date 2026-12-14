using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Fabx.Installer.Actions
{
    /// <summary>The tray and the approval helper that run from the install folder (any session): they are ended so no file is in use.</summary>
    internal static class FabxProcesses
    {
        private static readonly string[] Names = { "FABX.Tray", "FABX.Approve" };
        private const uint ProcessQueryLimitedInformation = 0x1000;

        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageNameW(IntPtr process, int flags, StringBuilder path, ref int size);

        /// <summary>Whether <paramref name="path"/> is a file inside <paramref name="folder"/> (any depth; case-insensitive; no prefix tricks like "FABX-evil").</summary>
        public static bool IsInside(string? path, string? folder)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(folder)) return false;
            try
            {
                var root = System.IO.Path.GetFullPath(folder!).TrimEnd('\\') + "\\";
                var full = System.IO.Path.GetFullPath(path!);
                return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is System.IO.PathTooLongException) { return false; }
        }

        /// <summary>Ends every FABX.Tray.exe and FABX.Approve.exe whose image is inside <paramref name="folder"/>; returns how many.</summary>
        public static int EndAllIn(string folder, Action<string> log)
        {
            var ended = 0;
            foreach (var name in Names)
            {
                foreach (var process in Process.GetProcessesByName(name))
                {
                    using (process)
                    {
                        try
                        {
                            var image = ImagePath(process.Id);
                            if (!IsInside(image, folder)) continue;
                            process.Kill();
                            process.WaitForExit(5000);
                            ended++;
                            log($"Ended {name}.exe (PID {process.Id})");
                        }
                        catch (Exception e) when (e is InvalidOperationException || e is System.ComponentModel.Win32Exception || e is NotSupportedException)
                        {
                            log($"Could not end {name}.exe (PID {process.Id}): {e.Message}");
                        }
                    }
                }
            }
            return ended;
        }

        private static string? ImagePath(int pid)
        {
            var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (handle == IntPtr.Zero) return null;
            try
            {
                var buffer = new StringBuilder(1024);
                var size = buffer.Capacity;
                return QueryFullProcessImageNameW(handle, 0, buffer, ref size) ? buffer.ToString() : null;
            }
            finally { CloseHandle(handle); }
        }
    }
}
