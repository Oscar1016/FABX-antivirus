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
            Assert.Equal("Las tres capas de FABX están activas.", view.Detail);
            Assert.Null(view.ActionText);
            Assert.Null(view.ActionId);
            Assert.Equal("You are protected", Build(DashboardSamples.Status("protected"), En).Headline);
        }

        [Theory]
        [InlineData(1.0, "Durante 1 día más, los cebos y tus archivos solo avisan. La cuarentena de internet ya funciona.", "For 1 more day, decoys and your files only warn. The internet quarantine already works.")]
        [InlineData(1.2, "Durante 2 días más, los cebos y tus archivos solo avisan. La cuarentena de internet ya funciona.", "For 2 more days, decoys and your files only warn. The internet quarantine already works.")]
        [InlineData(0.01, "Durante 1 día más, los cebos y tus archivos solo avisan. La cuarentena de internet ya funciona.", "For 1 more day, decoys and your files only warn. The internet quarantine already works.")]
        [InlineData(-2, "Durante 1 día más, los cebos y tus archivos solo avisan. La cuarentena de internet ya funciona.", "For 1 more day, decoys and your files only warn. The internet quarantine already works.")]
        public void Learning_counts_the_days_left_rounded_up_and_at_least_one(double days, string es, string en)
        {
            var status = DashboardSamples.Status("learning");
            status.LearningEndsUtc = Now.AddDays(days);
            var view = Build(status, Es);
            Assert.Equal(DashboardLevel.Learning, view.Level);
            Assert.Equal("Protegido, en modo aprendizaje", view.Headline);
            Assert.Equal(es, view.Detail);
            Assert.Null(view.ActionId);
            Assert.Equal(en, Build(status, En).Detail);
            Assert.Equal("Protected, learning", Build(status, En).Headline);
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
        public void Pending_things_come_before_the_proposal_to_turn_freezing_on()
        {
            var status = DashboardSamples.Status("propose");
            status.Frozen.Add(new FrozenGroupView { Group = "g" });
            Assert.Equal("review", Build(status, Es).ActionId);
        }

        [Fact]
        public void Proposal_to_turn_freezing_on()
        {
            var view = Build(DashboardSamples.Status("propose"), Es);
            Assert.Equal(DashboardLevel.Attention, view.Level);
            Assert.Equal("Activa la protección completa", view.Headline);
            Assert.Equal("El aprendizaje terminó: activa el congelado para frenar a los ladrones.", view.Detail);
            Assert.Equal("Activar", view.ActionText);
            Assert.Equal("enable-freezing", view.ActionId);
            var en = Build(DashboardSamples.Status("propose"), En);
            Assert.Equal("Turn on full protection", en.Headline);
            Assert.Equal("Turn on", en.ActionText);
        }

        [Fact]
        public void Protected_cards_show_the_counts()
        {
            var view = Build(DashboardSamples.Status("protected"), Es);
            Assert.Equal(new[] { DashboardCardKind.Decoys, DashboardCardKind.RealFiles, DashboardCardKind.Internet, DashboardCardKind.Freezing }, view.Cards.Select(c => c.Kind));
            var (decoys, files, internet, freezing) = (view.Cards[0], view.Cards[1], view.Cards[2], view.Cards[3]);
            Assert.Equal(("Cebos", "9 activos", "Activo", ChipTone.Good), (decoys.Title, decoys.Value, decoys.Chip, decoys.ChipTone));
            Assert.Equal("Archivos trampa donde buscan los ladrones.", decoys.Detail);
            Assert.Equal(("Tus archivos", "14 vigilados", "Activo", ChipTone.Good), (files.Title, files.Value, files.Chip, files.ChipTone));
            Assert.Equal("Contraseñas, sesiones y carteras de tus programas.", files.Detail);
            Assert.Equal(("Internet", "1 sin internet", "Activo"), (internet.Title, internet.Value, internet.Chip));
            Assert.Equal("Ver", internet.ActionText);
            Assert.Equal("notices", internet.ActionId);
            Assert.Equal(("Congelado", "Activado", "Activo", ChipTone.Good), (freezing.Title, freezing.Value, freezing.Chip, freezing.ChipTone));
            Assert.Equal("Quien abre un cebo o un archivo que no es suyo se congela.", freezing.Detail);
            Assert.Null(freezing.ActionId);
            Assert.Null(decoys.ActionId);

            var en = Build(DashboardSamples.Status("protected"), En).Cards;
            Assert.Equal(("Decoys", "9 active"), (en[0].Title, en[0].Value));
            Assert.Equal(("Your files", "14 watched"), (en[1].Title, en[1].Value));
            Assert.Equal("1 without internet", en[2].Value);
            Assert.Equal(("Freezing", "On"), (en[3].Title, en[3].Value));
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
        public void Internet_counts_only_the_programs_really_cut_off()
        {
            var status = DashboardSamples.Status("protected");
            status.WithoutInternet.Clear();
            status.WithoutInternet.Add(new NetworkNoticeView { Id = "a", Enforced = true, Dismissed = true });
            status.WithoutInternet.Add(new NetworkNoticeView { Id = "b", Enforced = false });
            status.WithoutInternet.Add(new NetworkNoticeView { Id = "c", Enforced = true });
            Assert.Equal("2 sin internet", Build(status, Es).Cards[2].Value);
        }

        [Fact]
        public void Learning_cards_only_warn_and_freezing_waits()
        {
            var status = DashboardSamples.Status("learning");
            status.LearningEndsUtc = Now.AddDays(1.4);
            var cards = Build(status, Es).Cards;
            Assert.All(cards.Take(2), c => Assert.Equal(("Solo avisa", ChipTone.Warn), (c.Chip, c.ChipTone)));
            Assert.Equal(("En aprendizaje", "Empieza dentro de 2 días.", "Aprendiendo", ChipTone.Warn), (cards[3].Value, cards[3].Detail, cards[3].Chip, cards[3].ChipTone));
            Assert.Null(cards[3].ActionId);
            status.LearningEndsUtc = Now.AddHours(5);
            Assert.Equal("Empieza dentro de 1 día.", Build(status, Es).Cards[3].Detail);
            Assert.Equal("Starts in 1 day.", Build(status, En).Cards[3].Detail);
            Assert.Equal(("Learning", "Learning"), (Build(status, En).Cards[3].Value, Build(status, En).Cards[3].Chip));
            Assert.Equal("Warns only", Build(status, En).Cards[0].Chip);
        }

        [Fact]
        public void Freezing_off_after_learning_offers_to_turn_it_on()
        {
            var freezing = Build(DashboardSamples.Status("propose"), Es).Cards[3];
            Assert.Equal(("Desactivado", "Actívalo para congelar a los ladrones.", "Desactivado", ChipTone.Muted), (freezing.Value, freezing.Detail, freezing.Chip, freezing.ChipTone));
            Assert.Equal(("Activar", "enable-freezing"), (freezing.ActionText, freezing.ActionId));
            Assert.Equal(("Off", "Off"), (Build(DashboardSamples.Status("propose"), En).Cards[3].Value, Build(DashboardSamples.Status("propose"), En).Cards[3].Chip));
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
