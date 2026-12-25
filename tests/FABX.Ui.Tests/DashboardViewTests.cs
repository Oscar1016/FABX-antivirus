using System;
using System.Globalization;
using System.Linq;
using Fabx.Core.Engine;
using Fabx.Core.Localization;
using Xunit;

namespace Fabx.Ui.Tests
{
    public class DashboardViewTests
    {
        private static readonly Texts Es = Texts.For(new CultureInfo("es"));
        private static readonly Texts En = Texts.For(new CultureInfo("en"));
        private static readonly DateTime Now = DashboardSamples.Now;

        private static DashboardView Build(EngineStatus status, Texts t) => DashboardView.From(status, true, "off", null, t, Now, "1.2.3");

        private static string[] Words(Cell[] row) => row.Select(c => c.Text).ToArray();

        [Fact]
        public void Protected_says_so_and_has_no_button()
        {
            var view = Build(DashboardSamples.Status("protected"), Es);
            Assert.Equal(DashboardLevel.Protected, view.Level);
            Assert.Equal(("Protegido", "Ningún programa congelado."), (view.Headline, view.Detail));
            Assert.Null(view.ActionText);
            Assert.Null(view.ActionId);
            Assert.Null(view.OfflineReason);
            var en = Build(DashboardSamples.Status("protected"), En);
            Assert.Equal(("Protected", "No programs frozen."), (en.Headline, en.Detail));
        }

        [Fact] // the wire still carries the old learning fields (an older service): nothing reads them any more
        public void There_is_no_learning_level_whatever_an_older_service_says()
        {
            var status = DashboardSamples.Status("protected");
            status.Learning = true;
            status.ProposeFreezing = true;
            status.FreezingEnabled = false;
            var view = Build(status, Es);
            Assert.Equal(DashboardLevel.Protected, view.Level);
            Assert.Null(view.ActionId);
            Assert.Equal(new[] { "Protected", "Attention", "Offline" }, Enum.GetNames(typeof(DashboardLevel)));
        }

        [Theory]
        [InlineData(1, "1 programa congelado", "Seguirá congelado hasta que decidas.", "1 program frozen", "It stays frozen until you decide.")]
        [InlineData(2, "2 programas congelados", "Seguirán congelados hasta que decidas.", "2 programs frozen", "They stay frozen until you decide.")]
        public void Attention_says_how_many_wait_and_offers_to_review_them(int frozen, string es, string esDetail, string en, string enDetail)
        {
            var status = DashboardSamples.Status("protected");
            for (var i = 0; i < frozen; i++) status.Frozen.Add(new FrozenGroupView { Group = "g" + i });
            var view = Build(status, Es);
            Assert.Equal(DashboardLevel.Attention, view.Level);
            Assert.Equal((es, esDetail), (view.Headline, view.Detail));
            Assert.Equal(("Revisar", "review"), (view.ActionText, view.ActionId));
            Assert.Equal((en, enDetail, "Review"), (Build(status, En).Headline, Build(status, En).Detail, Build(status, En).ActionText));
        }

        [Fact]
        public void What_is_watched_is_files_decoys_and_browsers()
        {
            Assert.Equal(new[]
            {
                new[] { "Contraseñas y sesiones", "De tus navegadores, programas y carteras", "14 archivos" },
                new[] { "Archivos trampa", "Cebos donde buscan los ladrones", "9 colocados" },
                new[] { "Navegadores", "Que nadie los maneje a escondidas", "Vigilados" },
            }, Build(DashboardSamples.Status("protected"), Es).Watched.Select(Words));
            Assert.Equal(new[] { "14 files", "9 placed", "Watched" }, Build(DashboardSamples.Status("protected"), En).Watched.Select(row => row[2].Text));

            var one = DashboardSamples.Status("protected");
            one.Decoys = one.GuardedFiles = 1;
            Assert.Equal(new[] { "1 archivo", "1 colocado" }, Build(one, Es).Watched.Take(2).Select(row => row[2].Text));
            Assert.Equal(new[] { "1 file", "1 placed" }, Build(one, En).Watched.Take(2).Select(row => row[2].Text));
        }

