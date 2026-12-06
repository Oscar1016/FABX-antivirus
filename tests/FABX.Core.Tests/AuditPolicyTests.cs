using Fabx.Core.Auditing;
using Xunit;

namespace Fabx.Core.Tests
{
    [Collection(AuditPolicyCollection.Name)]
    public class AuditPolicyTests
    {
        [Fact, Trait("Category", "RequiresAdmin")] // Review Focus 3
        public void Set_and_restore_file_system_audit_exactly()
        {
            Elevation.RequireAdmin();
            var original = AuditPolicy.GetFileSystem();
            try
            {
                foreach (var v in new[] { AuditSetting.Success, AuditSetting.Success | AuditSetting.Failure, AuditSetting.Failure, AuditSetting.None })
                {
                    AuditPolicy.SetFileSystem(v);
                    Assert.Equal(v, AuditPolicy.GetFileSystem());
                }
            }
            finally { AuditPolicy.SetFileSystem(original); }
            Assert.Equal(original, AuditPolicy.GetFileSystem());
        }
    }
}
