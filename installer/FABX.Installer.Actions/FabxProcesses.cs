using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Fabx.Installer.Actions
{
    /// <summary>
    /// The programs of FABX that run from the install folder (any session): the tray, the approval helper and the fake stealer
    /// are ended so no file is in use and the uninstall or upgrade needs no restart.
    /// </summary>
    internal static class FabxProcesses
    {
        internal static readonly string[] Names = { "FABX.Tray", "FABX.Approve", "FABX.FakeStealer" };

        private const uint ProcessTerminate = 0x0001;
        private const uint ProcessQueryLimitedInformation = 0x1000;
        private const uint Synchronize = 0x00100000;
        private const uint WaitTimeoutMs = 5000;

        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateProcess(IntPtr process, uint exitCode);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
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

        /// <summary>Ends every program of <see cref="Names"/> whose image is inside <paramref name="folder"/>; returns how many.</summary>
        public static int EndAllIn(string folder, Action<string> log)
        {
            var ended = 0;
            foreach (var name in Names)
            {
                foreach (var process in Process.GetProcessesByName(name))
                {
                    var pid = process.Id;
                    process.Dispose();
                    if (EndIfInside(pid, name, folder, log)) ended++;
                }
            }
            return ended;
        }

        /// <summary>
        /// One handle for everything: the image path is read from it and the very same handle terminates, so a process id that was
        /// reused by another program meanwhile is never ended (the handle keeps pointing at the process it was opened on).
        /// </summary>
        private static bool EndIfInside(int pid, string name, string folder, Action<string> log)
        {
            var handle = OpenProcess(ProcessQueryLimitedInformation | ProcessTerminate | Synchronize, false, pid);
            if (handle == IntPtr.Zero) return false;   // gone, or not ours to open
            try
            {
                var buffer = new StringBuilder(1024);
                var size = buffer.Capacity;
                if (!QueryFullProcessImageNameW(handle, 0, buffer, ref size) || !IsInside(buffer.ToString(), folder)) return false;
                if (!TerminateProcess(handle, 1))
                {
                    log($"Could not end {name}.exe (PID {pid}): error {Marshal.GetLastWin32Error()}");
                    return false;
                }
                WaitForSingleObject(handle, WaitTimeoutMs);
                log($"Ended {name}.exe (PID {pid})");
                return true;
            }
            finally { CloseHandle(handle); }
        }
    }
}
