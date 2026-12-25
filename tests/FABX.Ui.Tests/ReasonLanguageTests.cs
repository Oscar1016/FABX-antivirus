using System;
using System.Globalization;
using System.IO;
using Fabx.Core.Engine;
using Fabx.Core.Localization;
using Xunit;

namespace Fabx.Ui.Tests
{
    /// <summary>The engine's reasons are shown in the user's language, from the code and arguments that travel with them.</summary>
    public class ReasonLanguageTests
    {
        private static readonly Texts Es = Texts.For(new CultureInfo("es"));
        private static readonly Texts En = Texts.For(new CultureInfo("en"));
        private static readonly ReasonText Opened = Reasons.DecoyOpened.With("cartera Exodus");

        [Fact]
        public void The_alert_names_what_it_tried_to_open_in_the_language()
        {
            var group = new FrozenGroupView { Group = "g", Kind = Fabx.Core.State.FreezeKind.Decoy, Culprit = new MemberView { ImagePath = @"C:\x.exe" }, ResourceLabel = "contraseñas de Chrome" };
            Assert.StartsWith("Tried to open a decoy: Chrome passwords.", FreezeAlertView.From(group, En).Message);
            Assert.StartsWith("Intentó abrir un cebo: contraseñas de Chrome.", FreezeAlertView.From(group, Es).Message);
        }

        private static AlertView Alert() => new() { Seq = 1, Reason = Opened.Es, Code = Opened.Code, Args = Opened.Args };

        private static HistoryEntry Entry(string? code, string[]? args) =>
            new() { TimeUtc = DateTime.UtcNow, Verdict = "Freeze", Reason = "lo guardado", Code = code, Args = args };

        [Fact]
        public void A_toast_is_in_the_language_of_the_tray()
        {
            Assert.Equal("Opened a decoy: Exodus wallet", new AlertBatch(Alert(), 0).Text(En));
            Assert.Equal("Abrió un cebo: cartera Exodus", new AlertBatch(Alert(), 0).Text(Es));
        }

        [Fact]
        public void Recent_activity_history_list_and_export_are_in_the_language()
        {
            var status = new EngineStatus { RecentAlerts = { Alert() } };
            Assert.Equal("Opened a decoy: Exodus wallet", Assert.Single(DashboardView.From(status, true, "", null, En, DateTime.UtcNow, "1").Recent)[2].Text);
            var entry = Entry(Opened.Code, Opened.Args);
            Assert.Equal("opened a decoy: Exodus wallet", HistoryRows.Entry(entry, En)[1]);
            Assert.Equal("Opened a decoy: Exodus wallet", HistoryRows.EntryForList(entry, En).Cells[2].Text);
            var writer = new StringWriter();
            HistoryExport.Write(new[] { entry }, writer, "ana", @"C:\Users", En);
            Assert.Contains("opened a decoy: Exodus wallet", writer.ToString());
        }

        [Fact]
        public void The_alert_details_are_in_the_language()
        {
            var member = new MemberView { ImagePath = @"C:\Users\ana\Downloads\x.exe", Reason = Opened.Es, Code = Opened.Code, Args = Opened.Args };
            var group = new FrozenGroupView { Group = "g", Culprit = member, Members = { member }, Reason = Opened.Es, Code = Opened.Code, Args = Opened.Args };
            var details = FreezeAlertView.From(group, En).Details;
            Assert.Contains("Reason: opened a decoy: Exodus wallet", details);
            Assert.DoesNotContain("abrió", details);
            Assert.Contains("culpable", FreezeAlertView.From(group, Es).Details);
            Assert.DoesNotContain("Culprit", FreezeAlertView.From(group, Es).Details);
        }

        [Theory]
        [InlineData(null, null)]                                   // a line written before codes existed
        [InlineData("a.code.of.a.newer.fabx", new[] { "x" })]
        [InlineData("decoy.opened", new string[0])]                // another number of arguments
        [InlineData("decoy.opened", new[] { "a", "b" })]
        public void What_cannot_be_translated_shows_the_stored_text(string? code, string[]? args) =>
            Assert.Equal("lo guardado", HistoryRows.Entry(Entry(code, args), En)[1]);

        [Fact]
        public void The_helper_words_the_service_errors_in_the_users_language()
        {
            Assert.Equal("it has changed", En.ServerError("ha cambiado"));
            Assert.Equal("something else", En.ServerError("something else"));
            Assert.Equal("ha cambiado", Es.ServerError("ha cambiado"));
        }
    }
}
