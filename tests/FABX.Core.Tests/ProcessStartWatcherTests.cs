using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using Fabx.Core.Processes;
using Xunit;

namespace Fabx.Core.Tests
{
    public class ProcessStartWatcherTests
    {
        [Fact, Trait("Category", "RequiresAdmin")]
        public void Reports_new_helper_process_quickly()
        {
            Elevation.RequireAdmin();
            var got = new BlockingCollection<ProcessStartEvent>();
            using var w = new ProcessStartWatcher("FABX-Test-" + Guid.NewGuid().ToString("N"));
            w.ProcessStarted += got.Add;
            w.Start();
            Thread.Sleep(500); // session ready

            using var p = TestHelper.Start("wait");
            ProcessStartEvent? e = null;
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (e is null && DateTime.UtcNow < deadline)
                if (got.TryTake(out var x, 100) && x.Pid == p.Id) e = x;
            p.Kill();

            Assert.NotNull(e);
            Assert.Equal(Process.GetCurrentProcess().Id, e!.ParentPid);
            Assert.EndsWith("FABX.TestHelper.exe", e.ImageFileName, StringComparison.OrdinalIgnoreCase);
        }

        [Fact, Trait("Category", "RequiresAdmin")]
        public void Reports_when_a_process_ends()
        {
            Elevation.RequireAdmin();
            var got = new BlockingCollection<ProcessStopEvent>();
            using var w = new ProcessStartWatcher("FABX-Test-" + Guid.NewGuid().ToString("N"));
            w.ProcessStopped += got.Add;
            w.Start();
            Thread.Sleep(500);

            using var p = TestHelper.Start("wait");
            var pid = p.Id;
            p.Kill(); p.WaitForExit();
            var seen = false;
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (!seen && DateTime.UtcNow < deadline)
                seen = got.TryTake(out var x, 100) && x.Pid == pid;
            Assert.True(seen);
        }
    }
}
