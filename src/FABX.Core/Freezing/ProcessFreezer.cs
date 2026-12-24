using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using static Fabx.Core.Native.NativeMethods;

namespace Fabx.Core.Freezing
{
    /// <summary>Freezes (suspends every thread of) a process and thaws it again. Never throws.</summary>
    public static class ProcessFreezer
    {
        /// <summary>How far two readings of a process's start time may differ and still be the same process (shared with the engine).</summary>
        internal static readonly TimeSpan SameStartTolerance = TimeSpan.FromSeconds(1);

        private static readonly int CurrentPid = Process.GetCurrentProcess().Id;

        private static readonly string WindowsExplorer =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

        /// <summary>
        /// Last line of defence, whatever the caller decided: Idle, System, FABX itself, processes Windows
        /// marks as critical (freezing one hangs the PC) and the real desktop shell are never frozen.
        /// Only the process that started at <paramref name="startUtc"/> (within a second), checked on the very handle that
        /// suspends it: a reused PID is never touched (false), like <see cref="Kill"/> and <see cref="ResumeFully"/>.
        /// </summary>
        public static bool Suspend(int pid, DateTime startUtc)
        {
            if (pid <= 4 || pid == CurrentPid) return false;
            using var handle = OpenProcess(PROCESS_SUSPEND_RESUME | PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (handle.IsInvalid || !StartedAt(handle, startUtc)) return false;
            if (IsProtectedFromFreezing(handle)) return false;
            // Held first: a thread that Windows makes between the two is stopped too.
            FreezeHold.Add(pid);
            if (NtSuspendProcess(handle) >= 0) return true;
            FreezeHold.Remove(pid);
            return false;
        }

        /// <summary>Undoes one <see cref="Suspend"/>. Thawing is always allowed.</summary>
        public static bool Resume(int pid)
        {
            if (pid <= 4 || pid == CurrentPid) return false;
            FreezeHold.Remove(pid);
            using var handle = OpenProcess(PROCESS_SUSPEND_RESUME, false, pid);
            if (handle.IsInvalid) return false;
            return NtResumeProcess(handle) >= 0;
        }

        /// <summary>
        /// Thaws a process whatever its suspend counts: resumes until no thread is left suspended (64 times at most).
        /// True also when the process has already exited; false when it cannot be told that every thread is running.
        /// Only if the process is the one that started at <paramref name="startUtc"/> (within a second), checked on the very
        /// handle that resumes it: a reused PID is never touched (false).
        /// </summary>
        public static bool ResumeFully(int pid, DateTime startUtc)
        {
            if (pid <= 4 || pid == CurrentPid) return false;
            using var handle = OpenProcess(PROCESS_SUSPEND_RESUME | PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (handle.IsInvalid || !StartedAt(handle, startUtc)) return false;
            FreezeHold.RemoveAll(pid);
            for (var i = 0; i < 64; i++)
            {
                if (NtResumeProcess(handle) < 0) return HasExited(handle);
                if (SuspendCounts(pid) is not { } counts) return HasExited(handle);
                if (counts.All(c => c == 0)) return true;
            }
            return false;
        }

        /// <summary>
        /// The CPU cycles the process has used, if it is alive and is the one that started at <paramref name="startUtc"/>; null if it is not.
        /// <see cref="ulong.MaxValue"/> when they cannot be read.
        /// </summary>
        internal static ulong? CyclesOf(int pid, DateTime startUtc)
        {
            if (pid <= 4 || pid == CurrentPid) return null;
            using var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (handle.IsInvalid || !StartedAt(handle, startUtc) || HasExited(handle)) return null;
            return QueryProcessCycleTime(handle, out var cycles) ? cycles : ulong.MaxValue;
        }

        /// <summary>Whether every thread of the process is suspended (a thread whose count cannot be read does not count).</summary>
        public static bool IsFrozen(int pid) =>
            SuspendCounts(pid) is { Count: > 0 } counts && counts.All(c => c is > 0 and < uint.MaxValue);

        /// <summary>Whether the process behind the handle started at that time (within a second).</summary>
        private static bool StartedAt(SafeProcessHandle handle, DateTime startUtc) =>
            GetProcessTimes(handle, out var creation, out _, out _, out _)
            && (DateTime.FromFileTimeUtc(creation) - startUtc).Duration() <= SameStartTolerance;

        private static bool HasExited(SafeProcessHandle handle) =>
            GetExitCodeProcess(handle, out var code) && code != STILL_ACTIVE;

        /// <summary>
        /// Ends the process (exit code 1) and waits up to 5 seconds for it to be gone: its exe cannot be moved while the
        /// process holds it. True only when it has ended. Only if it is the process that started at <paramref name="startUtc"/>
        /// (within a second), checked on the very handle that kills it. Same last line of defence as <see cref="Suspend"/>: never Idle,
        /// System, FABX itself, a critical process or the real desktop shell.
        /// </summary>
        public static bool Kill(int pid, DateTime startUtc)
        {
            if (pid <= 4 || pid == CurrentPid) return false;
            using var handle = OpenProcess(PROCESS_TERMINATE | PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE, false, pid);
            if (handle.IsInvalid || !StartedAt(handle, startUtc)) return false;
            if (IsProtectedFromFreezing(handle)) return false;
            if (!TerminateProcess(handle, 1)) return false;
            var ended = WaitForSingleObject(handle, 5000) == 0;   // a held process ends just the same
            if (ended) FreezeHold.RemoveAll(pid);
            return ended;
        }

        /// <summary>Whether FABX refuses to freeze or kill this process (critical, the real explorer, or unreadable). Only queries it.</summary>
        internal static bool IsProtected(int pid)
        {
            using var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            return handle.IsInvalid || IsProtectedFromFreezing(handle);
        }

        /// <summary>The suspend count of every thread of the process; null when the threads cannot be listed. One that cannot be read is <see cref="uint.MaxValue"/> (unknown).</summary>
        private static List<uint>? SuspendCounts(int pid)
        {
            if (ThreadsOf(new[] { pid }) is not { } threads) return null;
            var counts = new List<uint>();
            foreach (var id in threads[pid])
            {
                var thread = OpenThread(THREAD_QUERY_LIMITED_INFORMATION, false, id);
                if (thread == IntPtr.Zero) { counts.Add(uint.MaxValue); continue; }
                try { counts.Add(SuspendCountOf(thread) ?? uint.MaxValue); }
                finally { CloseHandle(thread); }
            }
            return counts;
        }

        internal static uint? SuspendCountOf(IntPtr thread) =>
            NtQueryInformationThread(thread, ThreadSuspendCount, out var count, sizeof(uint), out _) == 0 ? count : null;

        /// <summary>
        /// The thread ids of each process; null when they cannot be listed. Windows only lists the threads of the whole PC (thousands), so
        /// ask once for all the processes.
        /// </summary>
        internal static Dictionary<int, List<uint>>? ThreadsOf(IReadOnlyCollection<int> pids)
        {
            var snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPTHREAD, 0);
            if (snapshot == InvalidHandleValue) return null;
            try
            {
                var all = pids.Distinct().ToDictionary(pid => pid, _ => new List<uint>());
                var entry = new THREADENTRY32 { dwSize = (uint)Marshal.SizeOf<THREADENTRY32>() };
                if (!Thread32First(snapshot, ref entry)) return null;
                do
                {
                    if (all.TryGetValue((int)entry.th32OwnerProcessID, out var threads)) threads.Add(entry.th32ThreadID);
                } while (NextThread(snapshot, ref entry));
                return all;
            }
            finally { CloseHandle(snapshot); }
        }

        private static bool NextThread(IntPtr snapshot, ref THREADENTRY32 entry)
        {
            entry.dwSize = (uint)Marshal.SizeOf<THREADENTRY32>();
            return Thread32Next(snapshot, ref entry);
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
