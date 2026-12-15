using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using Fabx.Core.Tests;
using Fabx.Service;
using Xunit;

namespace Fabx.Service.Tests
{
    public class ServiceDirectoriesTests
    {
        [Fact, Trait("Category", "RequiresAdmin")]
        public void State_directory_is_admin_only()
        {
            Elevation.RequireAdmin();
            var dir = ServiceDirectories.EnsureStateDirectory(TempFiles.NewPath("FABX"));
            var rules = new DirectoryInfo(dir).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
            Assert.NotEmpty(rules);
            Assert.All(rules, r => Assert.True(r.IdentityReference.Value is "S-1-5-18" or "S-1-5-32-544", r.IdentityReference.Value));
            Assert.True(new DirectoryInfo(dir).GetAccessControl().AreAccessRulesProtected);
        }

        [Fact] // design 5.6: only administrators, and nothing can be run from the quarantine
        public void Quarantine_permissions_are_admin_only_and_without_execute()
        {
            var security = ServiceDirectories.QuarantineSecurity();
            Assert.True(security.AreAccessRulesProtected);
            Assert.Equal("S-1-5-32-544", security.GetOwner(typeof(SecurityIdentifier))!.Value);
            var rules = security.GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
            Assert.Equal(new[] { "S-1-5-18", "S-1-5-32-544" }, rules.Select(r => r.IdentityReference.Value).OrderBy(x => x));
            Assert.All(rules, r =>
            {
                Assert.Equal(AccessControlType.Allow, r.AccessControlType);
                Assert.Equal(FileSystemRights.FullControl & ~FileSystemRights.ExecuteFile, r.FileSystemRights);
                Assert.Equal(InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, r.InheritanceFlags);
            });
        }

        [Fact, Trait("Category", "RequiresAdmin")]
        public void State_directory_gets_a_protected_quarantine_folder_without_execute()
        {
            Elevation.RequireAdmin();
            var dir = ServiceDirectories.EnsureStateDirectory(TempFiles.NewPath("FABX"));
            var quarantine = Path.Combine(dir, "quarantine");
            Assert.True(Directory.Exists(quarantine));
            var security = new DirectoryInfo(quarantine).GetAccessControl();
            Assert.True(security.AreAccessRulesProtected);
            var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
            Assert.All(rules, r => Assert.True(r.IdentityReference.Value is "S-1-5-18" or "S-1-5-32-544"));
            Assert.All(rules, r => Assert.Equal(FileSystemRights.FullControl & ~FileSystemRights.ExecuteFile, r.FileSystemRights));
            ServiceDirectories.EnsureStateDirectory(dir);   // a second start accepts its own quarantine folder
            Assert.True(Directory.Exists(quarantine));
        }

        [Fact, Trait("Category", "RequiresAdmin")] // FABX writes into it as SYSTEM: a planted link or a foreign owner moves the whole folder aside
        public void A_quarantine_that_is_a_link_or_owned_by_someone_else_moves_the_state_folder_aside()
        {
            Elevation.RequireAdmin();
            var dir = ServiceDirectories.EnsureStateDirectory(TempFiles.NewPath("FABX"));
            Directory.Delete(Path.Combine(dir, "quarantine"));
            var elsewhere = TempFiles.NewDir("otro");
            Junction.Create(Path.Combine(dir, "quarantine"), elsewhere);
            var again = ServiceDirectories.EnsureStateDirectory(dir);
            Assert.False(new DirectoryInfo(Path.Combine(again, "quarantine")).Attributes.HasFlag(FileAttributes.ReparsePoint));
            Assert.Empty(Directory.GetFiles(elsewhere));
            Assert.True(Directory.GetDirectories(Path.GetDirectoryName(dir)!, "FABX.untrusted-*").Length == 1);
        }

        [Fact, Trait("Category", "RequiresAdmin")]
        public void A_quarantine_owned_by_a_standard_user_moves_the_state_folder_aside()
        {
            Elevation.RequireAdmin();
            var dir = ServiceDirectories.EnsureStateDirectory(TempFiles.NewPath("FABX"));
            var security = new DirectorySecurity();
            using (var me = WindowsIdentity.GetCurrent()) security.SetOwner(me.User!);
            Directory.SetAccessControl(Path.Combine(dir, "quarantine"), security);
            var again = ServiceDirectories.EnsureStateDirectory(dir);
            Assert.Equal("S-1-5-32-544", new DirectoryInfo(Path.Combine(again, "quarantine")).GetAccessControl().GetOwner(typeof(SecurityIdentifier))!.Value);
            Assert.Single(Directory.GetDirectories(Path.GetDirectoryName(dir)!, "FABX.untrusted-*"));
        }

