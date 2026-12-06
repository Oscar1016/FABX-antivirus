using System.Diagnostics;
using System.Linq;
using System.Threading;
using Fabx.Core.Freezing;
using Xunit;

namespace Fabx.Core.Tests
{
    public class ProcessFreezerTests
    {
        [Fact]
        public void Suspended_helper_stops_ticking_and_resumes()
        {
            var file = TempFiles.NewPath();
            using var p = TestHelper.Start("tick", file);
            try
            {
                Thread.Sleep(150);
                Assert.True(ProcessFreezer.Suspend(p.Id));
                Thread.Sleep(50); // a write in flight may still land
                var frozenCount = TempFiles.ReadAllLinesShared(file).Length;
                Thread.Sleep(300);
                Assert.Equal(frozenCount, TempFiles.ReadAllLinesShared(file).Length);
                Assert.True(ProcessFreezer.Resume(p.Id));
                Thread.Sleep(150);
                Assert.True(TempFiles.ReadAllLinesShared(file).Length > frozenCount);
            }
            finally { p.Kill(); }
        }

        [Fact] // Review Focus 2
        public void Suspend_system_process_returns_false()
        {
            Assert.False(ProcessFreezer.Suspend(4));
        }

        [Fact]
        public void Suspend_missing_pid_returns_false()
        {
            Assert.False(ProcessFreezer.Suspend(FindUnusedPid()));
        }

        [Fact]
        public void Enabling_a_privilege_the_token_lacks_returns_false()
        {
            // Standard tokens never hold SeTcbPrivilege ("act as part of the operating system").
            if (!Elevation.IsElevated()) Assert.False(Fabx.Core.Native.Privileges.Enable("SeTcbPrivilege"));
            Assert.True(Fabx.Core.Native.Privileges.Enable("SeChangeNotifyPrivilege")); // held by every token
        }

        private static int FindUnusedPid()
        {
            var used = Process.GetProcesses().Select(x => x.Id).ToHashSet();
            var pid = 99_996;
            while (used.Contains(pid)) pid += 4;
            return pid;
        }
    }
}
