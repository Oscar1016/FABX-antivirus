using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Fabx.Installer.Actions
{
    /// <summary>
    /// What Windows does when the FABX service stops by itself: restart after 5 s, after 30 s, and then every 60 s; the failure
    /// counter goes back to zero after one day. (WiX 5.0.2 writes the MsiServiceConfigFailureActions table with words instead of
    /// numbers, which the Windows Installer validation rejects, and the util extension has one delay for all restarts: so the
    /// installer sets this itself, once the service exists, with ChangeServiceConfig2.)
    /// </summary>
    internal static class ServiceRecovery
    {
        public const string ServiceName = "FABX";
        public const int ResetPeriodSeconds = 24 * 60 * 60;
        public static readonly int[] RestartDelaysMs = { 5000, 30000, 60000 };

        private const int ScActionRestart = 1;
        private const uint ScManagerConnect = 0x0001;
        private const uint ServiceChangeConfig = 0x0002;
        private const uint ServiceStart = 0x0010;
        /// <summary>SC_ACTION_RESTART needs SERVICE_START as well as SERVICE_CHANGE_CONFIG (ChangeServiceConfig2 documentation).</summary>
        internal const uint ServiceAccess = ServiceChangeConfig | ServiceStart;
        private const uint ServiceConfigFailureActions = 2;
        /// <summary>SERVICE_CONFIG_FAILURE_ACTIONS_FLAG: its single BOOL, fFailureActionsOnNonCrashFailures, makes a service that stops with an error exit code (a failed start) count as a failure too.</summary>
        internal const uint ServiceConfigFailureActionsFlag = 4;
        /// <summary>The value of fFailureActionsOnNonCrashFailures: TRUE.</summary>
        internal const int FailureActionsOnNonCrashFailures = 1;

        /// <summary>The SC_ACTION array as Windows reads it: pairs of (type, delay in milliseconds), 32 bits each. The last pair repeats forever.</summary>
        internal static int[] ActionPairs(int[] delaysMs)
        {
            var pairs = new int[delaysMs.Length * 2];
            for (var i = 0; i < delaysMs.Length; i++)
            {
                pairs[2 * i] = ScActionRestart;
                pairs[2 * i + 1] = delaysMs[i];
            }
            return pairs;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ServiceFailureActions
        {
            public int ResetPeriod;
            public IntPtr RebootMsg;
            public IntPtr Command;
            public int Actions;
            public IntPtr ActionsArray;
        }

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenSCManagerW(string? machine, string? database, uint access);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenServiceW(IntPtr manager, string name, uint access);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool ChangeServiceConfig2W(IntPtr service, uint level, IntPtr info);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool CloseServiceHandle(IntPtr handle);

        /// <summary>Sets the recovery of an installed service. Throws <see cref="Win32Exception"/> when Windows refuses.</summary>
        public static void Apply(string serviceName, int[] delaysMs, int resetPeriodSeconds)
        {
            var pairs = ActionPairs(delaysMs);
            var manager = OpenSCManagerW(null, null, ScManagerConnect);
            if (manager == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenSCManager");
            try
            {
                var service = OpenServiceW(manager, serviceName, ServiceAccess);
                if (service == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenService " + serviceName);
                var array = Marshal.AllocHGlobal(pairs.Length * sizeof(int));
                var info = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(ServiceFailureActions)));
                var flag = Marshal.AllocHGlobal(sizeof(int));
                try
                {
                    Marshal.Copy(pairs, 0, array, pairs.Length);
                    Marshal.StructureToPtr(new ServiceFailureActions
                    {
                        ResetPeriod = resetPeriodSeconds,
                        RebootMsg = IntPtr.Zero,
                        Command = IntPtr.Zero,
                        Actions = delaysMs.Length,
                        ActionsArray = array,
                    }, info, false);
                    if (!ChangeServiceConfig2W(service, ServiceConfigFailureActions, info))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "ChangeServiceConfig2 " + serviceName);
                    Marshal.WriteInt32(flag, FailureActionsOnNonCrashFailures);
                    if (!ChangeServiceConfig2W(service, ServiceConfigFailureActionsFlag, flag))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "ChangeServiceConfig2 (flag) " + serviceName);
                }
                finally
                {
                    Marshal.FreeHGlobal(flag);
                    Marshal.FreeHGlobal(info);
                    Marshal.FreeHGlobal(array);
                    CloseServiceHandle(service);
                }
            }
            finally { CloseServiceHandle(manager); }
        }
    }
}
