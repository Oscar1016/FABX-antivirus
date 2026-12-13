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
        public void A_short_8_3_folder_name_is_expanded_to_the_long_one()
        {
            var dir = TempFiles.NewDir("a-folder-with-a-long-name");
            var shortForm = Fabx.Core.Native.NativeMethods.ShortPath(dir);
            if (shortForm == null || string.Equals(shortForm, dir, StringComparison.OrdinalIgnoreCase)) return;   // this volume has no 8.3 names
            Assert.Equal(dir, FolderAccess.LongPath(shortForm), ignoreCase: true);
            Assert.Equal(dir, FolderAccess.LongPath(dir), ignoreCase: true);
            Assert.Equal(@"C:\no\such\folder", FolderAccess.LongPath(@"C:\no\such\folder"));   // what does not exist stays as it is
        }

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

        private static void AllowFull(FileSystemSecurity security, string sid) =>
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid), FileSystemRights.FullControl,
                InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow));

        [Fact]
        public void In_memory_a_folder_security_owned_by_the_user_with_only_system_and_administrators_is_not_safe()
        {
            var security = new DirectorySecurity();
            security.SetOwner(WindowsIdentity.GetCurrent().User!);
            AllowFull(security, "S-1-5-18");
            AllowFull(security, "S-1-5-32-544");
            Assert.False(FolderAccess.SecurityIsSafe(security));
        }

        [Fact]
        public void In_memory_a_folder_security_owned_by_administrators_with_only_trusted_rules_is_safe()
        {
            var security = new DirectorySecurity();
            security.SetOwner(new SecurityIdentifier("S-1-5-32-544"));
            AllowFull(security, "S-1-5-18");
            AllowFull(security, "S-1-5-32-544");
            Assert.True(FolderAccess.SecurityIsSafe(security));
            AllowFull(security, "S-1-5-32-545");
            Assert.False(FolderAccess.SecurityIsSafe(security));
        }

        [Fact]
        public void In_memory_a_file_security_follows_the_same_owner_and_rules_check()
        {
            var owned = new FileSecurity();
            owned.SetOwner(WindowsIdentity.GetCurrent().User!);
            AllowFull(owned, "S-1-5-18");
            Assert.False(FolderAccess.SecurityIsSafe(owned));

            var admins = new FileSecurity();
            admins.SetOwner(new SecurityIdentifier("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"));
            AllowFull(admins, "S-1-5-32-544");
            Assert.True(FolderAccess.SecurityIsSafe(admins));
        }

        [Fact]
        public void A_junction_is_a_link_and_a_plain_folder_or_file_is_not()
        {
            var root = TempFiles.NewDir("links");
            var target = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
            var file = Path.Combine(target, "f.txt");
            File.WriteAllText(file, "x");
            var junction = Path.Combine(root, "junction");
            var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c mklink /J \"" + junction + "\" \"" + target + "\"")
            { UseShellExecute = false, CreateNoWindow = true };
            using (var p = System.Diagnostics.Process.Start(psi)!) { p.WaitForExit(); Assert.Equal(0, p.ExitCode); }

            Assert.True(FolderAccess.IsLink(new DirectoryInfo(junction)));
            Assert.False(FolderAccess.IsLink(new DirectoryInfo(target)));
            Assert.False(FolderAccess.IsLink(new FileInfo(file)));
            Directory.Delete(junction);   // removes only the link
        }

        [Fact]
        public void A_parent_that_is_a_junction_is_not_trusted_even_if_its_target_is()
        {
            var target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Mail");
            if (!Directory.Exists(target)) return;
            var junction = Path.Combine(TempFiles.NewDir("parent-link"), "junction");
            var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c mklink /J \"" + junction + "\" \"" + target + "\"")
            { UseShellExecute = false, CreateNoWindow = true };
            using (var p = System.Diagnostics.Process.Start(psi)!) { p.WaitForExit(); Assert.Equal(0, p.ExitCode); }
            try
            {
                Assert.True(FolderAccess.ParentIsSafe(new DirectoryInfo(target)));      // the real folder is fine
                Assert.False(FolderAccess.ParentIsSafe(new DirectoryInfo(junction)));   // the same folder through a link is not
            }
            finally { Directory.Delete(junction); }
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