        [Fact] // a wrong --state must never lock the user out of a folder with their own files
        public void Refuses_a_folder_with_files_that_are_not_fabx()
        {
            var dir = TempFiles.NewDir("fotos");
            File.WriteAllText(Path.Combine(dir, "foto.jpg"), "x");
            Assert.Throws<InvalidOperationException>(() => ServiceDirectories.EnsureStateDirectory(dir));
            Assert.False(new DirectoryInfo(dir).GetAccessControl().AreAccessRulesProtected);   // untouched
        }

        [Fact, Trait("Category", "RequiresAdmin")] // review #6: any user can create folders in ProgramData before FABX is installed
        public void Folder_squatted_by_a_standard_user_is_moved_aside()
        {
            Elevation.RequireAdmin();
            var dir = Path.Combine(Path.GetDirectoryName(TempFiles.NewPath())!, "FABX");
            Directory.CreateDirectory(dir);
            var crafted = Path.Combine(dir, "state.json");
            File.WriteAllText(crafted, "{\"installedUtc\":\"9999-01-01T00:00:00Z\"}");   // "learning forever"
            var user = WindowsIdentity.GetCurrent().User!;   // a SID in our token that is not SYSTEM or Administrators
            SetOwner(dir, user, isDirectory: true);
            SetOwner(crafted, user, isDirectory: false);

            var result = ServiceDirectories.EnsureStateDirectory(dir);

            Assert.Equal(dir, result, StringComparer.OrdinalIgnoreCase);
            Assert.False(File.Exists(crafted));
            Assert.Single(Directory.GetDirectories(Path.GetDirectoryName(dir)!, "FABX.untrusted-*"));
            var owner = new DirectoryInfo(dir).GetAccessControl().GetOwner(typeof(SecurityIdentifier))!.Value;
            Assert.True(owner is "S-1-5-18" or "S-1-5-32-544", owner);
        }

