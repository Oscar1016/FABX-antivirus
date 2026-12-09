using System;
using System.IO;
using Fabx.Core.Ipc;
using Xunit;

namespace Fabx.Core.Tests
{
    public class FolderAccessTests
    {
        [Fact]
        public void A_temp_folder_the_user_can_write_is_not_trusted()
        {
            var dir = TempFiles.NewDir("folder-access");
            Assert.False(FolderAccess.OnlyAdminsCanWrite(dir));
        }

        [Fact]
        public void System32_is_trusted()
        {
            var system32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
            Assert.True(FolderAccess.OnlyAdminsCanWrite(system32));
        }

        [Fact]
        public void A_missing_folder_is_not_trusted()
        {
            Assert.False(FolderAccess.OnlyAdminsCanWrite(Path.Combine(TempFiles.NewDir("folder-access"), "missing")));
        }
    }
}
