using System;
using System.Globalization;
using Xunit;

namespace Fabx.Ui.Tests
{
    public class UpdateWatchTests
    {
        private static readonly DateTime Start = new(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc);
        private static readonly Version Next = new(0, 7, 0);

        private static UpdateWatch Watch(string installed = "0.6.0") => new(installed, Start);

        /// <summary>One that already found 0.7.0.</summary>
        private static UpdateWatch Found()
        {
            var watch = Watch();
            Assert.True(watch.ShouldLook(Start.AddMinutes(2), true));
            Assert.True(watch.Answered(Next, Start.AddMinutes(2)));
            return watch;
        }

        [Fact]
        public void It_looks_two_minutes_after_the_start_and_then_once_a_day()
        {
            var watch = Watch();
            Assert.False(watch.ShouldLook(Start, true));
            var first = Start.AddMinutes(2);
            Assert.True(watch.ShouldLook(first, true));
            Assert.False(watch.ShouldLook(first.AddSeconds(1), true));   // the answer is on its way
            Assert.False(watch.Answered(new Version(0, 6, 0), first));   // it has the latest one
            Assert.Null(watch.Newer);
            Assert.False(watch.ShouldLook(first.AddHours(23), true));
            Assert.True(watch.ShouldLook(first.AddHours(24), true));
        }

        [Fact]
        public void Without_an_answer_it_tries_again_in_an_hour()
        {
            var watch = Watch();
            var first = Start.AddMinutes(2);
            Assert.True(watch.ShouldLook(first, true));
            Assert.False(watch.Answered(null, first));
            Assert.False(watch.ShouldLook(first.AddMinutes(59), true));
            Assert.True(watch.ShouldLook(first.AddHours(1), true));
        }

        [Fact]
        public void It_never_looks_when_the_user_does_not_want_to_know()
        {
            var watch = Watch();
            for (var day = 0; day < 30; day++) Assert.False(watch.ShouldLook(Start.AddDays(day), allowed: false));
            Assert.True(watch.ShouldLook(Start.AddDays(30), allowed: true));   // turned on again: at once
        }

        [Fact]
        public void A_clock_set_back_does_not_stop_it()
        {
            var watch = Watch();
            Assert.True(watch.ShouldLook(Start.AddYears(1), true));
            watch.Answered(null, Start.AddYears(1));
            Assert.True(watch.ShouldLook(Start, true));
        }

        [Fact]
        public void The_same_version_is_said_once_a_week_and_a_newer_one_at_once()
        {
            var watch = Found();
            var at = Start.AddMinutes(2);
            Assert.False(watch.Answered(Next, at.AddDays(1)));
            Assert.Equal(Next, watch.Newer);   // still offered in the window and the menu
            Assert.True(watch.Answered(Next, at.AddDays(7)));
            Assert.True(watch.Answered(new Version(0, 7, 1), at.AddDays(8)));
            Assert.Equal(new Version(0, 7, 1), watch.Newer);
        }

        [Theory]   // numbers, not text; and never backwards
        [InlineData("0.9.0", "0.10.0", true)]
        [InlineData("0.10.0", "0.9.0", false)]
        [InlineData("1.0.0", "0.99.99", false)]
        [InlineData("0.6.0", "0.6.0", false)]
        [InlineData("0.6.0", "0.6.1", true)]
        public void Only_a_higher_version_counts(string installed, string latest, bool newer)
        {
            var watch = Watch(installed);
            Assert.Equal(newer, watch.Answered(UpdateWatch.Parse(latest), Start));
            Assert.Equal(newer, watch.Newer != null);
        }

        [Fact]
        public void The_update_goes_step_by_step_and_cannot_be_started_twice()
        {
            var watch = Found();
            Assert.Equal(Next, watch.Begin());
            Assert.Null(watch.Begin());
            watch.Downloaded(43);
            Assert.Equal((UpdateStage.Downloading, 43), (watch.Stage, watch.Percent));
            Assert.False(watch.ShouldLook(Start.AddDays(3), true));       // busy
            Assert.False(watch.Answered(new Version(0, 8, 0), Start.AddDays(3)));
            watch.Forget();                                               // turned off meanwhile: it goes on
            watch.Installing();
            watch.Downloaded(50);                                         // a late percent changes nothing
            Assert.Equal(UpdateStage.Installing, watch.Stage);
            Assert.Null(watch.Begin());
            watch.Cancelled();
            Assert.Equal(UpdateStage.Available, watch.Stage);
            Assert.Equal(Next, watch.Begin());
            watch.Failed(UpdateFailure.Mismatch);
            Assert.Equal((UpdateStage.Failed, UpdateFailure.Mismatch), (watch.Stage, watch.Failure));
            Assert.Equal(Next, watch.Begin());                            // "Reintentar"
            Assert.Equal(UpdateFailure.None, watch.Failure);
        }

        [Fact]
        public void Turning_the_notices_off_forgets_the_version()
        {
            var watch = Found();
            watch.Forget();
            Assert.Null(watch.Newer);
            Assert.Null(watch.Begin());
            Assert.True(watch.Answered(Next, Start.AddDays(8)));
        }

        [Theory]
        [InlineData("0.6.0", "0.6.0")]
        [InlineData("0.6.0+abc", "0.6.0")]
        [InlineData("10.20.30-rc1", "10.20.30")]
        [InlineData("0.6", null)]
        [InlineData("0.6.0.1", null)]
        [InlineData("v0.6.0", null)]
        [InlineData("0.6.0/../../evil", null)]
        [InlineData("99999999999.0.0", null)]
        [InlineData("0.6.0\n", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        public void Versions_are_three_numbers(string? text, string? expected) => Assert.Equal(expected, UpdateWatch.Parse(text)?.ToString());

        [Fact]
        public void The_strip_says_each_step_in_both_languages()
        {
            var es = Texts.For(new CultureInfo("es"));
            var en = Texts.For(new CultureInfo("en"));
            Assert.Null(UpdateView.From(Watch(), es));
            var watch = Found();
            Assert.Equal(new UpdateView(UpdateStage.Available, "Hay una versión nueva: FABX 0.7.0", "Actualizar"), UpdateView.From(watch, es));
            Assert.Equal("Update", UpdateView.From(watch, en)!.ActionText);
            watch.Begin();
            watch.Downloaded(43);
            Assert.Equal(new UpdateView(UpdateStage.Downloading, "Descargando FABX 0.7.0… 43 %", null), UpdateView.From(watch, es));
            watch.Installing();
            Assert.Null(UpdateView.From(watch, es)!.ActionText);
            watch.Failed(UpdateFailure.Install, 1603);
            Assert.Equal("La versión nueva no se instaló (código 1603). Sigues con la que tenías.", UpdateView.From(watch, es)!.Text);
            Assert.Equal("Try again", UpdateView.From(watch, en)!.ActionText);
        }

        [Fact]
        public void Windows_Installer_gets_the_file_as_one_argument() =>
            Assert.Equal("/i \"C:\\Users\\ana maria\\Temp\\FABX-0.7.0-x64-es.msi\" /qb /norestart FABX_OPEN=1", TrayLogic.InstallArguments(@"C:\Users\ana maria\Temp\FABX-0.7.0-x64-es.msi"));
    }
}
