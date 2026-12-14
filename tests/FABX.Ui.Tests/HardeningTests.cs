using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Fabx.Core.Engine;
using Fabx.Core.State;
using Xunit;
using EngineAlert = Fabx.Core.Engine.AlertView;

namespace Fabx.Ui.Tests
{
    /// <summary>What the windows may show: a signer only when it is valid, and nothing that hides or reorders text.</summary>
    public class HardeningTests
    {
        private static readonly Texts Es = Texts.For(new CultureInfo("es"));
        private static readonly Texts En = Texts.For(new CultureInfo("en"));
        private const string Evil = "\u202Eexe.emorhc";

        private static bool Hidden(char c)
        {
            var cat = char.GetUnicodeCategory(c);
            return cat == UnicodeCategory.Control || cat == UnicodeCategory.Format || cat == UnicodeCategory.LineSeparator || cat == UnicodeCategory.ParagraphSeparator;
        }

        /// <summary>Everything a view can show must be free of hidden characters (the views' own CRLF between lines is allowed).</summary>
        private static void AssertVisible(string text) =>
            Assert.DoesNotContain(text.Replace("\r\n", "").Replace("\n", ""), Hidden);

        private static void AssertVisible(IEnumerable<string> texts) { foreach (var t in texts) AssertVisible(t); }

        private static void AssertDoesNotContain(string text, Func<char, bool> pred) => Assert.DoesNotContain(text, c => pred(c));

        private static MemberView Fake(string state = "Invalid", string path = @"C:\Users\ana\Downloads\Tool.exe") =>
            new() { Pid = 7, ImagePath = path, Signer = "Google LLC", SignatureState = state, Sha256 = "AB12" };

        // ---- signer ----

        [Theory]
        [InlineData("es", "firma no válida")]
        [InlineData("en", "invalid signature")]
        public void An_invalid_signature_never_shows_the_claimed_signer(string lang, string expected)
        {
            var t = Texts.For(new CultureInfo(lang));
            var group = new FrozenGroupView { Group = "g", Kind = FreezeKind.Decoy, Culprit = Fake(), Launcher = Fake(), Members = { Fake() }, Reason = "r" };
            var alert = FreezeAlertView.From(group, t);
            Assert.DoesNotContain("Google LLC", string.Join("\n", alert.Lines) + alert.Details);
            Assert.Contains(expected, alert.Lines[0]);
            Assert.Contains(expected, alert.Details);

            var confirm = ConfirmView.ForRelease(group, t);
            Assert.Equal(expected, confirm.Signer);

            var notice = new NetworkNoticeView { Id = "n", ImagePath = @"C:\Users\ana\Downloads\Tool.exe", Signer = "Google LLC", SignatureState = "Invalid", Sha256 = "CD34", Enforced = true, ProgramApprovable = true };
            Assert.Equal(expected, ConfirmView.ForNetwork(notice, false, t).Signer);
            var toast = NoticeView.From(notice, t);
            Assert.DoesNotContain("Google LLC", toast.Details);
            Assert.Contains(expected, toast.Details);
        }

        [Fact]
        public void A_valid_signature_shows_its_signer_and_anything_else_says_unsigned()
        {
            var valid = ConfirmView.ForRelease(new FrozenGroupView { Kind = FreezeKind.Decoy, Culprit = Fake("Valid") }, Es);
            Assert.Equal("Google LLC", valid.Signer);
            foreach (var state in new[] { "Unsigned", "", "garbage" })
                Assert.Equal("sin firmar", ConfirmView.ForRelease(new FrozenGroupView { Kind = FreezeKind.Decoy, Culprit = Fake(state) }, Es).Signer);
            Assert.Equal("—", ConfirmView.ForRelease(new FrozenGroupView { Kind = FreezeKind.Other }, Es).Signer);
        }

