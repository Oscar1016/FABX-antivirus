using Fabx.Core.Ipc;
using Xunit;

namespace Fabx.Core.Tests
{
    /// <summary>The precautionary internet quarantine is gone (0.3.0): the pipe has no operation left to act on a notice.</summary>
    public class RemovedQuarantineTests
    {
        [Theory]
        [InlineData("allow-network")]
        [InlineData("keep-blocked")]
        [InlineData("close-program")]
        public void The_notice_operations_no_longer_exist(string op) => Assert.Null(Ops.MinLevel(op));
    }
}
