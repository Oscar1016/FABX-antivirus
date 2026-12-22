using System;
using System.Collections.Generic;
using System.IO;
using Fabx.Core.Ipc;
using Fabx.Core.Tests;
using Xunit;

namespace Fabx.Service.Tests
{
    public class TrustedFolderTests
    {
        [Theory]
        [InlineData("FABX.Approve.exe")]
        [InlineData("FABX.Tray.exe")]
        [InlineData("FABX.Service.exe")]
        public void A_folder_anybody_can_write_to_trusts_nothing(string exe)
        {
            var dir = TempFiles.NewDir("trusted-folder");   // user-writable, so not safe
            var folder = TrustedFolder.OfService(dir);
            Assert.False(folder.IsOwnProgram(Path.Combine(dir, exe)));
        }

        [Fact]
        public void A_unsafe_folder_refuses_every_peer_too()
        {
            var dir = TempFiles.NewDir("trusted-folder");
            var said = new List<string>();
            var folder = TrustedFolder.OfService(dir, m => said.Add(m.Es));
            var peer = new PeerInfo(1, Path.Combine(dir, "FABX.Tray.exe"), 1, false);
            Assert.Equal(PeerLevel.Refused, folder.Level(peer));
            Assert.Equal(PeerLevel.Refused, folder.Level(peer));
            Assert.Single(said);   // said once
        }

        [Theory]
        [InlineData("FABX.Approve.exe", true)]
        [InlineData("FABX.Tray.exe", true)]
        [InlineData("FABX.Service.exe", true)]
        [InlineData("FABX.FakeStealer.exe", false)]
        [InlineData("other.exe", false)]
        public void With_a_test_trusted_folder_the_three_programs_are_own(string exe, bool expected)
        {
            var dir = TempFiles.NewDir("trusted-folder");
            var folder = TrustedFolder.OfTest(dir);
            Assert.Equal(expected, folder.IsOwnProgram(Path.Combine(FolderAccess.LongPath(dir), exe)));
        }

        [Fact]
        public void With_a_test_trusted_folder_a_subfolder_is_not_own()
        {
            var dir = TempFiles.NewDir("trusted-folder");
            var folder = TrustedFolder.OfTest(dir);
            Assert.False(folder.IsOwnProgram(Path.Combine(FolderAccess.LongPath(dir), "sub", "FABX.Approve.exe")));
        }
    }
}
