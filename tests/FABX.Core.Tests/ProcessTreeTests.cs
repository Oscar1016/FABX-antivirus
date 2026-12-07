using System;
using System.Linq;
using Fabx.Core.Engine;
using Xunit;

namespace Fabx.Core.Tests
{
    public class ProcessTreeTests
    {
        private static readonly DateTime Origin = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        private static DateTime T(int seconds) => Origin.AddSeconds(seconds);

        [Fact]
        public void Descendants_include_grandchildren()
        {
            var t = new ProcessTree(); t.Started(10, 1, T(0)); t.Started(20, 10, T(1)); t.Started(30, 20, T(2)); t.Started(40, 1, T(3));
            Assert.Equal(new[] { 20, 30 }, t.Descendants(10).OrderBy(x => x));
        }

        [Fact]
        public void Reused_parent_pid_does_not_adopt_older_processes()
        {
            var t = new ProcessTree(); t.Started(20, 10, T(1));   // child of an old process 10
            t.Stopped(10); t.Started(10, 1, T(5));               // pid 10 reused later
            Assert.Empty(t.Descendants(10));
        }

        [Fact]
        public void Stopped_processes_leave_the_tree()
        {
            var t = new ProcessTree(); t.Started(10, 1, T(0)); t.Started(20, 10, T(1)); t.Stopped(20);
            Assert.Empty(t.Descendants(10));
            Assert.False(t.TryGetParent(20, out _));
        }

        [Fact]
        public void Parent_is_known_while_the_child_runs()
        {
            var t = new ProcessTree(); t.Started(20, 10, T(1));
            Assert.True(t.TryGetParent(20, out var parent));
            Assert.Equal(10, parent);
        }

        [Fact] // reused pids with equal start times could form a loop: it must not hang
        public void Cycles_do_not_hang()
        {
            var t = new ProcessTree(); t.Started(10, 20, T(1)); t.Started(20, 10, T(1));
            Assert.Equal(new[] { 20 }, t.Descendants(10));
        }
    }
}
