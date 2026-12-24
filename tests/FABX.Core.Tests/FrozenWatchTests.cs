using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Fabx.Core.Freezing;
using Xunit;
using Xunit.Abstractions;

namespace Fabx.Core.Tests
{
    /// <summary>The watchdog looks four times a second until the user decides, which can be hours: it must cost next to nothing.</summary>
    public class FrozenWatchTests
    {
        private readonly ITestOutputHelper _output;
        public FrozenWatchTests(ITestOutputHelper output) => _output = output;

        private static ProcessKey KeyOf(Process p) => new(p.Id, p.StartTime.ToUniversalTime());

        private static List<Process> Frozen(int count)
        {
            var programs = Enumerable.Range(0, count).Select(_ => TestHelper.Start("wait")).ToList();
            Thread.Sleep(500);
            // One that is still starting may create a thread that the suspension misses: tried again until every thread is stopped.
            foreach (var p in programs)
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    if (ProcessFreezer.Suspend(p.Id, p.StartTime.ToUniversalTime()) && ProcessFreezer.IsFrozen(p.Id)) return true;
                    ProcessFreezer.ResumeFully(p.Id, p.StartTime.ToUniversalTime());
                    Thread.Sleep(100);
                    return false;
                }, 10000), "the helper could not be frozen");
            return programs;
        }

        private static void End(IEnumerable<Process> programs) { foreach (var p in programs) { p.Kill(); p.Dispose(); } }

        [Fact]
        public void The_threads_of_the_PC_are_listed_once_however_many_programs_are_frozen_and_not_again_while_nothing_runs()
        {
            var programs = Frozen(10);
            try
            {
                var watch = new FrozenWatch();
                var keys = programs.Select(KeyOf).ToList();
                Assert.Empty(watch.RunningAgain(keys));
                Assert.Equal(1, watch.ThreadListings);
                Thread.Sleep(500);   // a thread stopped inside Windows still takes a moment to come to rest
                watch.RunningAgain(keys);
                var settled = watch.ThreadListings;
                var cpu = Process.GetCurrentProcess().TotalProcessorTime;
                for (var i = 0; i < 100; i++) Assert.Empty(watch.RunningAgain(keys));
                var used = Process.GetCurrentProcess().TotalProcessorTime - cpu;
                _output.WriteLine($"100 rounds over 10 frozen programs: {used.TotalMilliseconds} ms of CPU, {watch.ThreadListings - settled} listings");
                Assert.True(watch.ThreadListings - settled <= 5, $"{watch.ThreadListings - settled} listings in 100 rounds");
            }
            finally { End(programs); }
        }

        [Fact]
        public void One_woken_among_several_is_told_apart_at_once()
        {
            var programs = Frozen(3);
            try
            {
                var watch = new FrozenWatch();
                var keys = programs.Select(KeyOf).ToList();
                for (var i = 0; i < 5; i++) { Assert.Empty(watch.RunningAgain(keys)); Thread.Sleep(50); }
                Assert.True(ProcessFreezer.Resume(programs[1].Id));
                Assert.True(SpinWait.SpinUntil(() => watch.RunningAgain(keys).SequenceEqual(new[] { keys[1] }), 1000), "the woken one was not seen");
                Assert.Equal(new[] { keys[1] }, watch.RunningAgain(new[] { keys[1] }));   // the second look, only at it
            }
            finally { End(programs); }
        }

        [Fact]
        public void A_program_that_is_gone_or_is_another_one_is_not_woken()
        {
            var programs = Frozen(1);
            var key = KeyOf(programs[0]);
            try
            {
                var watch = new FrozenWatch();
                Assert.True(ProcessFreezer.Resume(key.Pid));
                Assert.Empty(watch.RunningAgain(new[] { new ProcessKey(key.Pid, key.StartUtc.AddMinutes(5)) }));   // a reused PID
                Assert.Single(watch.RunningAgain(new[] { key }));
            }
            finally { End(programs); }
            Thread.Sleep(200);
            Assert.Empty(new FrozenWatch().RunningAgain(new[] { key, new ProcessKey(0, key.StartUtc), new ProcessKey(4, key.StartUtc) }));
            Assert.Empty(new FrozenWatch().RunningAgain(Array.Empty<ProcessKey>()));
        }
    }
}
