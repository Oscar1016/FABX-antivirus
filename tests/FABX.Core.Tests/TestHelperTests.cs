using System.Diagnostics;
using System.Linq;
using System.Threading;
using Xunit;

namespace Fabx.Core.Tests
{
    public class TestHelperTests
    {
        [Fact]
        public void TestHelper_tick_writes_increasing_counter()
        {
            var file = TempFiles.NewPath();
            using var p = TestHelper.Start("tick", file);
            // Wait for the ticks, not a fixed time: on a slow machine starting the helper alone can take longer than that.
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 10000 && TempFiles.ReadAllLinesShared(file).Length < 5) Thread.Sleep(50);
            p.Kill();
            p.WaitForExit();
            var numbers = TempFiles.ReadAllLinesShared(file).Select(int.Parse).ToArray();
            Assert.True(numbers.Length >= 5, $"only {numbers.Length} ticks");
            Assert.Equal(numbers.OrderBy(x => x), numbers);
        }
    }
}
