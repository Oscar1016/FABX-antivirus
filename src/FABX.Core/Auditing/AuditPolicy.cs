using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Fabx.Core.Native;
using static Fabx.Core.Native.NativeMethods;

namespace Fabx.Core.Auditing
{
    [Flags]
    public enum AuditSetting
    {
        None = 0,
        Success = 1,
        Failure = 2,
    }

    /// <summary>
    /// Reads and changes the system audit policy for the "File System" subcategory
    /// (the one that makes Windows log events 4656/4663 for files with an audit rule).
    /// Needs administrator rights.
    /// </summary>
    public static class AuditPolicy
    {
        public static readonly Guid FileSystemSubcategory = new("0CCE921D-69AE-11D9-BED3-505054503030");

        public static AuditSetting GetFileSystem()
        {
            EnsurePrivilege();
            if (!AuditQuerySystemPolicy(new[] { FileSystemSubcategory }, 1, out var buffer))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not read the audit policy");
            try
            {
                var info = Marshal.PtrToStructure<AUDIT_POLICY_INFORMATION>(buffer);
                var value = AuditSetting.None;
                if ((info.AuditingInformation & POLICY_AUDIT_EVENT_SUCCESS) != 0) value |= AuditSetting.Success;
                if ((info.AuditingInformation & POLICY_AUDIT_EVENT_FAILURE) != 0) value |= AuditSetting.Failure;
                return value;
            }
            finally { AuditFree(buffer); }
        }

        /// <summary>Sets the subcategory to exactly <paramref name="value"/>.</summary>
        public static void SetFileSystem(AuditSetting value)
        {
            EnsurePrivilege();
            // Clear first, then add: the result is exact whether the API replaces or merges flags.
            Set(POLICY_AUDIT_EVENT_NONE);
            uint flags = 0;
            if (value.HasFlag(AuditSetting.Success)) flags |= POLICY_AUDIT_EVENT_SUCCESS;
            if (value.HasFlag(AuditSetting.Failure)) flags |= POLICY_AUDIT_EVENT_FAILURE;
            if (flags != 0) Set(flags);
        }

        private static void Set(uint auditingInformation)
        {
            var policy = new[] { new AUDIT_POLICY_INFORMATION { AuditSubCategoryGuid = FileSystemSubcategory, AuditingInformation = auditingInformation } };
            if (!AuditSetSystemPolicy(policy, 1))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not change the audit policy");
        }

        private static void EnsurePrivilege()
        {
            if (!Privileges.Enable("SeSecurityPrivilege"))
                throw new UnauthorizedAccessException("SeSecurityPrivilege is required (run as administrator)");
        }
    }
}
