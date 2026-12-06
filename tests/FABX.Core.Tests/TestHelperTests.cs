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
            Thread.Sleep(200);
            p.Kill();
            p.WaitForExit();
            var numbers = TempFiles.ReadAllLinesShared(file).Select(int.Parse).ToArray();
            Assert.True(numbers.Length >= 5, $"only {numbers.Length} ticks");
            Assert.Equal(numbers.OrderBy(x => x), numbers);
        }
    }
}