        [Fact]
        public void Offline_has_no_data_and_no_buttons_but_keeps_what_is_known_of_the_past()
        {
            foreach (var view in new[] { DashboardView.From(null, true, "FABX no está en marcha", null, Es, Now, "1.2.3"), DashboardView.From(DashboardSamples.Status("attention"), false, "FABX no está en marcha", null, Es, Now, "1.2.3") })
            {
                Assert.Equal(DashboardLevel.Offline, view.Level);
                Assert.Equal("FABX no está en marcha", view.Headline);
                // "Not running" alone would repeat the headline: the detail says what it means and what to do.
                Assert.Equal(Es.DashOfflineDetail, view.Detail);
                Assert.Equal("FABX no está en marcha", view.OfflineReason);
                Assert.Null(view.ActionId);
                Assert.Null(view.UpdateNotices);
                Assert.All(view.Watched, row => Assert.Equal(new Cell("Sin datos", Tone.Muted), row[2]));
                Assert.Empty(view.Recent);
                Assert.Equal("Sin datos", view.RecentEmpty);
            }
            Assert.NotEmpty(DashboardView.From(null, false, "x", DashboardSamples.History(), Es, Now, "1").Recent);
        }

        [Fact] // the tray's other reasons (another program holds the channel, the service does not recognize this tray) are shown as they are
        public void Offline_keeps_a_reason_other_than_not_running()
        {
            var view = DashboardView.From(null, false, Es.ChannelTaken, null, Es, Now, "1");
            Assert.Equal(Es.ChannelTaken, view.Detail);
            Assert.Equal(Es.ChannelTaken, view.OfflineReason);
        }

        [Fact]
        public void The_latest_alerts_come_from_the_history_newest_first_without_what_only_FABX_cares_about()
        {
            var status = DashboardSamples.Status("protected");
            var view = DashboardView.From(status, true, "", DashboardSamples.History(), Es, Now, "1");
            Assert.Equal(new[]
            {
                new[] { "Backup.exe", "Leyó un archivo protegido: contraseñas de Chrome", "Solo aviso" },
                new[] { "Hack Launcher.exe", "Abrió un cebo: contraseñas de Chromium", "Congelado" },   // and not its conhost.exe: it is the same alert
                new[] { "Backup.exe", "Abrió un cebo: cartera Exodus", "Solo aviso" },
            }, view.Recent.Select(row => Words(row).Skip(1).ToArray()));
            Assert.Equal(new[] { Tone.Muted, Tone.Danger, Tone.Muted }, view.Recent.Select(row => row[3].Tone));
            Assert.Equal(Now.AddMinutes(-7).ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture), view.Recent[0][0].Text);
            Assert.Equal(Now.AddMinutes(-1500).ToLocalTime().ToString("dd/MM HH:mm", CultureInfo.InvariantCulture), view.Recent[2][0].Text);   // another day

            var empty = DashboardView.From(status, true, "", new HistoryEntry[0], Es, Now, "1");
            Assert.Empty(empty.Recent);
            Assert.Equal("Ningún aviso todavía.", empty.RecentEmpty);
        }

        [Fact] // the history takes a moment to arrive (or does not)
        public void Until_there_is_a_history_the_status_says_which_alerts_there_were()
        {
            var status = DashboardSamples.Status("protected");
            status.RecentAlerts.Clear();
            for (var i = 0; i < 10; i++)
                status.RecentAlerts.Add(new AlertView { Seq = i, TimeUtc = Now.AddMinutes(-(20 - i)), Reason = "motivo " + i });
            var opened = Reasons.DecoyOpened.With("cartera Exodus");
            status.Frozen.Add(new FrozenGroupView { Group = "g", FrozenUtc = Now.AddMinutes(-1), Reason = opened.Es, Code = opened.Code, Args = opened.Args, Culprit = new MemberView { ImagePath = @"C:\x\Hack.exe" } });
            var view = Build(status, Es);
            Assert.Equal(5, view.Recent.Count);
            Assert.Equal(new[] { "Hack.exe", "Abrió un cebo: cartera Exodus", "Congelado" }, Words(view.Recent[0]).Skip(1));
            Assert.Equal(new[] { "Motivo 9", "Motivo 8", "Motivo 7", "Motivo 6" }, view.Recent.Skip(1).Select(row => row[2].Text));
        }

        [Fact]
        public void Hidden_characters_of_an_alert_are_made_visible()
        {
            var status = DashboardSamples.Status("protected");
            status.RecentAlerts.Clear();
            status.RecentAlerts.Add(new AlertView { TimeUtc = Now, Reason = "a\u202Eb", ImagePath = "C:\\x\\a\u202Eb.exe" });
            Assert.Equal(new[] { "a[U+202E]b.exe", "a[U+202E]b" }, Words(Build(status, Es).Recent.Single()).Skip(1).Take(2));
        }

        [Fact]
        public void The_notices_of_new_versions_are_as_the_service_says()
        {
            var status = DashboardSamples.Status("protected");
            Assert.True(Build(status, Es).UpdateNotices);
            status.UpdateNoticesOff = true;
            Assert.False(Build(status, Es).UpdateNotices);
            Assert.Equal("1.2.3", Build(status, Es).Version);
        }
    }
}
