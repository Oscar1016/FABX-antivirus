using System;
using System.Globalization;
using System.Linq;
using Fabx.Core.Engine;
using Xunit;

namespace Fabx.Ui.Tests
{
    public class DashboardViewTests
    {
        private static readonly Texts Es = Texts.For(new CultureInfo("es"));
        private static readonly Texts En = Texts.For(new CultureInfo("en"));
        private static readonly DateTime Now = DashboardSamples.Now;

        private static DashboardView Build(EngineStatus status, Texts t) => DashboardView.From(status, true, "off", t, Now, "1.2.3");

        [Fact]
        public void Protected_says_so_and_has_no_button()
        {
            var view = Build(DashboardSamples.Status("protected"), Es);
            Assert.Equal(DashboardLevel.Protected, view.Level);
            Assert.Equal("Estás protegido", view.Headline);
            Assert.Equal("FABX congela al instante a quien intente robar tus contraseñas, cookies y sesiones.", view.Detail);
            Assert.Null(view.ActionText);
            Assert.Null(view.ActionId);
            Assert.Equal("You are protected", Build(DashboardSamples.Status("protected"), En).Headline);
            Assert.Equal("FABX instantly freezes anything that tries to steal your passwords, cookies and sessions.", Build(DashboardSamples.Status("protected"), En).Detail);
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
            Assert.Equal(new[] { "Activo", "Activo", "Activo", "Activo" }, view.Cards.Select(c => c.Chip));
            Assert.Equal(new[] { "Protected", "Attention", "Offline" }, Enum.GetNames(typeof(DashboardLevel)));
        }

        [Theory]
        [InlineData(1, 0, "1 programa congelado espera tu decisión.", "1 program frozen waits for your decision.")]
        [InlineData(2, 0, "2 programas congelados esperan tu decisión.", "2 programs frozen wait for your decision.")]
        [InlineData(0, 1, "1 programa sin internet espera tu decisión.", "1 program without internet waits for your decision.")]
        [InlineData(0, 3, "3 programas sin internet esperan tu decisión.", "3 programs without internet wait for your decision.")]
        [InlineData(1, 2, "1 programa congelado y 2 programas sin internet esperan tu decisión.", "1 program frozen and 2 programs without internet wait for your decision.")]
        [InlineData(1, 1, "1 programa congelado y 1 programa sin internet esperan tu decisión.", "1 program frozen and 1 program without internet wait for your decision.")]
        public void Attention_names_only_what_waits(int frozen, int notices, string es, string en)
        {
            var status = DashboardSamples.Status("protected");
            status.WithoutInternet.Clear();
            for (var i = 0; i < frozen; i++) status.Frozen.Add(new FrozenGroupView { Group = "g" + i });
            for (var i = 0; i < notices; i++) status.WithoutInternet.Add(new NetworkNoticeView { Id = "n" + i, Enforced = true });
            status.WithoutInternet.Add(new NetworkNoticeView { Id = "done", Dismissed = true });   // decided: never counted
            var view = Build(status, Es);
            Assert.Equal(DashboardLevel.Attention, view.Level);
            Assert.Equal("Necesita tu atención", view.Headline);
            Assert.Equal(es, view.Detail);
            Assert.Equal("Revisar", view.ActionText);
            Assert.Equal("review", view.ActionId);
            Assert.Equal(en, Build(status, En).Detail);
            Assert.Equal("Review", Build(status, En).ActionText);
        }

        [Fact]
        public void Protected_cards_are_decoys_files_browsers_and_freezing_in_that_order()
        {
            var view = Build(DashboardSamples.Status("protected"), Es);
            Assert.Equal(new[] { DashboardCardKind.Decoys, DashboardCardKind.RealFiles, DashboardCardKind.Browsers, DashboardCardKind.Freezing }, view.Cards.Select(c => c.Kind));
            var (decoys, files, browsers, freezing) = (view.Cards[0], view.Cards[1], view.Cards[2], view.Cards[3]);
            Assert.Equal(("Cebos", "9 activos", "Activo", ChipTone.Good), (decoys.Title, decoys.Value, decoys.Chip, decoys.ChipTone));
            Assert.Equal("Archivos trampa donde buscan los ladrones.", decoys.Detail);
            Assert.Equal(("Tus archivos", "14 vigilados", "Activo", ChipTone.Good), (files.Title, files.Value, files.Chip, files.ChipTone));
            Assert.Equal("Contraseñas, sesiones y carteras de tus programas.", files.Detail);
            Assert.Equal(("Navegadores", "Vigilados", "Activo", ChipTone.Good), (browsers.Title, browsers.Value, browsers.Chip, browsers.ChipTone));
            Assert.Equal("Si un programa sin firma maneja tu navegador para robar cookies, se congela.", browsers.Detail);
            Assert.Equal(("Congelado", "Al instante", "Activo", ChipTone.Good), (freezing.Title, freezing.Value, freezing.Chip, freezing.ChipTone));
            Assert.Equal("Los programas sin firma que tocan tus secretos se congelan; los firmados solo avisan.", freezing.Detail);
            Assert.All(view.Cards, c => { Assert.Null(c.ActionId); Assert.Null(c.ActionText); });

            var en = Build(DashboardSamples.Status("protected"), En).Cards;
            Assert.Equal(("Decoys", "9 active"), (en[0].Title, en[0].Value));
            Assert.Equal(("Your files", "14 watched"), (en[1].Title, en[1].Value));
            Assert.Equal(("Browsers", "Watched"), (en[2].Title, en[2].Value));
            Assert.Equal("If an unsigned program drives your browser to steal cookies, it is frozen.", en[2].Detail);
            Assert.Equal(("Freezing", "Instant"), (en[3].Title, en[3].Value));
            Assert.Equal("Unsigned programs that touch your secrets are frozen; signed ones only warn.", en[3].Detail);
        }

