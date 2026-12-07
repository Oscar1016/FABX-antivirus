using System;
using System.IO;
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

        [Fact] // a wrong --state must never lock the user out of a folder with their own files
        public void Refuses_a_folder_with_files_that_are_not_fabx()
        {
            var dir = TempFiles.NewDir("fotos");
            File.WriteAllText(Path.Combine(dir, "foto.jpg"), "x");
            Assert.Throws<InvalidOperationException>(() => ServiceDirectories.EnsureStateDirectory(dir));
            Assert.False(new DirectoryInfo(dir).GetAccessControl().AreAccessRulesProtected);   // untouched
        }
    }
}