        [Fact, Trait("Category", "RequiresAdmin")] // review #6: a junction must never make FABX lock down another folder
        public void Junction_is_not_followed()
        {
            Elevation.RequireAdmin();
            var victim = TempFiles.NewDir("victim");
            File.WriteAllText(Path.Combine(victim, "doc.txt"), "mine");
            var link = Path.Combine(Path.GetDirectoryName(TempFiles.NewPath())!, "FABX");
            using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{victim}\"") { UseShellExecute = false, CreateNoWindow = true })!)
                mklink.WaitForExit();
            Assert.True(new DirectoryInfo(link).Attributes.HasFlag(FileAttributes.ReparsePoint));

            ServiceDirectories.EnsureStateDirectory(link);

            Assert.False(new DirectoryInfo(link).Attributes.HasFlag(FileAttributes.ReparsePoint));
            Assert.False(new DirectoryInfo(victim).GetAccessControl().AreAccessRulesProtected);   // untouched
            Assert.True(File.Exists(Path.Combine(victim, "doc.txt")));
        }

        // Plan 5 final: a standard user can create files in ProgramData before FABX is installed; that must never stop the service.
        [Theory]
        [InlineData(true, true, false, false, false, false, ServiceDirectories.StateFolderAction.MoveAside)]   // default: a plain file at the path
        [InlineData(false, true, false, false, false, false, ServiceDirectories.StateFolderAction.Refuse)]    // explicit path: a file is refused
        [InlineData(true, false, true, false, true, false, ServiceDirectories.StateFolderAction.MoveAside)]   // default: user-owned folder with x.txt
        [InlineData(true, false, true, false, true, true, ServiceDirectories.StateFolderAction.Refuse)]       // default: admin-owned with a foreign file
        [InlineData(true, false, true, false, false, true, ServiceDirectories.StateFolderAction.UseAsIs)]
        [InlineData(true, false, true, true, false, false, ServiceDirectories.StateFolderAction.MoveAside)]   // link
        [InlineData(false, false, true, false, true, false, ServiceDirectories.StateFolderAction.Refuse)]     // explicit: foreign files refused, never moved
        [InlineData(false, false, true, false, true, true, ServiceDirectories.StateFolderAction.Refuse)]
        [InlineData(false, false, true, false, false, false, ServiceDirectories.StateFolderAction.MoveAside)]
        [InlineData(false, false, true, false, false, true, ServiceDirectories.StateFolderAction.UseAsIs)]
        [InlineData(true, false, false, false, false, false, ServiceDirectories.StateFolderAction.UseAsIs)]   // nothing there yet
        public void Decide_follows_the_rule(bool isDefault, bool isFile, bool isDirectory, bool reparse, bool hasForeign, bool trusted, ServiceDirectories.StateFolderAction expected) =>
            Assert.Equal(expected, ServiceDirectories.Decide(isDefault, isFile, isDirectory, reparse, hasForeign, trusted));

        [Fact]
        public void The_default_folder_is_recognised_ignoring_case_and_a_trailing_slash()
        {
            Assert.True(ServiceDirectories.IsDefaultPath(@"C:\ProgramData\FABX\", @"c:\programdata\fabx"));
            Assert.False(ServiceDirectories.IsDefaultPath(@"C:\ProgramData\FABX2", @"C:\ProgramData\FABX"));
        }

        [Fact, Trait("Category", "RequiresAdmin")]
        public void Default_folder_planted_by_a_user_with_a_foreign_file_is_moved_aside_with_the_file_kept()
        {
            Elevation.RequireAdmin();
            var dir = Path.Combine(Path.GetDirectoryName(TempFiles.NewPath())!, "FABX");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "x.txt"), "x");
            var user = WindowsIdentity.GetCurrent().User!;
            SetOwner(dir, user, isDirectory: true);
            SetOwner(Path.Combine(dir, "x.txt"), user, isDirectory: false);

            ServiceDirectories.EnsureStateDirectory(dir, isDefault: true);

            Assert.False(File.Exists(Path.Combine(dir, "x.txt")));
            var aside = Assert.Single(Directory.GetDirectories(Path.GetDirectoryName(dir)!, "FABX.untrusted-*"));
            Assert.True(File.Exists(Path.Combine(aside, "x.txt")));
            Assert.True(new DirectoryInfo(dir).GetAccessControl().AreAccessRulesProtected);
        }

        [Fact, Trait("Category", "RequiresAdmin")]
        public void Default_path_that_is_a_file_is_moved_aside()
        {
            Elevation.RequireAdmin();
            var dir = Path.Combine(Path.GetDirectoryName(TempFiles.NewPath())!, "FABX");
            File.WriteAllText(dir, "not a folder");

            ServiceDirectories.EnsureStateDirectory(dir, isDefault: true);

            Assert.True(Directory.Exists(dir));
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(dir)!, "FABX.untrusted-*"));
        }

        [Fact, Trait("Category", "RequiresAdmin")]
        public void Explicit_user_folder_with_a_foreign_file_and_explicit_file_are_still_refused()
        {
            Elevation.RequireAdmin();
            var dir = TempFiles.NewDir("fotos");
            File.WriteAllText(Path.Combine(dir, "x.txt"), "x");
            var user = WindowsIdentity.GetCurrent().User!;
            SetOwner(dir, user, isDirectory: true);
            Assert.Throws<InvalidOperationException>(() => ServiceDirectories.EnsureStateDirectory(dir, isDefault: false));
            Assert.True(File.Exists(Path.Combine(dir, "x.txt")));
            var file = TempFiles.NewPath("archivo");
            File.WriteAllText(file, "x");
            Assert.Throws<InvalidOperationException>(() => ServiceDirectories.EnsureStateDirectory(file, isDefault: false));
            Assert.True(File.Exists(file));
        }

        [Fact, Trait("Category", "RequiresAdmin")]
        public void Admin_owned_default_folder_with_a_foreign_file_is_still_refused()
        {
            Elevation.RequireAdmin();
            var dir = ServiceDirectories.EnsureStateDirectory(Path.Combine(Path.GetDirectoryName(TempFiles.NewPath())!, "FABX"), isDefault: true);
            File.WriteAllText(Path.Combine(dir, "x.txt"), "x");   // created by an administrator: owned by Administrators
            Assert.Throws<InvalidOperationException>(() => ServiceDirectories.EnsureStateDirectory(dir, isDefault: true));
            Assert.True(File.Exists(Path.Combine(dir, "x.txt")));
        }

        private static void SetOwner(string path, SecurityIdentifier owner, bool isDirectory)
        {
            if (isDirectory)
            {
                var s = new DirectorySecurity();
                s.SetOwner(owner);
                Directory.SetAccessControl(path, s);
            }
            else
            {
                var s = new FileSecurity();
                s.SetOwner(owner);
                File.SetAccessControl(path, s);
            }
        }
    }
}
