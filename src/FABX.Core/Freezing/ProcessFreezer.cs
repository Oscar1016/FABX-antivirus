using System.Diagnostics;
using static Fabx.Core.Native.NativeMethods;

namespace Fabx.Core.Freezing
{
    /// <summary>Freezes (suspends every thread of) a process and thaws it again. Never throws.</summary>
    public static class ProcessFreezer
    {
        public static bool Suspend(int pid) => Apply(pid, suspend: true);

        public static bool Resume(int pid) => Apply(pid, suspend: false);

        private static bool Apply(int pid, bool suspend)
        {
            // Idle, System and FABX itself are never frozen, whatever the caller asks.
            if (pid <= 4 || pid == CurrentPid) return false;
            using var handle = OpenProcess(PROCESS_SUSPEND_RESUME, false, pid);
            if (handle.IsInvalid) return false;
            var status = suspend ? NtSuspendProcess(handle) : NtResumeProcess(handle);
            return status >= 0;
        }

        private static readonly int CurrentPid = Process.GetCurrentProcess().Id;
    }
}
