using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Fabx.Core.Processes;
using Xunit;
using Xunit.Abstractions;

namespace Fabx.Core.Tests
{
    public class ProcessStartWatcherTests
    {
        private readonly ITestOutputHelper _output;
        public ProcessStartWatcherTests(ITestOutputHelper output) => _output = output;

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
            var ended = new ConcurrentDictionary<int, DateTime>();
            using var w = new ProcessStartWatcher("FABX-Test-" + Guid.NewGuid().ToString("N"));
            var errors = new ConcurrentQueue<string>();
            w.Error += e => errors.Enqueue(e.Message);
            w.ProcessStopped += e => ended[e.Pid] = e.ReceivedUtc;
            w.Start();
            Thread.Sleep(500);

            // None may be missing. How long it takes is another matter: the load test runs next to this one and leaves it little CPU (once,
            // on CI, 3 s were not enough), so a late report is told apart from a lost one, and the delay is written down.
            var delays = new List<string>();
            for (var i = 0; i < 5; i++)
            {
                using var p = TestHelper.Start("wait");
                var pid = p.Id;
                p.Kill(); p.WaitForExit();
                var at = DateTime.UtcNow;
                Assert.True(SpinWait.SpinUntil(() => ended.ContainsKey(pid), 20000),
                    $"the end of program {i + 1} was never reported; {ended.Count} others were; errors: {string.Join(" | ", errors)}");
                delays.Add($"{(ended[pid] - at).TotalMilliseconds:F0} ms");
            }
            var line = "end of a program reported after " + string.Join(", ", delays);
            _output.WriteLine(line);
            if (Environment.GetEnvironmentVariable("FABX_TEST_LOGS") is { Length: > 0 } logs) File.WriteAllText(Path.Combine(logs, "process-ends.txt"), line + Environment.NewLine);   // the CI log prints it
        }
    }
}