        [Fact]
        public void A_valid_signature_without_a_name_is_not_called_unsigned()
        {
            var view = ConfirmView.ForRelease(new FrozenGroupView { Kind = FreezeKind.Decoy, Culprit = new MemberView { ImagePath = @"C:\a.exe", SignatureState = "Valid", Signer = "" } }, Es);
            Assert.Equal("firma válida (sin nombre)", view.Signer);
            var en = ConfirmView.ForRelease(new FrozenGroupView { Kind = FreezeKind.Decoy, Culprit = new MemberView { ImagePath = @"C:\a.exe", SignatureState = "Valid", Signer = null } }, En);
            Assert.Equal("valid signature (no name)", en.Signer);
        }

        [Fact]
        public void Helper_failure_texts_are_localized()
        {
            Assert.Equal("CreatePrivateNamespace falló (código 5)", Es.ApiFailed("CreatePrivateNamespace", 5));
            Assert.Equal("CreatePrivateNamespace failed (code 5)", En.ApiFailed("CreatePrivateNamespace", 5));
        }

        [Fact]
        public void The_network_confirmation_shows_the_real_hash()
        {
            var notice = new NetworkNoticeView { Id = "n", ImagePath = @"C:\a\b.exe", Sha256 = "9F2C41D7", SignatureState = "Unsigned", ProgramApprovable = true };
            Assert.Equal("9F2C41D7", ConfirmView.ForNetwork(notice, false, Es).Sha256);
            Assert.Equal("—", ConfirmView.ForNetwork(new NetworkNoticeView { Id = "n", ImagePath = @"C:\a\b.exe" }, false, Es).Sha256);
        }

        // ---- hidden characters ----

        [Fact]
        public void Visible_replaces_bidi_format_control_and_separator_characters_with_markers()
        {
            Assert.Equal("[U+202E]exe.emorhc", Fmt.Visible(Evil));
            Assert.Equal("a[U+200B]b[U+FEFF]c[U+061C]d[U+2066]e[U+2069]f", Fmt.Visible("a\u200Bb\uFEFFc\u061Cd\u2066e\u2069f"));
            Assert.Equal("a[U+000A]b[U+000D]c[U+0000]d[U+2028]e[U+2029]f", Fmt.Visible("a\nb\rc\0d\u2028e\u2029f"));
            Assert.Equal("[U+E0041]", Fmt.Visible(char.ConvertFromUtf32(0xE0041)));   // a tag character outside the BMP (Cf)
            Assert.Equal(@"C:\Users\ana\Tool 1.exe ñ 日本", Fmt.Visible(@"C:\Users\ana\Tool 1.exe ñ 日本"));
            Assert.Equal("", Fmt.Visible(""));
        }

        [Fact]
        public void Every_view_hides_nothing_of_what_the_service_sends()
        {
            var evilPath = @"C:\Users\ana\Downloads\" + Evil;
            var member = new MemberView { Pid = 1, ImagePath = evilPath, Signer = "Acme\u202E", SignatureState = "Valid", Sha256 = "AB\u200B12", Reason = "r\u202Ex\nz" };
            foreach (var kind in Enum.GetValues(typeof(FreezeKind)).Cast<FreezeKind>())
            {
                var group = new FrozenGroupView
                {
                    Group = "g", Kind = kind, Culprit = member, Launcher = member, Members = { member }, Reason = "motivo\u202E", ResourceLabel = "cebo\u2066",
                    FrozenUtc = new DateTime(2026, 12, 8, 1, 2, 3, DateTimeKind.Utc),
                };
                var alert = FreezeAlertView.From(group, Es);
                AssertVisible(alert.Lines);
                AssertVisible(alert.Details);
                var confirm = ConfirmView.ForRelease(group, Es);
                AssertVisible(new[] { confirm.ProgramName, confirm.ImagePath, confirm.Signer, confirm.Sha256, confirm.Consequence, confirm.Title });
            }
            var notice = new NetworkNoticeView { Id = "n", ImagePath = evilPath, Signer = "Acme\u202E", SignatureState = "Valid", Sha256 = "AB\u200B", Reason = "rr\u202E", Enforced = true, ProgramApprovable = true, FolderApprovable = true };
            foreach (var enforced in new[] { true, false })
            {
                notice.Enforced = enforced;
                var toast = NoticeView.From(notice, Es);
                AssertVisible(new[] { toast.ProgramName, toast.Text, toast.Details });
            }
            foreach (var whole in new[] { false, true })
            {
                var c = ConfirmView.ForNetwork(notice, whole, Es);
                AssertVisible(new[] { c.ProgramName, c.ImagePath, c.Signer, c.Sha256, c.Consequence });
            }
            Assert.Equal("[U+202E]exe.emorhc", ConfirmView.ForNetwork(notice, false, Es).ProgramName);
            Assert.Contains("[U+202E]", ConfirmView.ForNetwork(notice, false, Es).ImagePath);

            var entry = new HistoryEntry { TimeUtc = DateTime.UtcNow, Verdict = "Freeze", Reason = "r\u202E", ImagePath = evilPath, Resource = "x\u200Fy" };
            var list = HistoryRows.EntryForList(entry);
            AssertVisible(list.Cells);
            AssertVisible(list.ToolTip!);
            AssertVisible(HistoryRows.Notice(notice, Es));
            AssertVisible(HistoryRows.Approval(new ApprovalView { Kind = ApprovalKind.Network, ExeName = "a\u202E.exe", Signer = "S\u202E", Folder = null }, Es));
            AssertVisible(HistoryRows.Approval(new ApprovalView { Kind = ApprovalKind.Network, Folder = @"C:\a\u202E", Resource = "r\u202E" }, Es));

            var batch = new AlertBatch(new EngineAlert { Reason = "algo\u202E pasó", ImagePath = evilPath }, 2);
            AssertVisible(batch.Text(Es));
            AssertVisible(batch.ProgramName);
        }

