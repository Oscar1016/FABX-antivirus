using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using Fabx.Core.Auditing;
using Xunit;

namespace Fabx.Core.Tests
{
    [Collection(AuditPolicyCollection.Name)]
    public class FileAuditRuleTests
    {
        [Fact, Trait("Category", "RequiresAdmin")]
        public void Read_audit_rule_roundtrip_keeps_other_rules()
        {
            Elevation.RequireAdmin();
            var f = TempFiles.NewFile(@"José Núñez\carpeta con espacios\contraseñas.txt"); // Review Focus 5
            AddUnrelatedAuditRule(f);
            Assert.False(FileAuditRule.HasReadAudit(f));

            FileAuditRule.AddReadAudit(f);
            Assert.True(FileAuditRule.HasReadAudit(f));
            FileAuditRule.AddReadAudit(f); // idempotent
            Assert.True(FileAuditRule.HasReadAudit(f));

            FileAuditRule.RemoveReadAudit(f);
            Assert.False(FileAuditRule.HasReadAudit(f));
            Assert.True(HasUnrelatedAuditRule(f));
        }

        private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);

        private static void AddUnrelatedAuditRule(string path)
        {
            var sec = File.GetAccessControl(path, AccessControlSections.Audit);
            sec.AddAuditRule(new FileSystemAuditRule(Users, FileSystemRights.WriteData, AuditFlags.Failure));
            File.SetAccessControl(path, sec);
        }

        private static bool HasUnrelatedAuditRule(string path) =>
            File.GetAccessControl(path, AccessControlSections.Audit)
                .GetAuditRules(true, false, typeof(SecurityIdentifier))
                .Cast<FileSystemAuditRule>()
                .Any(r => Users.Equals(r.IdentityReference) && r.AuditFlags == AuditFlags.Failure);
    }
}
