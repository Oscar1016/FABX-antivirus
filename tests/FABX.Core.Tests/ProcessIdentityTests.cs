using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Fabx.Core.Identity;
using Xunit;

namespace Fabx.Core.Tests
{
    public class ProcessIdentityTests
    {
        [Fact]
        public void Reads_the_command_line_of_another_process()
        {
            using var p = Tests.TestHelper.Start("wait", "--remote-debugging-port=9222");
            try
            {
                System.Threading.Thread.Sleep(200);
                Assert.Contains("--remote-debugging-port=9222", ProcessIdentity.CommandLineOf(p.Id));
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void Command_line_of_a_missing_process_is_null() => Assert.Null(ProcessIdentity.CommandLineOf(int.MaxValue - 1));

        [Fact]
        public void Capture_running_helper()
        {
            using var p = TestHelper.Start("wait");
            try
            {
                var id = ProcessIdentity.Capture(p.Id);
                Assert.NotNull(id);
                Assert.Equal(p.Id, id!.Pid);
                Assert.Equal(TestHelper.Path, id.ImagePath, StringComparer.OrdinalIgnoreCase);
                Assert.Equal(Process.GetCurrentProcess().Id, id.ParentPid);
                Assert.Equal(Sha256Of(TestHelper.Path), id.Sha256);
                Assert.Equal(SignatureState.Unsigned, id.Signature.State);
                Assert.True((DateTime.UtcNow - id.StartTimeUtc).TotalMinutes < 1);
            }
            finally { p.Kill(); }
        }

        [Fact] // Review Focus 1
        public void Capture_exited_process_returns_null()
        {
            using var p = TestHelper.Start("wait");
            var pid = p.Id;
            p.Kill();
            p.WaitForExit();
            Assert.Null(ProcessIdentity.Capture(pid));
        }

        [Fact] // review: PID reuse — a process that started after the event is not the one we are looking for
        public void Capture_rejects_a_process_started_after_the_event()
        {
            var eventTime = DateTime.UtcNow.AddSeconds(-5);
            using var p = TestHelper.Start("wait");
            try
            {
                Assert.Null(ProcessIdentity.Capture(p.Id, notStartedAfterUtc: eventTime));
                Assert.NotNull(ProcessIdentity.Capture(p.Id, notStartedAfterUtc: DateTime.UtcNow.AddSeconds(5)));
            }
            finally { p.Kill(); }
        }

        [Fact] // review: an attacker-chosen image path (alternate data stream etc.) must not make identification throw
        public void Hashing_and_signature_check_of_odd_paths_never_throw()
        {
            var f = TempFiles.NewFile("a.txt");
            var oddPaths = new[]
            {
                f + ":evil.exe",
                @"\\?\GLOBALROOT\Device\Nope\x.exe",
                @"C:\con\x",
                "bad\0path",
            };
            foreach (var odd in oddPaths)
            {
                Assert.NotNull(ProcessIdentity.Sha256Of(odd));
                Assert.NotNull(FileSignature.Check(odd));
            }
        }

        [Fact]
        public void Current_test_process_is_not_elevated_unless_admin()
        {
            Assert.Equal(Elevation.IsElevated(), ProcessIdentity.Capture(Process.GetCurrentProcess().Id)!.IsElevated);
            using var p = TestHelper.Start("wait");   // a child inherits our token
            try { Assert.Equal(Elevation.IsElevated(), ProcessIdentity.Capture(p.Id)!.IsElevated); }
            finally { p.Kill(); }
        }

        private static string Sha256Of(string path)
        {
            using var sha = SHA256.Create();
            using var fs = File.OpenRead(path);
            return string.Concat(sha.ComputeHash(fs).Select(b => b.ToString("X2")));
        }
    }
}
