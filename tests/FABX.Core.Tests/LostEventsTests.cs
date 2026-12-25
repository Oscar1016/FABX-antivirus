using System;
using Fabx.Core.Engine;
using Fabx.Core.Localization;
using Fabx.Core.Watching;
using Xunit;

namespace Fabx.Core.Tests
{
    public class LostEventsTests
    {
        private static readonly DateTime Noon = new(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void Nothing_lost_is_nothing_to_say()
        {
            var lost = new LostEvents();
            Assert.Equal(0, lost.Take(0, Noon));
            Assert.Equal(0, lost.Take(0, Noon.AddDays(1)));
        }

        [Fact]
        public void What_was_lost_is_told_at_once_and_only_once()
        {
            var lost = new LostEvents();
            Assert.Equal(0, lost.Take(0, Noon));
            Assert.Equal(5, lost.Take(5, Noon.AddMinutes(10)));
            Assert.Equal(0, lost.Take(5, Noon.AddDays(1)));
        }

        [Fact]
        public void It_is_told_once_an_hour_at_most_and_nothing_is_forgotten()
        {
            var lost = new LostEvents();
            Assert.Equal(5, lost.Take(5, Noon));
            Assert.Equal(0, lost.Take(8, Noon.AddMinutes(10)));
            Assert.Equal(0, lost.Take(9, Noon.AddMinutes(59)));
            Assert.Equal(4, lost.Take(9, Noon.AddMinutes(60)));
        }

        [Fact] // the watcher was replaced: the count of its session starts at 0
        public void Another_session_counts_from_the_start()
        {
            var lost = new LostEvents();
            Assert.Equal(10, lost.Take(10, Noon));
            Assert.Equal(2, lost.Take(2, Noon.AddHours(1)));
            Assert.Equal(1, lost.Take(3, Noon.AddHours(2)));
        }

        [Fact] // it would keep quiet until then
        public void A_clock_that_goes_back_does_not_silence_it()
        {
            var lost = new LostEvents();
            Assert.Equal(5, lost.Take(5, Noon));
            Assert.Equal(3, lost.Take(8, Noon.AddYears(-1)));
        }

        [Fact]
        public void The_self_check_writes_it_in_the_history_without_a_notice()
        {
            var (engine, fake) = FabxEngineTests.NewEngine();
            using (engine)
            {
                engine.FileEventsLost = () => 7;
                engine.SelfCheck();
                engine.SelfCheck();
                var alert = Assert.Single(fake.Alerts, a => a.Code == Reasons.FileEventsLost.Code);
                Assert.Equal(Verdict.LogOnly, alert.Verdict);   // AlertOnly would open a notice on the user's screen
                Assert.Equal(new[] { "7" }, alert.Args);
                Assert.Empty(engine.Status(null).RecentAlerts);
            }
        }

        [Fact] // the session can stop at any moment
        public void A_count_that_cannot_be_read_does_not_stop_the_self_check()
        {
            var (engine, fake) = FabxEngineTests.NewEngine();
            using (engine)
            {
                engine.FileEventsLost = () => throw new System.Runtime.InteropServices.COMException("stopped");
                engine.SelfCheck();
                Assert.DoesNotContain(fake.Alerts, a => a.Code == Reasons.SelfCheckError.Code);
                Assert.DoesNotContain(fake.Alerts, a => a.Code == Reasons.FileEventsLost.Code);
            }
        }
    }
}
