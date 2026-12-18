using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Fabx.Core.Engine;
using Fabx.Core.State;
using Xunit;

namespace Fabx.Ui.Tests
{
    public class WindowsSmokeTests
    {
        public static IEnumerable<object[]> Cultures() { yield return new object[] { "es" }; yield return new object[] { "en" }; }

        /// <summary>Runs the body on its own STA thread (with the culture) and rethrows what it threw.</summary>
        internal static void Sta(string culture, Action<Texts> body)
        {
            Exception? error = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var c = new CultureInfo(culture);
                    CultureInfo.CurrentUICulture = c;
                    body(Texts.For(c));
                }
                catch (Exception e) { error = e; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(120)), "the window thread did not finish");
            if (error != null) throw new Exception("window test failed", error);
        }

        /// <summary>A form that was never shown is not Visible, so Button.PerformClick does nothing: raise the click directly.</summary>
        internal static void Click(Button button) =>
            typeof(Button).GetMethod("OnClick", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(button, new object[] { EventArgs.Empty });

        /// <summary>LinkLabel raises LinkClicked (mouse and keyboard); call it the way the control does.</summary>
        internal static void ClickLink(LinkLabel link) =>
            typeof(LinkLabel).GetMethod("OnLinkClicked", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(link, new object[] { new LinkLabelLinkClickedEventArgs(link.Links[0]) });

        internal static int ScreenX(Control c) => c.PointToScreen(Point.Empty).X;
        internal static int ScreenY(Control c) => c.PointToScreen(Point.Empty).Y;

        internal static bool PressEscape(Form form) =>
            (bool)typeof(Form).GetMethod("ProcessDialogKey", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(form, new object[] { Keys.Escape })!;

        /// <summary>Shows the form far off screen without activating it (a test never takes the user's focus), then closes it.</summary>
        internal static void ShowOffScreen(Form form)
        {
            if (form is ThemedForm themed) themed.ActivateOnShow = false;
            if (form is ToastForm toast) toast.ManagedPlacement = true;
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-30000, -30000);
            form.Show();
            Application.DoEvents();
        }

        private static void ShowOffScreenAndClose(Form form)
        {
            ShowOffScreen(form);
            form.Close();
            form.Dispose();
            Assert.True(form.IsDisposed);
        }

        private static FrozenGroupView Group(FreezeKind kind) => new()
        {
            Group = "g", Kind = kind, QuarantinesFile = true, Reason = "motivo", ResourceLabel = "cebo",
            Culprit = new MemberView { ImagePath = @"C:\Users\Test\x.exe", Sha256 = "AB" },
            Launcher = new MemberView { ImagePath = @"C:\Users\Test\l.exe" },
        };

        private static NetworkNoticeView Notice(bool enforced = true, string id = "n") => new() { Id = id, ImagePath = @"C:\Users\Test\x.exe", Enforced = enforced, ProgramApprovable = true, FolderApprovable = true };

        [Theory, MemberData(nameof(Cultures))]
        public void AlertWindow_is_always_on_top_in_the_taskbar_and_can_flash_its_button(string culture) => Sta(culture, t =>
        {
            var form = new AlertWindow(FreezeAlertView.From(Group(FreezeKind.Decoy), t), t);
            Assert.True(form.TopMost);
            Assert.True(form.ShowInTaskbar);
            ShowOffScreen(form);
            AlertWindow.FlashTaskbarButton(form.Handle);   // FLASHW_ALL | FLASHW_TIMERNOFG: it must not throw, whatever Windows decides
            form.Close(); form.Dispose();
            // A decision toast is on top as well (it does not take the focus, so a keystroke meant for another window never lands on it).
            var toast = new NetworkToast(NoticeView.From(Notice(), t), t);
            Assert.True(toast.TopMost);
            toast.Dispose();
        });

        [Theory, MemberData(nameof(Cultures))]
        public void AlertWindow_opens_and_closes_for_every_kind(string culture) => Sta(culture, t =>
        {
            foreach (FreezeKind kind in Enum.GetValues(typeof(FreezeKind)))
            {
                var form = new AlertWindow(FreezeAlertView.From(Group(kind), t), t);
                string? chosen = null;
                form.Chosen += id => chosen = id;
                Assert.True(form.TopMost);
                ShowOffScreenAndClose(form);
                Assert.Null(chosen);
            }
        });

        [Theory, MemberData(nameof(Cultures))]
        public void AlertWindow_buttons_raise_Chosen(string culture) => Sta(culture, t =>
        {
            var form = new AlertWindow(FreezeAlertView.From(Group(FreezeKind.Decoy), t), t);
            var chosen = new List<string>();
            form.Chosen += chosen.Add;
            _ = form.Handle;
            var buttons = form.Descendants<Button>().ToList();
            Assert.Contains(buttons, b => b.Text == t.CloseAndQuarantine);
            Assert.Contains(buttons, b => b.Text == t.ItsMine);
            Click(buttons.First(b => b.Text == t.CloseAndQuarantine));
            Click(buttons.First(b => b.Text == t.ItsMine));
            form.Dispose();
            Assert.Equal(new[] { Actions.Close, Actions.Allow }, chosen);
        });

        [Theory, MemberData(nameof(Cultures))]
        public void AlertWindow_starts_on_a_neutral_control_and_escape_closes_without_deciding(string culture) => Sta(culture, t =>
        {
            var form = new AlertWindow(FreezeAlertView.From(Group(FreezeKind.Decoy), t), t);
            var chosen = new List<string>();
            form.Chosen += chosen.Add;
            _ = form.Handle;
            var active = Assert.IsType<LinkLabel>(form.ActiveControl);
            Assert.Equal(t.ViewDetails, active.Text);
            Assert.Null(form.AcceptButton);   // Enter cannot close or approve
            Assert.Null(form.CancelButton);

            ShowOffScreen(form);
            Assert.True(PressEscape(form));
            Application.DoEvents();
            Assert.True(form.IsDisposed);
            Assert.Empty(chosen);
        });

        [Theory, MemberData(nameof(Cultures))]
        public void Buttons_that_need_UAC_are_themed_flat_buttons_with_a_shield_image(string culture) => Sta(culture, t =>
        {
            var alert = new AlertWindow(FreezeAlertView.From(Group(FreezeKind.Decoy), t), t, Theme.Dark);
            var allow = alert.Descendants<Button>().Single(b => b.Text == t.ItsMine);
            Assert.Equal(FlatStyle.Flat, allow.FlatStyle);
            Assert.NotNull(allow.Image);
            Assert.Equal(allow.LogicalToDeviceUnits(16), allow.Image!.Width);
            Assert.Equal(Theme.Dark.ButtonBack, allow.BackColor);
            Assert.Null(alert.Descendants<Button>().Single(b => b.Text == t.CloseAndQuarantine).Image);
            _ = alert.Handle;
            alert.Dispose();

            var toast = new NetworkToast(NoticeView.From(Notice(), t), t);
            var images = toast.Descendants<Button>().ToDictionary(b => b.Text, b => b.Image);
            Assert.NotNull(images[t.AllowInternet]);
            Assert.Null(images[t.KeepBlocked]);
            Assert.Null(images[t.CloseProgram]);
            toast.Dispose();
        });

        [Theory, MemberData(nameof(Cultures))]
        public void The_highlighted_button_is_never_an_approval(string culture) => Sta(culture, t =>
        {
            var toast = new NetworkToast(NoticeView.From(Notice(), t), t, Theme.Light);
            var texts = toast.Descendants<Button>().Select(b => b.Text).ToList();
            Assert.Equal(new[] { t.AllowInternet, t.KeepBlocked, t.CloseProgram }, texts);   // the design's order
            Button B(string text) => toast.Descendants<Button>().Single(b => b.Text == text);
            Assert.Equal(Theme.Light.ButtonBack, B(t.AllowInternet).BackColor);
            Assert.Equal(Theme.Light.Accent, B(t.KeepBlocked).BackColor);
            Assert.Equal(Theme.Light.ButtonBack, B(t.CloseProgram).BackColor);
            toast.Dispose();

            // Whatever the order, a button that needs UAC is never the primary one.
            var only = new InfoToast("a", "b", t, "c", theme: Theme.Light);
            Assert.Equal(Theme.Light.Accent, only.Descendants<Button>().Single().BackColor);   // not an approval: still highlighted
            only.Dispose();

            var alert = new AlertWindow(FreezeAlertView.From(Group(FreezeKind.Decoy), t), t, Theme.Light);
            Assert.Equal(Theme.Light.Accent, alert.Descendants<Button>().Single(b => b.Text == t.CloseAndQuarantine).BackColor);
            Assert.Equal(Theme.Light.ButtonBack, alert.Descendants<Button>().Single(b => b.Text == t.ItsMine).BackColor);
            alert.Dispose();
        });

        [Theory, MemberData(nameof(Cultures))]
        public void Captions_say_only_FABX_and_headings_are_large_with_a_glyph(string culture) => Sta(culture, t =>
        {
            var decoy = new AlertWindow(FreezeAlertView.From(Group(FreezeKind.Decoy), t), t, Theme.Light);
            Assert.Equal("FABX", decoy.Text);
            var heading = decoy.Descendants<Label>().Single(l => l.Text == t.AlertTitle);
            Assert.Equal(12f, heading.Font.SizeInPoints);
            Assert.Equal(Theme.Light.Fore, heading.ForeColor);
            var glyph = decoy.Descendants<PictureBox>().Single();
            Assert.NotNull(glyph.Image);
            Assert.Equal(decoy.LogicalToDeviceUnits(20), glyph.Image.Width);
            Assert.True(ReferenceEquals(glyph.Parent, heading.Parent));
            decoy.Dispose();

            var admin = new AlertWindow(FreezeAlertView.From(Group(FreezeKind.AdminRun), t), t, Theme.Light);
            Assert.Equal(Theme.Light.Danger, admin.Descendants<Label>().Single(l => l.Text == t.AlertTitle).ForeColor);
            admin.Dispose();

            var confirm = new ConfirmWindow(ConfirmView.ForRelease(Group(FreezeKind.Decoy), t), t, Theme.Light);
            Assert.Equal("FABX", confirm.Text);
            var confirmHeading = confirm.Descendants<Label>().Single(l => l.Text == ConfirmView.ForRelease(Group(FreezeKind.Decoy), t).Title);
            Assert.Equal(12f, confirmHeading.Font.SizeInPoints);
            Assert.NotNull(confirm.Descendants<PictureBox>().Single().Image);
            confirm.Dispose();

            var toast = new NetworkToast(NoticeView.From(Notice(), t), t, Theme.Light);
            Assert.Equal(12f, toast.Descendants<Label>().Single(l => l.Text == "x.exe").Font.SizeInPoints);
            toast.Dispose();
        });

        [Theory, MemberData(nameof(Cultures))]
        public void AlertWindow_has_the_details_link_at_the_left_and_the_decisions_right_on_one_row(string culture) => Sta(culture, t =>
        {
            var form = new AlertWindow(FreezeAlertView.From(Group(FreezeKind.Decoy), t), t);
            ShowOffScreen(form);
            var link = form.Descendants<LinkLabel>().Single(l => l.Text == t.ViewDetails);
            var block = form.Descendants<Button>().Single(b => b.Text == t.CloseAndQuarantine);
            var allow = form.Descendants<Button>().Single(b => b.Text == t.ItsMine);
            Assert.True(ScreenX(link) < ScreenX(block));
            Assert.True(ScreenX(block) < ScreenX(allow));   // blocking first, then the approval
            Assert.Equal(ScreenY(block), ScreenY(allow));
            Assert.True(Math.Abs(ScreenY(link) + link.Height / 2 - (ScreenY(block) + block.Height / 2)) <= block.Height / 2);
            var row = link.Parent;   // the row that holds the link and the buttons
            var rowRight = ScreenX(row) + row.Width;
            Assert.True(rowRight - (ScreenX(allow) + allow.Width) <= allow.LogicalToDeviceUnits(16), "the buttons are right aligned");

            // The link still shows and hides the details.
            var details = form.Descendants<TextBox>().Single();
            Assert.False(details.Visible);
            ClickLink(link);
            Assert.True(details.Visible);
            Assert.Equal(t.HideDetails, link.Text);
            form.Close(); form.Dispose();
        });

        [Theory, MemberData(nameof(Cultures))]
        public void Toasts_have_a_header_row_and_the_close_cross_decides_nothing(string culture) => Sta(culture, t =>
        {
            var form = new NetworkToast(NoticeView.From(Notice(), t), t);
            var chosen = new List<string>();
            form.Chosen += chosen.Add;
            Assert.Contains(form.Descendants<Label>(), l => l.Text == "FABX");
            var shield = form.Descendants<PictureBox>().Single();
            Assert.Equal(shield.LogicalToDeviceUnits(16), shield.Image.Width);
            var cross = form.Descendants<Label>().Single(l => l.Text == "\u00D7");
            ShowOffScreen(form);
            typeof(Control).GetMethod("OnClick", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(cross, new object[] { EventArgs.Empty });
            Application.DoEvents();
            Assert.True(form.IsDisposed);
            Assert.Empty(chosen);

            foreach (var other in new ToastForm[] { new InfoToast("a", "b", t) })
            {
                Assert.Contains(other.Descendants<Label>(), l => l.Text == "FABX");
                Assert.Contains(other.Descendants<Label>(), l => l.Text == "\u00D7");
                Assert.Single(other.Descendants<PictureBox>());
                other.Dispose();
            }
        });

        [Theory, MemberData(nameof(Cultures))]
        public void Toast_folder_option_is_a_link_under_the_buttons_only_when_approvable(string culture) => Sta(culture, t =>
        {
            var toast = new NetworkToast(NoticeView.From(Notice(), t), t);
            var link = toast.Descendants<LinkLabel>().Single();
            Assert.Equal(t.AllowFolderAlways, link.Text);
            Assert.DoesNotContain(toast.Descendants<Button>(), b => b.Text == t.AllowFolderAlways);
            ShowOffScreen(toast);
            var buttons = toast.Descendants<Button>().ToList();
            Assert.True(buttons.All(b => ScreenY(b) == ScreenY(buttons[0])), "the three buttons share one row");
            Assert.True(ScreenY(link) > ScreenY(buttons[0]) + buttons[0].Height - 1);
            toast.Close(); toast.Dispose();

            var noFolder = Notice(); noFolder.FolderApprovable = false;
            var plain = new NetworkToast(NoticeView.From(noFolder, t), t);
            Assert.Empty(plain.Descendants<LinkLabel>());
            plain.Dispose();
        });

        [Theory, MemberData(nameof(Cultures))]
        public void Toasts_are_not_activating_and_hide_after_20_seconds(string culture) => Sta(culture, t =>
        {
            var toasts = new ToastForm[]
            {
                new NetworkToast(NoticeView.From(Notice(), t), t),
                new NetworkToast(NoticeView.From(Notice(enforced: false), t), t),
                new InfoToast(t.AlertTitle, "texto", t),
                new InfoToast(t.AlertTitle, "texto", t, "Abrir", "open"),
            };
            foreach (var toast in toasts)
            {
                Assert.Equal(TimeSpan.FromSeconds(20), toast.AutoHideAfter);
                _ = toast.Handle;
                var ex = GetWindowLong(toast.Handle, -20);
                Assert.NotEqual(0, ex & 0x08000000);   // WS_EX_NOACTIVATE
                Assert.NotEqual(0, ex & 0x00000080);   // WS_EX_TOOLWINDOW
                Assert.False(toast.ShowInTaskbar);
                toast.Dispose();
                Assert.True(toast.IsDisposed);
            }
        });

        [Fact]
        public void Toast_goes_to_the_bottom_right_of_the_working_area()
        {
            var area = new Rectangle(0, 0, 1920, 1040);
            var location = ToastForm.LocationFor(area, new Size(300, 100), margin: 16);
            Assert.Equal(new Point(1920 - 300 - 16, 1040 - 100 - 16), location);
        }

        [Fact]
        public void Toast_stack_layout_goes_upward_with_a_gap()
        {
            var area = new Rectangle(0, 0, 1920, 1040);
            var p = ToastStack.Positions(area, new[] { new Size(300, 100), new Size(320, 80), new Size(300, 120) }, margin: 16, gap: 8);
            Assert.Equal(new Point(1920 - 300 - 16, 1040 - 100 - 16), p[0]);
            Assert.Equal(new Point(1920 - 320 - 16, p[0].Y - 8 - 80), p[1]);
            Assert.Equal(new Point(1920 - 300 - 16, p[1].Y - 8 - 120), p[2]);
        }

        [Theory, MemberData(nameof(Cultures))]
        public void Toast_stack_places_new_toasts_above_and_reflows_when_one_closes(string culture) => Sta(culture, t =>
        {
            var area = new Rectangle(0, 0, 1920, 1040);
            var stack = new ToastStack(() => area, toast => { _ = toast.Handle; });
            var a = new InfoToast("a", "uno", t);
            var b = new InfoToast("b", "dos", t);
            var c = new InfoToast("c", "tres", t);
            stack.Add(a); stack.Add(b); stack.Add(c);
            Assert.Equal(3, stack.Count);

            Assert.Equal(area.Bottom - ToastStack.Margin(a) - ToastStack.SizeOf(a).Height, a.Location.Y);
            Assert.Equal(a.Location.Y - ToastStack.Gap(a) - ToastStack.SizeOf(b).Height, b.Location.Y);
            Assert.Equal(b.Location.Y - ToastStack.Gap(a) - ToastStack.SizeOf(c).Height, c.Location.Y);

            a.Close();
            a.Dispose();
            Assert.Equal(2, stack.Count);
            Assert.Equal(area.Bottom - ToastStack.Margin(b) - ToastStack.SizeOf(b).Height, b.Location.Y);   // b dropped to the corner
            Assert.Equal(b.Location.Y - ToastStack.Gap(b) - ToastStack.SizeOf(c).Height, c.Location.Y);
            b.Dispose(); c.Dispose();
        });

        [Theory, MemberData(nameof(Cultures))]
        public void A_toast_shown_twice_has_one_hide_timer(string culture) => Sta(culture, t =>
        {
            var toast = new InfoToast("a", "b", t);
            _ = toast.Handle;
            var onShown = typeof(Form).GetMethod("OnShown", BindingFlags.NonPublic | BindingFlags.Instance)!;
            onShown.Invoke(toast, new object[] { EventArgs.Empty });
            onShown.Invoke(toast, new object[] { EventArgs.Empty });
            Assert.Equal(1, toast.HideTimersCreated);
            toast.Dispose();
        });

        [Theory, MemberData(nameof(Cultures))]
        public void Toast_buttons_raise_Chosen(string culture) => Sta(culture, t =>
        {
            var form = new NetworkToast(NoticeView.From(Notice(), t), t);
            var chosen = new List<string>();
            form.Chosen += chosen.Add;
            _ = form.Handle;
            foreach (var b in form.Descendants<Button>().ToList()) Click(b);
            foreach (var l in form.Descendants<LinkLabel>().ToList()) ClickLink(l);
            form.Dispose();
            Assert.Equal(new[] { Actions.AllowInternet, Actions.KeepBlocked, Actions.Close, Actions.AllowFolder }, chosen);
        });

        private static HistoryWindow SampleHistory(Texts t)
        {
            var form = new HistoryWindow(t);
            form.SetData(
                new[] { new HistoryEntry { TimeUtc = DateTime.UtcNow, Verdict = "Freeze", Reason = "motivo", ImagePath = @"C:\a.exe" }, new HistoryEntry { TimeUtc = DateTime.UtcNow, Verdict = "LogOnly", Reason = "otro" } },
                new[] { new ApprovalView { Id = "a1", Kind = ApprovalKind.Network, ExeName = "a.exe", Signer = "Acme" }, new ApprovalView { Id = "a2", Kind = ApprovalKind.AdminRun, Sha256 = "AB" } },
                new[] { Notice(id: "n1"), new NetworkNoticeView { Id = "d", ImagePath = @"C:\Users\Test\d.exe", Enforced = true, Dismissed = true } });
            return form;
        }

        [Theory, MemberData(nameof(Cultures))]
        public void HistoryWindow_opens_with_data_and_with_none(string culture) => Sta(culture, t =>
        {
            ShowOffScreenAndClose(new HistoryWindow(t));
            var form = SampleHistory(t);
            var chosen = new List<string>();
            form.Chosen += chosen.Add;
            _ = form.Handle;
            form.SelectApproval(0);
            Click(form.Descendants<Button>().First(b => b.Text == t.RemoveApproval));
            Assert.Equal(new[] { Actions.RemoveApproval + ":a1" }, chosen);
            ShowOffScreenAndClose(form);
        });

        [Theory, MemberData(nameof(Cultures))]
        public void HistoryWindow_keeps_the_selected_approval_and_notice_when_the_data_is_replaced(string culture) => Sta(culture, t =>
        {
            var form = SampleHistory(t);
            _ = form.Handle;
            form.SelectApproval(1);
            form.SelectNotice(0);
            Assert.Equal("a2", form.SelectedApprovalId);
            Assert.Equal("n1", form.SelectedNoticeId);

            // The same data again, in another order: the selection follows the ids.
            form.SetData(new HistoryEntry[0],
                new[] { new ApprovalView { Id = "a3", Kind = ApprovalKind.Network, ExeName = "c.exe" }, new ApprovalView { Id = "a2", Kind = ApprovalKind.AdminRun, Sha256 = "AB" } },
                new[] { new NetworkNoticeView { Id = "d", ImagePath = @"C:\Users\Test\d.exe", Enforced = true }, Notice(id: "n1") });
            Assert.Equal("a2", form.SelectedApprovalId);
            Assert.Equal("n1", form.SelectedNoticeId);
            Click(form.Descendants<Button>().First(b => b.Text == t.RemoveApproval));

            // What was selected is gone: nothing is selected (never another item).
            form.SetData(new HistoryEntry[0], new[] { new ApprovalView { Id = "a3", Kind = ApprovalKind.Network, ExeName = "c.exe" } }, new NetworkNoticeView[0]);
            Assert.Null(form.SelectedApprovalId);
            Assert.Null(form.SelectedNoticeId);
            form.Dispose();
        });

        [Theory, MemberData(nameof(Cultures))]
        public void HistoryWindow_notices_are_actionable_including_dismissed_ones(string culture) => Sta(culture, t =>
        {
            var form = SampleHistory(t);
            var chosen = new List<string>();
            form.Chosen += chosen.Add;
            _ = form.Handle;
            Button B(string text) => form.Descendants<Button>().Single(b => b.Text == text);

            Assert.False(B(t.AllowInternet).Enabled);   // nothing selected yet
            form.SelectNotice(0);
            Assert.True(B(t.AllowInternet).Enabled);
            Assert.True(B(t.AllowFolderAlways).Enabled);
            Assert.True(B(t.CloseProgram).Enabled);
            Click(B(t.AllowInternet)); Click(B(t.AllowFolderAlways)); Click(B(t.CloseProgram));
            Assert.Equal(new[] { Actions.AllowInternet + ":n1", Actions.AllowFolder + ":n1", Actions.Close + ":n1" }, chosen);

            chosen.Clear();
            form.SelectNotice(1);   // dismissed, not approvable: only closing it is offered
            Assert.False(B(t.AllowInternet).Enabled);
            Assert.False(B(t.AllowFolderAlways).Enabled);
            Assert.True(B(t.CloseProgram).Enabled);
            Click(B(t.CloseProgram));
            Assert.Equal(new[] { Actions.Close + ":d" }, chosen);
            form.Dispose();
        });

        [Theory, MemberData(nameof(Cultures))] // deferred minor: while the service is away its buttons do nothing
        public void HistoryWindow_buttons_are_disabled_while_offline(string culture) => Sta(culture, t =>
        {
            var form = SampleHistory(t);
            _ = form.Handle;
            Button B(string text) => form.Descendants<Button>().Single(b => b.Text == text);
            form.SelectNotice(0);
            form.SelectApproval(0);
            Assert.True(B(t.AllowInternet).Enabled);
            Assert.True(B(t.RemoveApproval).Enabled);

            form.SetOffline(t.NotRunning);
            Assert.False(B(t.AllowInternet).Enabled);
            Assert.False(B(t.CloseProgram).Enabled);
            Assert.False(B(t.RemoveApproval).Enabled);
            Assert.Contains(t.NotRunning, form.Text);

            form.SetOffline(null);
            Assert.True(B(t.RemoveApproval).Enabled);
            form.SelectNotice(0);
            Assert.True(B(t.AllowInternet).Enabled);
            form.Dispose();
        });

        [Theory, MemberData(nameof(Cultures))]
        public void HistoryWindow_escape_closes(string culture) => Sta(culture, t =>
        {
            var form = SampleHistory(t);
            ShowOffScreen(form);
            Assert.True(PressEscape(form));
            Application.DoEvents();
            Assert.True(form.IsDisposed);
        });

        [Theory, MemberData(nameof(Cultures))]
        public void HistoryWindow_columns_fit_their_content_and_the_last_one_fills_the_width(string culture) => Sta(culture, t =>
        {
            var form = SampleHistory(t);
            ShowOffScreen(form);
            var list = form.Descendants<ListView>().First();

            var dateText = TextRenderer.MeasureText("2026-12-08 18:30:00", form.Font).Width;
            Assert.True(list.Columns[0].Width >= dateText, "the date column shows the whole date");
            Assert.True(list.Columns[0].Width < form.LogicalToDeviceUnits(200), "...and is not wider than its content needs");

            int Filled() => list.Columns.Cast<ColumnHeader>().Sum(c => c.Width);
            Assert.True(Math.Abs(Filled() - list.ClientSize.Width) <= 2, $"columns {Filled()} vs list {list.ClientSize.Width}");
            var before = list.Columns[list.Columns.Count - 1].Width;
            form.ClientSize = new Size(form.ClientSize.Width + 300, form.ClientSize.Height);
            Application.DoEvents();
            Assert.True(list.Columns[list.Columns.Count - 1].Width > before, "the last column grows with the window");
            Assert.True(Math.Abs(Filled() - list.ClientSize.Width) <= 2);

            foreach (var other in form.Descendants<ListView>().Skip(1))
                Assert.True(Math.Abs(other.Columns.Cast<ColumnHeader>().Sum(c => c.Width) - other.ClientSize.Width) <= 2 || !other.Visible);
            form.Close(); form.Dispose();
        });

        [Theory, MemberData(nameof(Cultures))]
        public void HistoryWindow_shows_file_names_with_the_full_path_as_tooltip(string culture) => Sta(culture, t =>
        {
            var form = SampleHistory(t);
            var list = form.Descendants<ListView>().First();
            Assert.True(list.ShowItemToolTips);
            var item = list.Items.Cast<ListViewItem>().Single(i => i.ToolTipText == @"C:\a.exe");
            Assert.Equal("a.exe", item.SubItems[2].Text);
            var notices = form.Descendants<ListView>().Last();
            Assert.Equal("x.exe", notices.Items[0].SubItems[0].Text);
            Assert.Equal(@"C:\Users\Test\x.exe", notices.Items[0].ToolTipText);
            form.Dispose();
        });

        [Theory, MemberData(nameof(Cultures))]
        public void MessageWindow_shows_the_message_and_closes_with_its_one_button(string culture) => Sta(culture, t =>
        {
            var form = new MessageWindow(t.ApproveNotPending, t);
            var chosen = new List<string>();
            form.Chosen += chosen.Add;
            _ = form.Handle;
            Assert.Equal("FABX", form.Text);
            Assert.Contains(form.Descendants<Label>(), l => l.Text == t.ApproveNotPending);
            var ok = form.Descendants<Button>().Single();
            Assert.Equal(t.Understood, ok.Text);
            Assert.Same(ok, form.AcceptButton);
            Click(ok);
            Assert.Equal(new[] { Actions.Close }, chosen);
            form.Dispose();
        });

        [Theory, MemberData(nameof(Cultures))]
        public void ConfirmWindow_cancel_is_the_default_button(string culture) => Sta(culture, t =>
        {
            var view = ConfirmView.ForRelease(Group(FreezeKind.AdminRun), t);
            var form = new ConfirmWindow(view, t);
            var chosen = new List<string>();
            form.Chosen += chosen.Add;
            _ = form.Handle;
            var cancel = form.Descendants<Button>().Single(b => b.Text == t.ConfirmCancel);
            Assert.Same(cancel, form.AcceptButton);
            Assert.Same(cancel, form.CancelButton);
            Assert.Same(cancel, form.ActiveControl);
            var yes = form.Descendants<Button>().Single(b => b.Text == view.YesText);
            Click(yes);
            Click(cancel);
            Assert.Equal(new[] { Actions.Yes, Actions.Cancel }, chosen);
            Assert.Contains(form.Descendants<Label>(), l => l.Text == view.Consequence && l.Font.Bold);
            ShowOffScreenAndClose(form);
        });

        [Fact]
        public void Themes_follow_the_registry_value_shape()
        {
            Assert.True(Theme.Dark.IsDark);
            Assert.False(Theme.Light.IsDark);
            Assert.NotEqual(Theme.Dark.Back, Theme.Light.Back);
            _ = Theme.Detect();   // must not throw whatever the registry holds
        }

        [Fact]
        public void Icons_have_every_state_and_size_and_do_not_leak_handles()
        {
            foreach (TrayIconState state in Enum.GetValues(typeof(TrayIconState)))
                foreach (var size in TrayIcons.Sizes)
                    using (var icon = TrayIcons.Create(state, size))
                    {
                        Assert.Equal(size, icon.Width);
                        Assert.Equal(size, icon.Height);
                    }
            using (var normal = TrayIcons.DrawBitmap(TrayIconState.Normal, 32))
            using (var attention = TrayIcons.DrawBitmap(TrayIconState.Attention, 32))
            using (var offline = TrayIcons.DrawBitmap(TrayIconState.Offline, 32))
            {
                Assert.NotEqual(normal.GetPixel(16, 5), offline.GetPixel(16, 5));
                Assert.NotEqual(normal.GetPixel(26, 26), attention.GetPixel(26, 26));   // the red dot
            }

            using var process = Process.GetCurrentProcess();
            // Warm up, then measure.
            for (var i = 0; i < 10; i++) TrayIcons.Create(TrayIconState.Attention, 16).Dispose();
            var gdiBefore = GetGuiResources(process.Handle, 0);
            var userBefore = GetGuiResources(process.Handle, 1);
            for (var i = 0; i < 200; i++)
                using (TrayIcons.Create((TrayIconState)(i % 3), TrayIcons.Sizes[i % TrayIcons.Sizes.Count])) { }
            var gdiAfter = GetGuiResources(process.Handle, 0);
            var userAfter = GetGuiResources(process.Handle, 1);
            Assert.True((int)gdiAfter - (int)gdiBefore < 10, $"GDI objects grew from {gdiBefore} to {gdiAfter}");
            Assert.True((int)userAfter - (int)userBefore < 10, $"USER objects grew from {userBefore} to {userAfter}");
        }

        [Fact]
        public void Opening_and_closing_every_window_50_times_does_not_grow_GDI_or_USER_objects() => Sta("es", t =>
        {
            var factories = new (string Name, Func<Form> Make)[]
            {
                ("alert", () => new AlertWindow(FreezeAlertView.From(Group(FreezeKind.Decoy), t), t)),
                ("network toast", () => new NetworkToast(NoticeView.From(Notice(), t), t)),
                ("info toast", () => new InfoToast("a", "b", t, "c")),
                ("history", () => SampleHistory(t)),
                ("confirm", () => new ConfirmWindow(ConfirmView.ForRelease(Group(FreezeKind.Decoy), t), t)),
                ("message", () => new MessageWindow(t.ApproveNotPending, t)),
            };
            using var process = Process.GetCurrentProcess();
            foreach (var f in factories) ShowOffScreenAndClose(f.Make());   // warm up: caches, themes
            GC.Collect(); GC.WaitForPendingFinalizers();
            var gdi0 = GetGuiResources(process.Handle, 0);
            var user0 = GetGuiResources(process.Handle, 1);
            foreach (var f in factories)
                for (var i = 0; i < 50; i++) ShowOffScreenAndClose(f.Make());
            GC.Collect(); GC.WaitForPendingFinalizers();
            var gdi1 = GetGuiResources(process.Handle, 0);
            var user1 = GetGuiResources(process.Handle, 1);
            Assert.True((int)gdi1 - (int)gdi0 < 20, $"GDI objects grew from {gdi0} to {gdi1}");
            Assert.True((int)user1 - (int)user0 < 20, $"USER objects grew from {user0} to {user1}");
        });

        [Theory, MemberData(nameof(Cultures))]
        public void Main_window_shows_every_level_without_leaking_handles_or_overflowing(string culture) => Sta(culture, t =>
        {
            using var process = Process.GetCurrentProcess();
            void Round()
            {
                var form = new MainWindow(t, Theme.Light);
                ShowOffScreen(form);
                foreach (var level in DashboardSamples.Names)
                    for (var i = 0; i < 2; i++) form.SetData(DashboardSamples.View(level, t));
                form.Close();
                form.Dispose();
            }
            Round();   // warm up
            GC.Collect(); GC.WaitForPendingFinalizers();
            var gdi0 = GetGuiResources(process.Handle, 0);
            var user0 = GetGuiResources(process.Handle, 1);
            for (var i = 0; i < 20; i++) Round();
            GC.Collect(); GC.WaitForPendingFinalizers();
            Assert.True((int)GetGuiResources(process.Handle, 0) - (int)gdi0 < 20, "GDI objects grew");
            Assert.True((int)GetGuiResources(process.Handle, 1) - (int)user0 < 20, "USER objects grew");

            // At the minimum size nothing sticks out of its parent, in the longest state of each language.
            using var main = new MainWindow(t, Theme.Dark);
            main.StartPosition = FormStartPosition.Manual;
            main.Location = new Point(-30000, -30000);
            main.ActivateOnShow = false;
            main.Show();
            main.ClientSize = main.MinimumSize;
            main.SetData(DashboardSamples.View("attention", t));
            main.PerformLayout();
            Application.DoEvents();
            foreach (var child in main.Descendants<Control>())
            {
                if (!child.Visible || child.Parent == null) continue;
                var parent = child.Parent.ClientSize;
                Assert.True(child.Left >= 0 && child.Top >= 0 && child.Right <= parent.Width && child.Bottom <= parent.Height,
                    $"{child.GetType().Name} '{child.Text}' {child.Bounds} sticks out of {parent}");
            }
            Assert.True(main.ShowInTaskbar && main.ShowIcon && main.MaximizeBox);
            Assert.Equal(1, main.Descendants<Button>().Count(b => b.Visible));   // only the header's action
        });

        [DllImport("user32.dll")] private static extern uint GetGuiResources(IntPtr process, uint flags);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hWnd, int index);
    }

    internal static class ControlExtensions
    {
        public static IEnumerable<T> Descendants<T>(this Control root) where T : Control
        {
            foreach (Control c in root.Controls)
            {
                if (c is T t) yield return t;
                foreach (var d in c.Descendants<T>()) yield return d;
            }
        }
    }
}
