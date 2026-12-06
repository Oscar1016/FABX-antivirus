using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using Fabx.Core.Native;

namespace Fabx.Core.Auditing
{
    /// <summary>
    /// FABX's own audit rule (SACL entry) on a file: "log a successful read of its data, by anyone".
    /// Only this rule is added or removed; other audit rules on the file are kept. Needs administrator rights.
    /// The file's contents are never read.
    /// </summary>
    public static class FileAuditRule
    {
        private static readonly SecurityIdentifier Everyone = new(WellKnownSidType.WorldSid, null);

        private static FileSystemAuditRule NewRule() =>
            new(Everyone, FileSystemRights.ReadData, InheritanceFlags.None, PropagationFlags.None, AuditFlags.Success);

        public static void AddReadAudit(string path)
        {
            EnsurePrivilege();
            var security = File.GetAccessControl(path, AccessControlSections.Audit);
            if (HasRule(security)) return;
            security.AddAuditRule(NewRule());
            File.SetAccessControl(path, security);
        }

        public static void RemoveReadAudit(string path)
        {
            EnsurePrivilege();
            var security = File.GetAccessControl(path, AccessControlSections.Audit);
            if (!HasRule(security)) return;
            security.RemoveAuditRuleSpecific(NewRule());
            File.SetAccessControl(path, security);
        }

        public static bool HasReadAudit(string path)
        {
            EnsurePrivilege();
            return HasRule(File.GetAccessControl(path, AccessControlSections.Audit));
        }

        private static bool HasRule(FileSecurity security) =>
            security.GetAuditRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier))
                .Cast<FileSystemAuditRule>()
                .Any(r => Everyone.Equals(r.IdentityReference)
                          && r.AuditFlags == AuditFlags.Success
                          && r.FileSystemRights == FileSystemRights.ReadData);

        private static void EnsurePrivilege()
        {
            if (!Privileges.Enable("SeSecurityPrivilege"))
                throw new UnauthorizedAccessException("SeSecurityPrivilege is required (run as administrator)");
        }
    }
}
