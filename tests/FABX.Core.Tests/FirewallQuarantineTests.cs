using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Fabx.Core.Identity;
using Fabx.Core.Network;
using Xunit;

namespace Fabx.Core.Tests
{
    public class FirewallQuarantineTests
    {
        /// <summary>A copy of the test helper in a folder of its own: the rule only affects this copy.</summary>
        internal static string CopyHelper()
        {
            var exe = TempFiles.NewPath(@"bloqueado\FABX.TestHelper.exe");
            File.Copy(TestHelper.Path, exe);
            return exe;
        }

        internal static string NewGroup() => "FABX-Test-" + Guid.NewGuid().ToString("N");

        [Fact, Trait("Category", "RequiresAdmin")]
        public void Blocked_program_cannot_connect_and_unblocking_removes_the_rule()
        {
            Elevation.RequireAdmin();
            var fw = new WindowsFirewallQuarantine(NewGroup());
            var exe = CopyHelper();
            try
            {
                Assert.True(fw.Block(exe, ProcessIdentity.Sha256Of(exe)));
                Assert.True(fw.Block(exe, ProcessIdentity.Sha256Of(exe)));   // idempotent
                Assert.Equal(new[] { exe }, fw.BlockedPaths());
                var result = TempFiles.NewPath();
                var sw = Stopwatch.StartNew();
                using (var p = Process.Start(new ProcessStartInfo(exe, $"connect 192.0.2.1 443 \"{result}\"") { UseShellExecute = false, CreateNoWindow = true })!)
                    Assert.True(p.WaitForExit(5000));
                Assert.Equal("10013", File.ReadAllText(result).Trim());   // WSAEACCES: the firewall refuses it without sending anything
                Assert.True(sw.ElapsedMilliseconds < 2000, $"{sw.ElapsedMilliseconds} ms");
                Assert.True(fw.Unblock(exe));
                Assert.Empty(fw.BlockedPaths()!);
            }
            finally { fw.RemoveAll(); }
        }

        [Fact, Trait("Category", "RequiresAdmin")]
        public void Two_programs_with_the_same_name_get_their_own_rules()
        {
            Elevation.RequireAdmin();
            var fw = new WindowsFirewallQuarantine(NewGroup());
            var a = CopyHelper();
            var b = CopyHelper();
            try
            {
                Assert.True(fw.Block(a, "AA"));
                Assert.True(fw.Block(b, "AA"));
                Assert.True(fw.Unblock(a));
                Assert.Equal(new[] { b }, fw.BlockedPaths());
            }
            finally { fw.RemoveAll(); }
        }

        [Fact, Trait("Category", "RequiresAdmin")] // rules are removed by name: a test group must never remove FABX's rule for the same program
        public void Two_groups_blocking_the_same_program_never_touch_each_others_rules()
        {
            Elevation.RequireAdmin();
            var a = new WindowsFirewallQuarantine(NewGroup());
            var b = new WindowsFirewallQuarantine(NewGroup());
            var exe = CopyHelper();
            try
            {
                Assert.True(a.Block(exe, "AA"));
                Assert.True(b.Block(exe, "AA"));
                Assert.Equal(1, a.RemoveAll());
                Assert.Equal(new[] { exe }, b.BlockedPaths());
                Assert.True(b.Block(exe, "AA"));   // already there: found by its name, not added twice
                Assert.Equal(1, b.RemoveAll());
            }
            finally { a.RemoveAll(); b.RemoveAll(); }
        }

        [Fact] // the name is how a rule is found and removed: two groups, or two folders, never share one
        public void Rule_names_differ_between_groups_and_between_folders()
        {
            var a = new WindowsFirewallQuarantine(NewGroup());
            var b = new WindowsFirewallQuarantine(NewGroup());
            Assert.NotEqual(a.RuleName(@"C:\x\app.exe"), b.RuleName(@"C:\x\app.exe"));
            Assert.NotEqual(a.RuleName(@"C:\x\app.exe"), a.RuleName(@"C:\y\app.exe"));
            Assert.Equal(a.RuleName(@"C:\x\app.exe"), a.RuleName(@"C:\X\app.exe"));   // Windows paths ignore case
            Assert.StartsWith("FABX: sin internet - app.exe [", a.RuleName(@"C:\x\app.exe"));
        }

        [Fact, Trait("Category", "RequiresAdmin")]
        public void Rules_of_deleted_programs_are_removed()
        {
            Elevation.RequireAdmin();
            var fw = new WindowsFirewallQuarantine(NewGroup());
            var exe = CopyHelper();
            try
            {
                Assert.True(fw.Block(exe, "AA"));
                File.Delete(exe);
                Assert.Equal(0, fw.RemoveOrphans());   // missing once could be a moment (an update)
                Assert.Equal(1, fw.RemoveOrphans());   // missing twice in a row: gone
                Assert.Empty(fw.BlockedPaths()!);
            }
            finally { fw.RemoveAll(); }
        }

        [Fact, Trait("Category", "RequiresAdmin")] // review I3
        public void Rules_of_programs_still_running_are_kept_without_their_file()
        {
            Elevation.RequireAdmin();
            var fw = new WindowsFirewallQuarantine(NewGroup());
            var exe = CopyHelper();
            try
            {
                Assert.True(fw.Block(exe, "AA"));
                File.Delete(exe);
                Assert.Equal(0, fw.RemoveOrphans(path => string.Equals(path, exe, StringComparison.OrdinalIgnoreCase)));
                Assert.Equal(0, fw.RemoveOrphans(path => string.Equals(path, exe, StringComparison.OrdinalIgnoreCase)));
                Assert.Equal(new[] { exe }, fw.BlockedPaths());
            }
            finally { fw.RemoveAll(); }
        }

        [Fact, Trait("Category", "RequiresAdmin")]
        public void Open_connections_of_a_process_are_cut()
        {
            Elevation.RequireAdmin();
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var port = ((IPEndPoint)listener.LocalEndpoint).Port;
                var result = TempFiles.NewPath();
                using var p = TestHelper.Start("hold", port.ToString(), result);
                using var accepted = listener.AcceptTcpClient();
                Assert.True(SpinWait.SpinUntil(() => TempFiles.ReadAllLinesShared(result).Contains("connected"), 3000));
                Assert.Equal(1, TcpConnections.CutIPv4(p.Id));
                Assert.True(p.WaitForExit(3000));
                Assert.Contains("closed", TempFiles.ReadAllLinesShared(result));
            }
            finally { listener.Stop(); }
        }

        [Fact]
        public void Without_admin_rights_blocking_fails_without_throwing()
        {
            if (Elevation.IsElevated()) return;
            var fw = new WindowsFirewallQuarantine(NewGroup());
            Assert.False(fw.Block(@"C:\nope\x.exe", "AA"));
            Assert.Empty(fw.BlockedPaths()!);
            Assert.Equal(0, fw.RemoveOrphans());
        }

        [Theory] // FABX only ever touches its own group's rules
        [InlineData("FABX", true)]
        [InlineData("FABX-Test-0123", true)]
        [InlineData("Core Networking", false)]
        [InlineData("FABX2", false)]
        [InlineData("", false)]
        public void Only_fabx_groups_are_accepted(string group, bool accepted)
        {
            Assert.Equal(accepted, WindowsFirewallQuarantine.IsOwnGroup(group));
            if (!accepted) Assert.Throws<ArgumentException>(() => new WindowsFirewallQuarantine(group));
        }

        [Fact]
        public void Cutting_a_process_without_connections_cuts_nothing() =>
            Assert.Equal(0, TcpConnections.CutIPv4(int.MaxValue - 1));
    }
}
