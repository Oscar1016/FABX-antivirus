using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Win32.SafeHandles;
using static Fabx.Core.Native.NativeMethods;

namespace Fabx.Core.Freezing
{
    /// <summary>
    /// The second half of a freeze. Suspending a process (NtSuspendProcess) stops the threads it has at that moment, and two things get past it: when
    /// all the workers of its thread pool are busy Windows makes new ones, which run; and any program of the same user can resume it. A
    /// process whose state is changed to "suspended" through a state change object (Windows 11) has neither: it stays frozen, new
    /// threads included, while the object's handle is open. It ends with this process, so the plain suspension is kept too: that one
    /// outlives a restart of the service, and <see cref="FrozenWatch"/> takes the hold again.
    /// <para>While held, every thread's suspend count reads one more than its own.</para>
    /// </summary>
    internal static class FreezeHold
    {
        private sealed class Held
        {
            public Held(SafeProcessHandle process, IntPtr change) { Process = process; Change = change; }
            /// <summary>Kept open, so the PID cannot become another process's meanwhile.</summary>
            public SafeProcessHandle Process { get; }
            public IntPtr Change { get; }
            /// <summary>How many of FABX's suspensions it backs: it ends with the last one.</summary>
            public int Suspensions = 1;
        }

        private static readonly object Gate = new();
        private static readonly Dictionary<int, Held> All = new();
        private static bool _missing;   // a Windows without state change objects: only the suspension is left

        /// <summary>One more suspension of this process. False: it could not be held.</summary>
        public static bool Add(int pid)
        {
            lock (Gate)
            {
                if (All.TryGetValue(pid, out var held)) { held.Suspensions++; return true; }
                return Take(pid);
            }
        }

        /// <summary>Holds a process that was suspended before (by the service that ran before this one).</summary>
        public static bool Ensure(int pid)
        {
            lock (Gate) return All.ContainsKey(pid) || Take(pid);
        }

        /// <summary>One suspension less.</summary>
        public static void Remove(int pid)
        {
            lock (Gate)
                if (All.TryGetValue(pid, out var held) && --held.Suspensions <= 0) End(pid, held);
        }

        /// <summary>However many suspensions there were: it is let go.</summary>
        public static void RemoveAll(int pid)
        {
            lock (Gate)
                if (All.TryGetValue(pid, out var held)) End(pid, held);
        }

        private static bool Take(int pid)
        {
            foreach (var gone in All.Where(h => WaitForSingleObject(h.Value.Process, 0) == 0).ToList()) End(gone.Key, gone.Value);
            if (_missing) return false;
            var process = OpenProcess(PROCESS_SUSPEND_RESUME | PROCESS_SET_INFORMATION | PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE, false, pid);
            if (!process.IsInvalid)
            {
                try
                {
                    if (NtCreateProcessStateChange(out var change, PROCESS_STATE_ALL_ACCESS, IntPtr.Zero, process, 0) >= 0)
                    {
                        if (NtChangeProcessState(change, process, ProcessStateChangeSuspend, IntPtr.Zero, UIntPtr.Zero, 0) >= 0)
                        {
                            All[pid] = new Held(process, change);
                            return true;
                        }
                        CloseHandle(change);
                    }
                }
                catch (EntryPointNotFoundException) { _missing = true; }
            }
            process.Dispose();
            return false;
        }

        private static void End(int pid, Held held)
        {
            All.Remove(pid);
            CloseHandle(held.Change);
            held.Process.Dispose();
        }
    }
}
