using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Fabx.Core.Oplocks;
using Xunit;

namespace Fabx.Core.Tests
{
    public class OplockGuardTests
    {
        [Fact]
        public async Task Reader_is_held_until_decision_completes()
        {
            var f = TempFiles.NewFile("cebo.txt");
            var breakAt = new TaskCompletionSource<DateTime>();
            using var g = new OplockGuard(f, TimeSpan.FromSeconds(2), async (_, ct) =>
            {
                breakAt.TrySetResult(DateTime.UtcNow);
                await Task.Delay(500, ct);
            });
            g.Arm();
            Assert.True(g.IsArmed);

            var result = TempFiles.NewPath();
            using var p = TestHelper.Start("open", f, result);
            // Generous: a freshly built helper may be scanned by the antivirus on its first start. The hold itself is checked below.
            Assert.True(p.WaitForExit(15000));
            var (_, after) = ReadOpenTimes(result);
            var brk = await breakAt.Task;
            Assert.True(after - brk >= TimeSpan.FromMilliseconds(450), $"open finished only {(after - brk).TotalMilliseconds} ms after the break");
            Assert.True(SpinWait.SpinUntil(() => g.IsArmed, 1000), "guard did not re-arm");
        }

        [Fact] // Review Focus 4
        public void Reader_is_released_when_decision_throws()
        {
            var f = TempFiles.NewFile("cebo.txt");
            using var g = new OplockGuard(f, TimeSpan.FromMilliseconds(300), (_, _) => throw new InvalidOperationException());
            g.Arm();
            using var p = TestHelper.Start("open", f, TempFiles.NewPath());
            Assert.True(p.WaitForExit(5000));   // the hold is 300 ms; the rest is the helper starting on a slow machine
            Assert.Equal(0, p.ExitCode);
        }

        [Fact] // Review Focus 4
        public void Reader_is_released_when_decision_hangs()
        {
            var f = TempFiles.NewFile("cebo.txt");
            using var g = new OplockGuard(f, TimeSpan.FromMilliseconds(300), (_, _) => new TaskCompletionSource<bool>().Task);
            g.Arm();
            using var p = TestHelper.Start("open", f, TempFiles.NewPath());
            Assert.True(p.WaitForExit(5000));   // the hold is 300 ms; the rest is the helper starting on a slow machine
        }

        [Fact]
        public void Deleted_file_disarms_without_throwing()
        {
            var f = TempFiles.NewFile("cebo.txt");
            using var g = new OplockGuard(f, TimeSpan.FromMilliseconds(300), (_, _) => Task.CompletedTask);
            g.Arm();
            File.Delete(f);
            Assert.True(SpinWait.SpinUntil(() => !g.IsArmed, 1500));
        }

        [Fact] // review: hold limit must not depend on what the decision does after cancellation
        public void Hold_ends_at_timeout_even_if_a_cancellation_callback_blocks()
        {
            var f = TempFiles.NewFile("cebo.txt");
            using var g = new OplockGuard(f, TimeSpan.FromMilliseconds(300), (_, ct) =>
            {
                ct.Register(() => Thread.Sleep(3000));
                return new TaskCompletionSource<bool>().Task;
            });
            g.Arm();
            using var p = TestHelper.Start("open", f, TempFiles.NewPath());
            Assert.True(p.WaitForExit(2500), "reader held past the timeout");   // under the 3 s the cancellation blocks: the hold (300 ms) must not wait for it
        }

        [Fact] // review: a reader that denied sharing must not leave the guard disarmed for good
        public async Task Rearms_after_a_reader_that_denied_sharing()
        {
            var f = TempFiles.NewFile("cebo.txt");
            using var g = new OplockGuard(f, TimeSpan.FromMilliseconds(300), (_, _) => Task.CompletedTask);
            g.Arm();
            var reader = Task.Run(() =>
            {
                using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None);
                Thread.Sleep(300);
            });
            // Generous: what matters is that it ends, not how fast on a loaded machine.
            Assert.Same(reader, await Task.WhenAny(reader, Task.Delay(15000)));
            Assert.True(SpinWait.SpinUntil(() => g.IsArmed, 15000), "guard never re-armed");
        }

        [Fact] // review: arming must not block for long on someone else's oplock (a holder that never acknowledges)
        public void Arm_is_bounded_when_another_oplock_holder_never_acknowledges()
        {
            var f = TempFiles.NewFile("cebo.txt");
            using var a = new OplockGuard(f, TimeSpan.FromSeconds(10), (_, _) => new TaskCompletionSource<bool>().Task);
            a.Arm();
            Assert.True(a.IsArmed);
            using var b = new OplockGuard(f, TimeSpan.FromMilliseconds(300), (_, _) => Task.CompletedTask);
            var sw = Stopwatch.StartNew();
            b.Arm();
            Assert.True(sw.ElapsedMilliseconds < 1800, $"Arm blocked {sw.ElapsedMilliseconds} ms");
            Assert.False(b.IsArmed);
            var disposeTime = Stopwatch.StartNew();
            b.Dispose();
            Assert.True(disposeTime.ElapsedMilliseconds < 500, "Dispose waited on the blocked request");
        }

        [Fact]
        public void State_reports_gone_for_a_missing_file()
        {
            using var g = new OplockGuard(TempFiles.NewPath("missing.txt"), TimeSpan.FromMilliseconds(300), (_, _) => Task.CompletedTask);
            g.Arm();
            Assert.Equal(OplockGuardState.Gone, g.State);
        }

        [Fact] // review: disposing an armed guard must leave no I/O pointing at freed memory
        public void Dispose_while_armed_repeatedly_is_safe()
        {
            var f = TempFiles.NewFile("cebo.txt");
            for (var i = 0; i < 300; i++)
            {
                using var g = new OplockGuard(f, TimeSpan.FromMilliseconds(300), (_, _) => Task.CompletedTask);
                g.Arm();
            }
            GC.Collect();
            GC.WaitForPendingFinalizers();
            for (var i = 0; i < 50; i++) File.ReadAllBytes(f);
            using var last = new OplockGuard(f, TimeSpan.FromMilliseconds(300), (_, _) => Task.CompletedTask);
            last.Arm();
            Assert.True(last.IsArmed);
        }

        [Fact]
        public void Rejects_invalid_hold_timeout()
        {
            var f = TempFiles.NewFile("cebo.txt");
            Assert.Throws<ArgumentOutOfRangeException>(() => new OplockGuard(f, TimeSpan.Zero, (_, _) => Task.CompletedTask));
            Assert.Throws<ArgumentOutOfRangeException>(() => new OplockGuard(f, Timeout.InfiniteTimeSpan, (_, _) => Task.CompletedTask));
            Assert.Throws<ArgumentOutOfRangeException>(() => new OplockGuard(f, TimeSpan.FromMinutes(5), (_, _) => Task.CompletedTask));
        }

        private static (DateTime Before, DateTime After) ReadOpenTimes(string resultFile)
        {
            var lines = File.ReadAllLines(resultFile);
            return (new DateTime(long.Parse(lines[0], CultureInfo.InvariantCulture), DateTimeKind.Utc),
                    new DateTime(long.Parse(lines[1], CultureInfo.InvariantCulture), DateTimeKind.Utc));
        }
    }
}
