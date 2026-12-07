using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Win32.SafeHandles;
using static Fabx.Core.Native.NativeMethods;

namespace Fabx.Core.Freezing
{
    /// <summary>Freezes (suspends every thread of) a process and thaws it again. Never throws.</summary>
    public static class ProcessFreezer
    {
        private static readonly int CurrentPid = Process.GetCurrentProcess().Id;

        private static readonly string WindowsExplorer =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

        /// <summary>
        /// Last line of defence, whatever the caller decided: Idle, System, FABX itself, processes Windows
        /// marks as critical (freezing one hangs the PC) and the real desktop shell are never frozen.
        /// </summary>
        public static bool Suspend(int pid)
        {
            if (pid <= 4 || pid == CurrentPid) return false;
            using var handle = OpenProcess(PROCESS_SUSPEND_RESUME | PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (handle.IsInvalid) return false;
            if (IsProtectedFromFreezing(handle)) return false;
            return NtSuspendProcess(handle) >= 0;
        }

        /// <summary>Thawing is always allowed.</summary>
        public static bool Resume(int pid)
        {
            if (pid <= 4 || pid == CurrentPid) return false;
            using var handle = OpenProcess(PROCESS_SUSPEND_RESUME, false, pid);
            if (handle.IsInvalid) return false;
            return NtResumeProcess(handle) >= 0;
        }

        private static bool IsProtectedFromFreezing(SafeProcessHandle handle)
        {
            if (!IsProcessCritical(handle, out var critical) || critical) return true;   // unknown counts as critical
            var buffer = new StringBuilder(32768);
            var size = buffer.Capacity;
            return QueryFullProcessImageName(handle, 0, buffer, ref size)
                && string.Equals(buffer.ToString(), WindowsExplorer, StringComparison.OrdinalIgnoreCase);
        }
    }
}
