using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Fabx.Core.Ipc
{
    /// <summary>
    /// Which program a Windows service runs, asked to the service manager. The tray needs it to recognize FABX's service on the
    /// pipe: a standard user may not open a process that runs as SYSTEM, but may ask the service manager (the default rights of a
    /// service let interactive users query its status and configuration), and only administrators can change what it answers.
    /// </summary>
    internal static class ServiceImages
    {
        /// <summary>The name FABX's service is installed with (FabxService.Name).</summary>
        public const string FabxService = "FABX";

        private const uint ScManagerConnect = 0x0001;
        private const uint ServiceQueryConfig = 0x0001;
        private const uint ServiceQueryStatus = 0x0004;
        private const int ScStatusProcessInfo = 0;
        private const uint ServiceRunning = 4;
        private const int ErrorInsufficientBuffer = 122;

        /// <summary>
        /// The program of service <paramref name="serviceName"/> when it is running in process <paramref name="pid"/>; otherwise (not
        /// running, another process, no such service, no right to ask) null.
        /// </summary>
        public static string? ImageIfServiceRunsIn(string serviceName, int pid)
        {
            if (pid <= 0) return null;
            var manager = OpenSCManager(null, null, ScManagerConnect);
            if (manager == IntPtr.Zero) return null;
            try
            {
                var service = OpenService(manager, serviceName, ServiceQueryStatus | ServiceQueryConfig);
                if (service == IntPtr.Zero) return null;
                try
                {
                    if (!QueryServiceStatusEx(service, ScStatusProcessInfo, out var status, Marshal.SizeOf<ServiceStatusProcess>(), out _)) return null;
                    if (status.CurrentState != ServiceRunning || status.ProcessId != (uint)pid) return null;
                    var commandLine = CommandLineOf(service);
                    if (commandLine is null || ProgramOf(commandLine) is not { } program) return null;
                    return FolderAccess.LongPath(program);
                }
                finally { CloseServiceHandle(service); }
            }
            finally { CloseServiceHandle(manager); }
        }

        /// <summary>
        /// The program in a service's command line: the quoted path, or else everything up to the first ".exe" (an unquoted path may
        /// hold spaces). Null when there is no .exe program in it.
        /// </summary>
        public static string? ProgramOf(string commandLine)
        {
            var line = commandLine.Trim();
            string program;
            if (line.StartsWith("\"", StringComparison.Ordinal))
            {
                var end = line.IndexOf('"', 1);
                if (end < 0) return null;
                program = line.Substring(1, end - 1);
            }
            else
            {
                var exe = line.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (exe < 0) return null;
                program = line.Substring(0, exe + 4);
            }
            return program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? program : null;
        }

        private static string? CommandLineOf(IntPtr service)
        {
            if (QueryServiceConfig(service, IntPtr.Zero, 0, out var needed) || Marshal.GetLastWin32Error() != ErrorInsufficientBuffer || needed <= 0) return null;
            var buffer = Marshal.AllocHGlobal(needed);
            try
            {
                if (!QueryServiceConfig(service, buffer, needed, out _)) return null;
                var config = Marshal.PtrToStructure<QueryServiceConfigData>(buffer);
                return config.BinaryPathName == IntPtr.Zero ? null : Marshal.PtrToStringUni(config.BinaryPathName);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ServiceStatusProcess
        {
            public uint ServiceType, CurrentState, ControlsAccepted, Win32ExitCode, ServiceSpecificExitCode, CheckPoint, WaitHint, ProcessId, ServiceFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct QueryServiceConfigData
        {
            public uint ServiceType, StartType, ErrorControl;
            public IntPtr BinaryPathName, LoadOrderGroup;
            public uint TagId;
            public IntPtr Dependencies, ServiceStartName, DisplayName;
        }

        [DllImport("advapi32.dll", EntryPoint = "OpenSCManagerW", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenSCManager(string? machine, string? database, uint access);

        [DllImport("advapi32.dll", EntryPoint = "OpenServiceW", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenService(IntPtr manager, string name, uint access);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool QueryServiceStatusEx(IntPtr service, int infoLevel, out ServiceStatusProcess status, int size, out int needed);

        [DllImport("advapi32.dll", EntryPoint = "QueryServiceConfigW", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryServiceConfig(IntPtr service, IntPtr buffer, int size, out int needed);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool CloseServiceHandle(IntPtr handle);
    }
}
