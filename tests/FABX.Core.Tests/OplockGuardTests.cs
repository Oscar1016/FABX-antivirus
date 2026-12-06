using System;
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
            Assert.True(p.WaitForExit(5000));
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
            Assert.True(p.WaitForExit(1500));
            Assert.Equal(0, p.ExitCode);
        }

        [Fact] // Review Focus 4
        public void Reader_is_released_when_decision_hangs()
        {
            var f = TempFiles.NewFile("cebo.txt");
            using var g = new OplockGuard(f, TimeSpan.FromMilliseconds(300), (_, _) => new TaskCompletionSource<bool>().Task);
            g.Arm();
            using var p = TestHelper.Start("open", f, TempFiles.NewPath());
            Assert.True(p.WaitForExit(1500));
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

        private static (DateTime Before, DateTime After) ReadOpenTimes(string resultFile)
        {
            var lines = File.ReadAllLines(resultFile);
            return (new DateTime(long.Parse(lines[0], CultureInfo.InvariantCulture), DateTimeKind.Utc),
                    new DateTime(long.Parse(lines[1], CultureInfo.InvariantCulture), DateTimeKind.Utc));
        }
    }
}
