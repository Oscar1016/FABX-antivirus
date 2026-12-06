using System;
using Fabx.Core.Auditing;
using Fabx.Core.Processes;
using Xunit;

namespace Fabx.Core.Tests
{
    public class WatcherLifetimeTests
    {
        [Fact] // review: Dispose must be idempotent (a service stops things more than once)
        public void FileAccessWatcher_can_be_disposed_twice()
        {
            var w = new FileAccessWatcher(new[] { @"C:\nothing" });
            w.Dispose();
            w.Dispose();
        }

        [Fact]
        public void ProcessStartWatcher_can_be_disposed_twice()
        {
            var w = new ProcessStartWatcher("FABX-Test-" + Guid.NewGuid().ToString("N"));
            w.Dispose();
            w.Dispose();
        }
    }
}
