using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Principal;
using Xunit;

namespace Fabx.Ui.Tests
{
    /// <summary>
    /// The helper's private namespace needs an elevated process: like the other admin tests, this one fails clearly when it is not.
    /// Every other helper is another process (the test helper's "single-instance"): Windows opens a private namespace only once per
    /// process (a second open in the same process fails with ERROR_DUP_NAME), and the real helpers are separate processes.
    /// </summary>
    public class SingleInstanceTests
    {
        private static bool Elevated()
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }

        [Fact, Trait("Category", "RequiresAdmin")]
        public void Only_the_first_helper_acquires_and_the_next_one_can_after_it_ends()
        {
            if (!Elevated()) throw new InvalidOperationException("Run elevated: this test needs administrator rights");   // the namespace boundary is the Administrators group
            using (var first = SingleInstance.Acquire(Texts.For(new CultureInfo("en"))))
            {
                Assert.True(first.Acquired);
                Assert.Equal("busy", AnotherHelper());
                Assert.Equal("busy", AnotherHelper());   // the second one ending did not free the first one's hold
            }
            Assert.Equal("acquired", AnotherHelper());   // the first one ended
            Assert.Equal("acquired", AnotherHelper());   // and so did that one
        }

        /// <summary>What a second helper process gets: "acquired" or "busy" (it lets go when it ends).</summary>
        private static string AnotherHelper()
        {
            var psi = new ProcessStartInfo(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FABX.TestHelper.exe"), "single-instance")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            };
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start the test helper");
            var output = p.StandardOutput.ReadToEnd().Trim();
            if (!p.WaitForExit(30_000)) { p.Kill(); throw new TimeoutException("The test helper did not end"); }
            return output;
        }
    }
}
