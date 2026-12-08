using System.Threading;
using Fabx.Core.Freezing;
using Xunit;

namespace Fabx.Core.Tests
{
    public class SuspensionTests
    {
        [Fact]
        public void A_process_counts_as_frozen_from_its_freeze_until_its_last_resume()
        {
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(300);
                Assert.False(Suspension.IsFrozen(p));
                Assert.True(ProcessFreezer.Suspend(p.Id));
                Assert.True(ProcessFreezer.Suspend(p.Id));   // suspensions nest
                Assert.True(Suspension.IsFrozen(p));
                ProcessFreezer.Resume(p.Id);
                Assert.True(Suspension.IsFrozen(p));
                ProcessFreezer.Resume(p.Id);
                Assert.False(Suspension.IsFrozen(p));
            }
            finally { ProcessFreezer.Resume(p.Id); ProcessFreezer.Resume(p.Id); p.Kill(); }
        }
    }
}