        [Fact]
        public void Single_decoy_and_file_are_not_plural()
        {
            var status = DashboardSamples.Status("protected");
            status.Decoys = 1;
            status.GuardedFiles = 1;
            Assert.Equal("1 activo", Build(status, Es).Cards[0].Value);
            Assert.Equal("1 vigilado", Build(status, Es).Cards[1].Value);
            Assert.Equal("1 active", Build(status, En).Cards[0].Value);
        }

        [Fact]
        public void Offline_has_no_data_and_no_buttons()
        {
            foreach (var view in new[] { DashboardView.From(null, true, "FABX no está en marcha", Es, Now, "1.2.3"), DashboardView.From(DashboardSamples.Status("protected"), false, "FABX no está en marcha", Es, Now, "1.2.3") })
            {
                Assert.Equal(DashboardLevel.Offline, view.Level);
                Assert.Equal("FABX no está en marcha", view.Headline);
                // "Not running" alone would repeat the headline: the detail says what it means and what to do.
                Assert.Equal(Es.DashOfflineDetail, view.Detail);
                Assert.Null(view.ActionId);
                Assert.Equal(4, view.Cards.Count);
                Assert.All(view.Cards, c =>
                {
                    Assert.Equal(Texts.Dash, c.Value);
                    Assert.Equal(("Sin datos", ChipTone.Muted), (c.Chip, c.ChipTone));
                    Assert.Null(c.ActionId);
                    Assert.False(string.IsNullOrEmpty(c.Detail));
                });
                Assert.Empty(view.Recent);
            }
            Assert.Equal("No data", DashboardView.From(null, false, "x", En, Now, "1").Cards[0].Chip);
        }

        [Fact] // the tray's other reasons (another program holds the channel, the service does not recognize this tray) are shown as they are
        public void Offline_keeps_a_reason_other_than_not_running()
        {
            var view = DashboardView.From(null, false, Es.ChannelTaken, Es, Now, "1");
            Assert.Equal(Es.ChannelTaken, view.Detail);
            // Offline, the freezing card describes the layer; it never asks to turn on something it cannot see.
            Assert.Equal(Es.CardFreezingDetailOn, view.Cards.Single(c => c.Kind == DashboardCardKind.Freezing).Detail);
        }

        [Fact]
        public void Recent_has_the_newest_six_first_with_a_short_time()
        {
            var status = DashboardSamples.Status("protected");
            status.RecentAlerts.Clear();
            for (var i = 0; i < 10; i++)
                status.RecentAlerts.Add(new AlertView { Seq = i, TimeUtc = Now.AddMinutes(-(10 - i)), Reason = "motivo " + i });
            var view = Build(status, Es);
            Assert.Equal(6, view.Recent.Count);
            Assert.Equal(Enumerable.Range(4, 6).Reverse().Select(i => "motivo " + i), view.Recent.Select(r => r.Text));
            Assert.Equal(Now.AddMinutes(-1).ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture), view.Recent[0].TimeText);
        }

        [Fact]
        public void Recent_shows_the_date_for_other_days_and_makes_hidden_characters_visible()
        {
            var status = DashboardSamples.Status("protected");
            status.RecentAlerts.Clear();
            status.RecentAlerts.Add(new AlertView { TimeUtc = Now.AddDays(-3), Reason = "a\u202Eb" });
            var row = Build(status, Es).Recent.Single();
            Assert.Equal(Now.AddDays(-3).ToLocalTime().ToString("dd/MM HH:mm", CultureInfo.InvariantCulture), row.TimeText);
            Assert.Equal("a[U+202E]b", row.Text);
        }

        [Fact]
        public void Footer_has_the_version()
        {
            Assert.Equal("FABX 1.2.3 · Fake Antivirus Blocker by Xia", Build(DashboardSamples.Status("protected"), Es).Footer);
            Assert.Equal("FABX 9.9 · Fake Antivirus Blocker by Xia", DashboardView.From(null, false, "x", En, Now, "9.9").Footer);
        }
    }
}