        [Fact]
        public void The_helpers_messages_hide_nothing_either()
        {
            AssertVisible(Es.ApproveFailed("boom\u202E\n"));
            AssertVisible(En.ApproveMaybeDone("boom\u202E\n"));
        }

        // ---- the Yes button's delay (pure) ----

        [Fact]
        public void Yes_is_enabled_one_second_after_the_window_is_activated_and_again_after_every_reactivation()
        {
            var t0 = new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc);
            var gate = new YesGate(TimeSpan.FromSeconds(1));
            Assert.False(gate.IsEnabled(t0));                                  // never activated
            gate.Activated(t0);
            Assert.False(gate.IsEnabled(t0));
            Assert.False(gate.IsEnabled(t0.AddMilliseconds(999)));
            Assert.True(gate.IsEnabled(t0.AddSeconds(1)));
            Assert.True(gate.IsEnabled(t0.AddMinutes(5)));
            gate.Deactivated();
            Assert.False(gate.IsEnabled(t0.AddMinutes(5)));                    // another window is in front
            gate.Activated(t0.AddMinutes(5));
            Assert.False(gate.IsEnabled(t0.AddMinutes(5).AddMilliseconds(500)));
            Assert.True(gate.IsEnabled(t0.AddMinutes(5).AddSeconds(1)));
            Assert.False(gate.IsEnabled(t0.AddMinutes(5).AddSeconds(-1)));     // a clock that went back
        }

        [Fact]
        public void Yes_starts_disabled_in_the_window_and_follows_the_gate() => WindowsSmokeTests.Sta("es", t =>
        {
            var view = ConfirmView.ForRelease(new FrozenGroupView { Kind = FreezeKind.Decoy, Culprit = Fake("Unsigned") }, t);
            using var form = new ConfirmWindow(view, t);
            _ = form.Handle;
            var yes = form.Descendants<System.Windows.Forms.Button>().Single(b => b.Text == view.YesText);
            var cancel = form.Descendants<System.Windows.Forms.Button>().Single(b => b.Text == t.ConfirmCancel);
            Assert.False(yes.Enabled);
            Assert.True(cancel.Enabled);
            var t0 = DateTime.UtcNow;
            form.Gate.Activated(t0);
            form.RefreshYes(t0.AddMilliseconds(100));
            Assert.False(yes.Enabled);
            form.RefreshYes(t0.AddSeconds(2));
            Assert.True(yes.Enabled);
            form.Gate.Deactivated();
            form.RefreshYes(t0.AddSeconds(3));
            Assert.False(yes.Enabled);
        });
    }
}
