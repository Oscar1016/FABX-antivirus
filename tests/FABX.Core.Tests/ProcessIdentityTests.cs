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

        private static string Sha256Of(string path)
        {
            using var sha = SHA256.Create();
            using var fs = File.OpenRead(path);
            return string.Concat(sha.ComputeHash(fs).Select(b => b.ToString("X2")));
        }
    }
}
