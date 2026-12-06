using System.Runtime.InteropServices;
using static Fabx.Core.Native.NativeMethods;

namespace Fabx.Core.Native
{
    public static class Privileges
    {
        /// <summary>
        /// Enables a privilege (e.g. "SeSecurityPrivilege", "SeDebugPrivilege") in this process's token.
        /// Returns false if the token does not hold it (it can only be enabled, never granted).
        /// </summary>
        public static bool Enable(string privilegeName)
        {
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out var token)) return false;
            using (token)
            {
                if (!LookupPrivilegeValue(null, privilegeName, out var luid)) return false;
                var state = new TOKEN_PRIVILEGES { PrivilegeCount = 1, Luid = luid, Attributes = SE_PRIVILEGE_ENABLED };
                if (!AdjustTokenPrivileges(token, false, ref state, 0, System.IntPtr.Zero, System.IntPtr.Zero)) return false;
                return Marshal.GetLastWin32Error() != ERROR_NOT_ALL_ASSIGNED;
            }
        }
    }
}
