using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Fabx.Core.Watching;
using Xunit;
using Xunit.Abstractions;

namespace Fabx.Core.Tests
{
    public class WatcherLoadTests
    {
        private const int Opens = 200;
        private const int GapMs = 30;
        private const int ChurnSeconds = 10;

        private readonly ITestOutputHelper _output;

        public WatcherLoadTests(ITestOutputHelper output) => _output = output;

        [Fact, Trait("Category", "RequiresAdmin")]
        public void Every_watched_open_is_reported_while_other_programs_open_files_as_fast_as_they_can()
        {
            Elevation.RequireAdmin();
            var watched = TempFiles.NewFile("watched.dat");
            var churners = Math.Max(2, Math.Min(6, Environment.ProcessorCount - 1));
            var folders = Enumerable.Range(0, churners).Select(i =>
            {
                var folder = TempFiles.NewDir("churn" + i);
                for (var f = 0; f < 100; f++) File.WriteAllText(Path.Combine(folder, f + ".tmp"), "fake");
                return folder;
            }).ToList();
            var counts = folders.Select(_ => TempFiles.NewPath("count.txt")).ToList();
            var openTimes = TempFiles.NewPath("opens.txt");

            var got = new ConcurrentQueue<FileOpenEvent>();
            var errors = new ConcurrentQueue<Exception>();
            using var watcher = new FileOpenWatcher("FABX-Test-" + Guid.NewGuid().ToString("N"));
            watcher.SetWatched(new[] { watched });
            watcher.FileOpened += got.Enqueue;
            watcher.Error += errors.Enqueue;
            watcher.Start();
            Thread.Sleep(500);

            var helpers = new List<Process>();
            int pid;
            try
            {
                for (var i = 0; i < churners; i++)
                    helpers.Add(TestHelper.Start("churn", folders[i], ChurnSeconds.ToString(CultureInfo.InvariantCulture), counts[i]));
                Thread.Sleep(1000);   // the load is up before the opens that count
                var opener = TestHelper.Start("open-repeat", watched, Opens.ToString(CultureInfo.InvariantCulture), GapMs.ToString(CultureInfo.InvariantCulture), openTimes);
                helpers.Add(opener);
                pid = opener.Id;
                foreach (var helper in helpers) Assert.True(helper.WaitForExit(120_000), "a helper did not end");
                // The last events can arrive after their process has ended.
                var deadline = DateTime.UtcNow.AddSeconds(20);
                while (got.Count(e => e.Pid == pid) < Opens && DateTime.UtcNow < deadline) Thread.Sleep(100);
            }
            finally
            {
                foreach (var helper in helpers)
                {
                    try { if (!helper.HasExited) helper.Kill(); } catch (InvalidOperationException) { }
                    helper.Dispose();
                }
            }

            var lost = watcher.EventsLost;
            var opened = File.ReadAllLines(openTimes).Select(t => new DateTime(long.Parse(t, CultureInfo.InvariantCulture), DateTimeKind.Utc)).ToList();
            var reported = got.Where(e => e.Pid == pid).Select(e => e.ReceivedUtc).OrderBy(t => t).ToList();

            var total = 0L;
            var rate = 0.0;
            foreach (var file in counts)
            {
                var lines = File.ReadAllLines(file);
                var opens = long.Parse(lines[0], CultureInfo.InvariantCulture);
                total += opens;
                rate += opens / double.Parse(lines[1], CultureInfo.InvariantCulture);
            }
            // Each open takes the first report not yet used that came after it.
            var delays = new List<double>();
            var next = 0;
            foreach (var open in opened)
            {
                while (next < reported.Count && reported[next] < open) next++;
                if (next == reported.Count) break;
                delays.Add((reported[next++] - open).TotalMilliseconds);
            }
            delays.Sort();

            var summary = string.Format(CultureInfo.InvariantCulture,
                "{0} churners: {1} unwatched opens, {2:0} opens/s; watched opens reported {3}/{4}; delay median {5:0.0} ms, longest {6:0.0} ms; ETW events lost {7}",
                churners, total, rate, reported.Count, opened.Count,
                delays.Count > 0 ? delays[delays.Count / 2] : double.NaN, delays.Count > 0 ? delays[delays.Count - 1] : double.NaN, lost);
            _output.WriteLine(summary);
            if (Environment.GetEnvironmentVariable("FABX_TEST_LOGS") is { Length: > 0 } logs)
                File.WriteAllText(Path.Combine(logs, "watcher-load.txt"), summary + Environment.NewLine);   // the CI log prints this file

            Assert.Empty(errors);
            Assert.Equal(Opens, opened.Count);
            Assert.True(reported.Count >= Opens && delays.Count == Opens, summary);
        }
    }
}
