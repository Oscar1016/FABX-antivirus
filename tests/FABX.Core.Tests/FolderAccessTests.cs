using System;
using System.Collections.Generic;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using Fabx.Core.Ipc;
using Xunit;

namespace Fabx.Core.Tests
{
    public class FolderAccessTests
    {
        private static FileSystemAccessRule Rule(string sid, FileSystemRights rights, AccessControlType type = AccessControlType.Allow,
            PropagationFlags propagation = PropagationFlags.None) =>
            new FileSystemAccessRule(new SecurityIdentifier(sid), rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, propagation, type);

        [Fact]
        public void A_temp_folder_the_user_can_write_is_not_trusted()
        {
            var dir = TempFiles.NewDir("folder-access");
            Assert.False(FolderAccess.OnlyAdminsCanWrite(dir));
        }

        [Fact]
        public void A_system_folder_with_its_parent_and_files_is_trusted()
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Mail");
            if (!Directory.Exists(folder)) return;   // nothing to check on this machine
            Assert.True(FolderAccess.OnlyAdminsCanWrite(folder));
        }

        [Fact]
        public void A_missing_folder_is_not_trusted()
        {
            Assert.False(FolderAccess.OnlyAdminsCanWrite(Path.Combine(TempFiles.NewDir("folder-access"), "missing")));
        }

        [Fact]
        public void A_folder_whose_acl_is_only_system_and_administrators_but_owned_by_the_user_is_not_trusted()
        {
            if (Elevation.IsElevated()) return;   // an elevated user's default owner is Administrators: run non-elevated to exercise this
            var dir = TempFiles.NewDir("folder-owner");
            var info = new DirectoryInfo(dir);
            var me = WindowsIdentity.GetCurrent().User!;
            try
            {
                var security = info.GetAccessControl();
                security.SetAccessRuleProtection(true, false);
                foreach (FileSystemAccessRule r in security.GetAccessRules(true, false, typeof(SecurityIdentifier))) security.RemoveAccessRuleAll(r);
                security.AddAccessRule(Rule("S-1-5-18", FileSystemRights.FullControl));
                security.AddAccessRule(Rule("S-1-5-32-544", FileSystemRights.FullControl));
                info.SetAccessControl(security);

                Assert.False(FolderAccess.OnlyAdminsCanWrite(dir));
            }
            finally
            {
                var security = info.GetAccessControl();
                security.AddAccessRule(new FileSystemAccessRule(me, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None, AccessControlType.Allow));
                info.SetAccessControl(security);
            }
        }

        [Fact]
        public void Owners_are_only_system_administrators_and_trusted_installer()
        {
            Assert.True(FolderAccess.IsTrustedSid("S-1-5-18"));
            Assert.True(FolderAccess.IsTrustedSid("S-1-5-32-544"));
            Assert.True(FolderAccess.IsTrustedSid("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"));
            Assert.False(FolderAccess.IsTrustedSid("S-1-5-32-545"));
            Assert.False(FolderAccess.IsTrustedSid(WindowsIdentity.GetCurrent().User!.Value));
        }

        [Fact]
        public void Inherit_only_rules_are_ignored()
        {
            var rules = new List<FileSystemAccessRule> { Rule("S-1-5-32-545", FileSystemRights.Modify, propagation: PropagationFlags.InheritOnly) };
            Assert.True(FolderAccess.RulesAreSafe(rules));
        }

        [Fact]
        public void Deny_rules_are_ignored()
        {
            var rules = new List<FileSystemAccessRule> { Rule("S-1-5-32-545", FileSystemRights.FullControl, AccessControlType.Deny) };
            Assert.True(FolderAccess.RulesAreSafe(rules));
        }

        [Theory]
        [InlineData(FileSystemRights.WriteData)]
        [InlineData(FileSystemRights.AppendData)]
        [InlineData(FileSystemRights.Delete)]
        [InlineData(FileSystemRights.DeleteSubdirectoriesAndFiles)]
        [InlineData(FileSystemRights.ChangePermissions)]
        [InlineData(FileSystemRights.TakeOwnership)]
        [InlineData(FileSystemRights.Modify)]
        public void A_write_right_for_users_is_not_safe(FileSystemRights rights)
        {
            Assert.False(FolderAccess.RulesAreSafe(new[] { Rule("S-1-5-32-545", rights) }));
            Assert.True(FolderAccess.RulesAreSafe(new[] { Rule("S-1-5-32-544", rights), Rule("S-1-5-32-545", FileSystemRights.ReadAndExecute) }));
        }
    }
}
