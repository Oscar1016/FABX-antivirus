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
using Fabx.Core.Analysis;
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
        internal static void ShowOffScreen(Form form, Action? alarm = null)
        {
            if (form is AlertWindow alert) alert.Alarm = alarm ?? (() => { });   // a test never makes a sound
            if (form is ThemedForm themed) themed.ActivateOnShow = false;
            if (form is ToastForm toast) toast.ManagedPlacement = true;
            // Windows limits a resizable window to the screen it runs on (a small one on the build machine); the tests say how big
            // the screen is themselves (FakeEnvironment).
            if (form.FormBorderStyle == FormBorderStyle.Sizable) form.MaximumSize = new Size(10000, 8000);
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
            Group = "g",
            Kind = kind,
            QuarantinesFile = true,
            Reason = "motivo",
            ResourceLabel = "cebo",
            Culprit = new MemberView { ImagePath = @"C:\Users\Test\x.exe", Sha256 = "AB" },
            Launcher = new MemberView { ImagePath = @"C:\Users\Test\l.exe" },
        };

        [Theory, MemberData(nameof(Cultures))]
        public void AlertWindow_is_always_on_top_in_the_taskbar_and_can_flash_its_button(string culture) => Sta(culture, t =>
        {
            var form = new AlertWindow(FreezeAlertView.From(Group(FreezeKind.Decoy), t), t);
            Assert.True(form.TopMost);
            Assert.True(form.ShowInTaskbar);
            ShowOffScreen(form);
            AlertWindow.FlashTaskbarButton(form.Handle);   // FLASHW_ALL | FLASHW_TIMERNOFG: it must not throw, whatever Windows decides
            form.Close(); form.Dispose();
            // A toast is on top as well (it does not take the focus, so a keystroke meant for another window never lands on it).
            var toast = new InfoToast("a", "b", t);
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
            var active = Assert.IsAssignableFrom<LinkLabel>(form.ActiveControl);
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
        public void Buttons_that_need_UAC_look_like_the_others_and_say_so(string culture) => Sta(culture, t =>
        {
            var alert = new AlertWindow(FreezeAlertView.From(Group(FreezeKind.Decoy), t), t, Theme.Dark);
            var allow = alert.Descendants<Button>().Single(b => b.Text == t.ItsMine);
            Assert.Equal(FlatStyle.Flat, allow.FlatStyle);
            Assert.Null(allow.Image);
            Assert.Equal(t.NeedsUacHint, allow.AccessibleDescription);
            Assert.Equal(Theme.Dark.ButtonBack, allow.BackColor);
            Assert.Null(alert.Descendants<Button>().Single(b => b.Text == t.CloseAndQuarantine).AccessibleDescription);
            _ = alert.Handle;
            alert.Dispose();
        });

        [Theory, MemberData(nameof(Cultures))]
        public void The_highlighted_button_is_never_an_approval(string culture) => Sta(culture, t =>
        {
            // Whatever the order, a button that needs UAC is never the primary one.
            var only = new InfoToast("a", "b", t, "c", theme: Theme.Light);
            Assert.Equal(Theme.Light.Accent, only.Descendants<Button>().Single(b => b.Text == "c").BackColor);   // not an approval: still highlighted
            only.Dispose();

            var alert = new AlertWindow(FreezeAlertView.From(Group(FreezeKind.Decoy), t), t, Theme.Light);
            Assert.Equal(Theme.Light.Accent, alert.Descendants<Button>().Single(b => b.Text == t.CloseAndQuarantine).BackColor);
            Assert.Equal(Theme.Light.ButtonBack, alert.Descendants<Button>().Single(b => b.Text == t.ItsMine).BackColor);
            alert.Dispose();
        });

        [Theory, MemberData(nameof(Cultures))]
        public void Captions_say_FABX_and_what_and_the_heading_names_the_program(string culture) => Sta(culture, t =>
        {
            var view = FreezeAlertView.From(Group(FreezeKind.Decoy), t);
            Assert.Equal(t.AlertTitleOf("x.exe"), view.Title);
            var decoy = new AlertWindow(view, t, Theme.Light);
            Assert.Equal("FABX — " + view.Title, decoy.Text);
            var heading = decoy.Descendants<Label>().Single(l => l.Text == view.Title);
            Assert.Equal(13.5f, heading.Font.SizeInPoints);
            Assert.Equal(Theme.Light.Fore, heading.ForeColor);
            Assert.Contains(decoy.Descendants<Panel>(), p => p.BackColor == Theme.Light.Danger && p.Height == decoy.LogicalToDeviceUnits(3));   // the red line
            Assert.Empty(decoy.Descendants<PictureBox>());
            decoy.Dispose();

            var admin = new AlertWindow(FreezeAlertView.From(Group(FreezeKind.AdminRun), t), t, Theme.Light);
            Assert.Equal(Theme.Light.Danger, admin.Descendants<Label>().Single(l => l.Text == t.AdminWarning).ForeColor);
            admin.Dispose();

            var confirmView = ConfirmView.ForRelease(Group(FreezeKind.Decoy), t);
            var confirm = new ConfirmWindow(confirmView, t, Theme.Light);
            Assert.StartsWith("FABX — ", confirm.Text);
            Assert.Equal(13.5f, confirm.Descendants<Label>().Single(l => l.Text == confirmView.Title).Font.SizeInPoints);
            confirm.Dispose();

            var toast = new InfoToast("x.exe", "b", t, theme: Theme.Light);
            Assert.Equal(Theme.StrongFontName, toast.Descendants<Label>().Single(l => l.Text == "x.exe").Font.Name);
            toast.Dispose();
        });

        [Theory, MemberData(nameof(Cultures))]
        public void AlertWindow_has_the_details_link_at_the_left_and_the_decisions_right_in_a_bar(string culture) => Sta(culture, t =>
        {
            var form = new AlertWindow(FreezeAlertView.From(Group(FreezeKind.Decoy), t), t, Theme.Light);
            ShowOffScreen(form);
            var link = form.Descendants<LinkLabel>().Single(l => l.Text == t.ViewDetails);
            var block = form.Descendants<Button>().Single(b => b.Text == t.CloseAndQuarantine);
            var allow = form.Descendants<Button>().Single(b => b.Text == t.ItsMine);
            Assert.True(ScreenX(link) < ScreenX(allow));
            Assert.True(ScreenX(allow) < ScreenX(block));   // the main one last, at the corner
            Assert.Equal(ScreenY(block), ScreenY(allow));
            Assert.True(Math.Abs(ScreenY(link) + link.Height / 2 - (ScreenY(block) + block.Height / 2)) <= block.Height / 2);
            var bar = link.Parent!;
            Assert.Same(bar, block.Parent);
            Assert.Equal(Theme.Light.Side, bar.BackColor);
            Assert.Equal(form.ClientSize.Width, bar.Width);   // across the whole window
            Assert.Equal(form.ClientSize.Height, bar.Bottom);
            Assert.Equal(bar.Padding.Right, bar.Width - block.Right);

            // The link still shows and hides the details.
            var details = form.Descendants<TextBox>().Single();
            Assert.False(details.Visible);
            ClickLink(link);
            Assert.True(details.Visible);
            Assert.Equal(t.HideDetails, link.Text);
            form.Close(); form.Dispose();
        });

        [Theory, MemberData(nameof(Cultures))] // a button that moves is a button pressed by mistake
        public void What_is_found_in_the_file_arrives_without_moving_the_buttons(string culture) => Sta(culture, t =>
        {
            using var form = new AlertWindow(FreezeAlertView.From(GalleryTests.Group(FreezeKind.GuardedFile), t), t);
            ShowOffScreen(form);
            var inside = form.Descendants<FindingsPanel>().Single();
            Assert.Contains(t.InsideReading, inside.AccessibleName);
            var block = form.Descendants<Button>().Single(b => b.Text == t.CloseAndQuarantine);
            var before = (form.Size, ScreenY(block), inside.Size);

            form.SetReport(GalleryTests.Everything);
            Application.DoEvents();
            Assert.Equal(before, (form.Size, ScreenY(block), inside.Size));
            var lines = ThiefStory.Inside(GalleryTests.Everything, t);
            Assert.All(lines, line => Assert.Contains(line, inside.AccessibleName));
            Assert.All(lines, line => Assert.Contains(line, form.Descendants<TextBox>().Single().Text));
            // The most telling ones are seen; the rest are counted.
            var shown = inside.Shown();
            Assert.Equal(lines.Take(shown.Count - 1), shown.Take(shown.Count - 1));
            Assert.Equal(t.InsideMore(lines.Count - (shown.Count - 1)), shown.Last());
            form.SetReport(new ProgramReport(ReadOutcome.Missing, new Trait[0]));
            Assert.Equal(new[] { t.InsideMissing }, inside.Shown());
        });

        [Theory, MemberData(nameof(Cultures))]
        public void Toasts_have_a_header_row_and_the_close_cross_decides_nothing(string culture) => Sta(culture, t =>
        {
            var form = new InfoToast("a", "b", t, t.Understood, Actions.Close);
            var chosen = new List<string>();
            form.Chosen += chosen.Add;
            Assert.Contains(form.Descendants<Label>(), l => l.Text == "FABX");
            var logo = form.Descendants<PictureBox>().Single();
            Assert.Equal(logo.LogicalToDeviceUnits(16), logo.Image.Width);
            var cross = form.Descendants<Button>().Single(b => b.Text == "\u00D7");
            ShowOffScreen(form);
            typeof(Control).GetMethod("OnClick", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(cross, new object[] { EventArgs.Empty });
            Application.DoEvents();
            Assert.True(form.IsDisposed);
            Assert.Empty(chosen);

            foreach (var other in new ToastForm[] { new InfoToast("a", "b", t) })
            {
                Assert.Contains(other.Descendants<Label>(), l => l.Text == "FABX");
                Assert.Contains(other.Descendants<Button>(), b => b.Text == "\u00D7");
                Assert.Single(other.Descendants<PictureBox>());
                other.Dispose();
            }
        });

        [Theory, MemberData(nameof(Cultures))]
        public void Toasts_are_not_activating_and_hide_after_20_seconds(string culture) => Sta(culture, t =>
        {
            var toasts = new ToastForm[]
            {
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
            var form = new InfoToast("a", "b", t, t.Understood, Actions.Close);
            var chosen = new List<string>();
            form.Chosen += chosen.Add;
            _ = form.Handle;
            foreach (var b in form.Descendants<Button>().Where(b => b.Text != "\u00D7").ToList()) Click(b);
            foreach (var l in form.Descendants<LinkLabel>().ToList()) ClickLink(l);
            form.Dispose();
            Assert.Equal(new[] { Actions.Close }, chosen);
        });

        // ---- the main window ----

        /// <summary>The main window at this page, with two lines of history and two approvals.</summary>
        private static MainWindow Sample(Texts t, MainPage page = MainPage.Status, Theme? theme = null)
        {
            var form = new MainWindow(t, theme);
            form.SetData(DashboardSamples.View("protected", t));
            form.SetRecords(
                new[] { new HistoryEntry { TimeUtc = DateTime.UtcNow, Verdict = "LogOnly", Reason = "otro" }, new HistoryEntry { TimeUtc = DateTime.UtcNow, Verdict = "Freeze", Reason = "motivo", ImagePath = @"C:\a.exe" } },
                new[] { new ApprovalView { Id = "a1", Kind = ApprovalKind.Network, ExeName = "a.exe", Signer = "Acme" }, new ApprovalView { Id = "a2", Kind = ApprovalKind.AdminRun, Sha256 = "AB" } }, DashboardSamples.Blocked());
            form.ShowPage(page);
            return form;
        }

        internal static ListView ListOf(Form form, string name) => form.Descendants<ListView>().Single(l => l.AccessibleName == name);
        internal static RadioButton MenuOf(Form form, string name) => form.Descendants<RadioButton>().Single(r => r.Text == name);

        [Theory, MemberData(nameof(Cultures))]
        public void The_menu_shows_one_page_at_a_time(string culture) => Sta(culture, t =>
        {
            using var form = Sample(t);
            ShowOffScreen(form);
            var names = new[] { t.PageStatus, t.TabHistory, t.TabApprovals, t.PageBlocked(1), t.PageSettings };
            Assert.Equal(names, form.Descendants<RadioButton>().Select(r => r.Text));
            // Something only that page has.
            var inside = new Control[]
            {
                form.Descendants<LinkLabel>().Single(l => l.Text == t.RecentAll), ListOf(form, t.TabHistory), ListOf(form, t.TabApprovals), ListOf(form, t.BlockedTitle), form.Descendants<CheckBox>().Single(),
            };
            for (var i = 0; i < names.Length; i++)
            {
                MenuOf(form, names[i]).Checked = true;
                Application.DoEvents();
                Assert.Equal((MainPage)i, form.Page);
                Assert.Equal(inside.Select((_, j) => j == i), inside.Select(c => c.Visible));
                Assert.Single(form.Descendants<RadioButton>(), r => r.Checked);
            }
            form.ShowPage(MainPage.Status);
            Assert.True(MenuOf(form, t.PageStatus).Checked);
            ClickLink((LinkLabel)inside[0]);
            Assert.Equal(MainPage.History, form.Page);
        });

        [Theory, MemberData(nameof(Cultures))]
        public void The_programs_without_internet_have_a_page_only_while_there_are_any(string culture) => Sta(culture, t =>
        {
            using var form = Sample(t);
            var chosen = new List<string>();
            form.Chosen += chosen.Add;
            ShowOffScreen(form);
            Assert.True(MenuOf(form, t.PageBlocked(1)).Visible);
            var give = form.Descendants<Button>().Single(b => b.Text == t.ReturnNetwork);
            form.SelectBlocked(0);
            Assert.Equal(MainPage.Blocked, form.Page);
            Assert.True(give.Enabled);
            Assert.Equal(t.NeedsUacHint, give.AccessibleDescription);
            Click(give);
            var path = DashboardSamples.Blocked()[0].ImagePath;
            Assert.Equal(new[] { Actions.ReturnNetwork + ":" + path }, chosen);

            form.SetRecords(DashboardSamples.History(), DashboardSamples.Approvals(), DashboardSamples.Blocked());
            Assert.Equal(path, form.SelectedBlocked);   // the same data again
            form.SetRecords(DashboardSamples.History(), DashboardSamples.Approvals(), new BlockedProgramView[0]);
            Assert.False(MenuOf(form, t.PageBlocked(0)).Visible);
            Assert.Equal(MainPage.Status, form.Page);
        });

        [Theory, MemberData(nameof(Cultures))]
        public void The_box_of_the_notices_shows_what_the_service_says_and_only_asks_for_a_change(string culture) => Sta(culture, t =>
        {
            using var form = Sample(t, MainPage.Settings);
            var chosen = new List<string>();
            form.Chosen += chosen.Add;
            ShowOffScreen(form);
            var box = form.Descendants<CheckBox>().Single();
            Assert.True(box is { Checked: true, Enabled: true });
            box.AccessibilityObject.DoDefaultAction();
            Assert.Equal(new[] { DashboardActions.Notices }, chosen);
            Assert.True(box.Checked, "it changes when the service says so");

            var status = DashboardSamples.Status("protected");
            status.UpdateNoticesOff = true;
            form.SetData(DashboardView.From(status, true, "", null, t, DashboardSamples.Now, "1.2.3"));
            Assert.False(box.Checked);
            form.SetData(DashboardView.From(null, false, t.ChannelTaken, null, t, DashboardSamples.Now, "1.2.3"));
            Assert.False(box.Enabled);
            Assert.Contains(form.Descendants<Label>(), l => l.Visible && l.Text == t.ChannelTaken);
        });

        [Theory, MemberData(nameof(Cultures))] // while Windows puts the rows in, the list changes size and has no rows to give yet
        public void The_lists_can_be_filled_before_they_are_shown(string culture) => Sta(culture, t =>
        {
            var form = new MainWindow(t);
            form.SetRecords(
                Enumerable.Range(0, 300).Select(i => new HistoryEntry { TimeUtc = DateTime.UtcNow, Verdict = "LogOnly", Reason = "motivo " + i, ImagePath = @"C:\a.exe" }),
                Enumerable.Range(0, 100).Select(i => new ApprovalView { Id = "a" + i, Kind = ApprovalKind.Resource, ExeName = "a" + i + ".exe", Signer = "Acme", CreatedUtc = DateTime.UtcNow }), new BlockedProgramView[0]);
            ShowOffScreen(form);
            foreach (var (page, name, date) in new[] { (MainPage.History, t.TabHistory, 0), (MainPage.Approvals, t.TabApprovals, 2) })
            {
                form.ShowPage(page);
                form.Size += new Size(40, 40);
                Application.DoEvents();
                var list = ListOf(form, name);
                Assert.True(list.Columns[date].Width >= TextRenderer.MeasureText(list.Items[0].SubItems[date].Text, form.Font).Width, "the date is cut");
            }
            form.Close();
            form.Dispose();
        });

        [Theory, MemberData(nameof(Cultures))]
        public void The_main_window_opens_with_data_and_with_none_at_every_page(string culture) => Sta(culture, t =>
        {
            foreach (MainPage page in Enum.GetValues(typeof(MainPage)))
            {
                var empty = new MainWindow(t);
                empty.ShowPage(page);
                ShowOffScreen(empty);
                Assert.All(empty.Descendants<ListView>(), l => Assert.False(l.Visible));   // a sentence instead of an empty table
                if (page == MainPage.History) Assert.Contains(empty.Descendants<Label>(), l => l.Visible && l.Text == t.HistoryEmpty);
                if (page == MainPage.Approvals) Assert.Contains(empty.Descendants<Label>(), l => l.Visible && l.Text == t.ApprovalsEmpty);
                empty.Close();
                empty.Dispose();
                ShowOffScreenAndClose(Sample(t, page));
            }
        });

        [Theory, MemberData(nameof(Cultures))]
        public void An_approval_is_removed_with_its_button(string culture) => Sta(culture, t =>
        {
            using var form = Sample(t, MainPage.Approvals);
            var chosen = new List<string>();
            form.Chosen += chosen.Add;
            ShowOffScreen(form);
            var remove = form.Descendants<Button>().Single(b => b.Text == t.RemoveApproval);
            Assert.False(remove.Enabled, "nothing is selected");
            form.SelectApproval(0);
            Assert.True(remove.Enabled);
            Click(remove);
            Assert.Equal(new[] { Actions.RemoveApproval + ":a1" }, chosen);

            // While the service is away nothing can be decided, and the page says why.
            form.SetData(DashboardView.From(null, false, t.NotRunning, null, t, DashboardSamples.Now, "1"));
            Assert.False(remove.Enabled);
            Assert.Contains(form.Descendants<Label>(), l => l.Visible && l.Text == t.NotRunning);
            form.SetData(DashboardSamples.View("protected", t));
            Assert.True(remove.Enabled);
        });

        [Theory, MemberData(nameof(Cultures))]
        public void The_selected_approval_stays_selected_when_the_data_is_replaced(string culture) => Sta(culture, t =>
        {
            using var form = Sample(t, MainPage.Approvals);
            ShowOffScreen(form);
            form.SelectApproval(1);
            Assert.Equal("a2", form.SelectedApprovalId);

            // The same data again, in another order: the selection follows the ids.
            form.SetRecords(new HistoryEntry[0],
                new[] { new ApprovalView { Id = "a3", Kind = ApprovalKind.Network, ExeName = "c.exe" }, new ApprovalView { Id = "a2", Kind = ApprovalKind.AdminRun, Sha256 = "AB" } }, new BlockedProgramView[0]);
            Assert.Equal("a2", form.SelectedApprovalId);

            // What was selected is gone: nothing is selected (never another item).
            form.SetRecords(new HistoryEntry[0], new[] { new ApprovalView { Id = "a3", Kind = ApprovalKind.Network, ExeName = "c.exe" } }, new BlockedProgramView[0]);
            Assert.Null(form.SelectedApprovalId);
            Assert.False(form.Descendants<Button>().Single(b => b.Text == t.RemoveApproval).Enabled);
        });

        [Theory, MemberData(nameof(Cultures))]
        public void Escape_closes_the_main_window(string culture) => Sta(culture, t =>
        {
            var form = Sample(t);
            ShowOffScreen(form);
            Assert.True(PressEscape(form));
            Application.DoEvents();
            Assert.True(form.IsDisposed);
        });

        [Theory, MemberData(nameof(Cultures))]
        public void The_lists_fill_the_width_and_follow_the_window(string culture) => Sta(culture, t =>
        {
            using var form = Sample(t, MainPage.History);
            ShowOffScreen(form);
            var list = ListOf(form, t.TabHistory);
            var dateText = TextRenderer.MeasureText("2026-12-08 18:30:00", form.Font).Width;
            Assert.True(list.Columns[0].Width >= dateText, "the date column shows the whole date");
            Assert.True(list.Columns[0].Width < form.LogicalToDeviceUnits(200), "...and is not wider than its content needs");

            int Filled() => list.Columns.Cast<ColumnHeader>().Sum(c => c.Width);
            Assert.True(Math.Abs(Filled() - list.ClientSize.Width) <= 2, $"columns {Filled()} vs list {list.ClientSize.Width}");
            var before = list.Columns[2].Width;
            form.ClientSize = new Size(form.ClientSize.Width + 300, form.ClientSize.Height);
            Application.DoEvents();
            Assert.True(list.Columns[2].Width > before, "what happened gets the room there is");
            Assert.True(Math.Abs(Filled() - list.ClientSize.Width) <= 2);
        });

        [Theory, MemberData(nameof(Cultures))]
        public void The_history_shows_file_names_newest_first_with_the_whole_story_in_the_tooltip(string culture) => Sta(culture, t =>
        {
            using var form = Sample(t, MainPage.History);
            var list = ListOf(form, t.TabHistory);
            Assert.True(list.ShowItemToolTips);
            Assert.Equal(new[] { "a.exe", "FABX" }, list.Items.Cast<ListViewItem>().Select(i => i.SubItems[1].Text));
            Assert.Equal("Motivo\n" + @"C:\a.exe", list.Items[0].ToolTipText);
        });

        [Theory, MemberData(nameof(Cultures))]
        public void MessageWindow_shows_the_message_and_closes_with_its_one_button(string culture) => Sta(culture, t =>
        {
            var form = new MessageWindow(t.ApproveNotPending, t);
            var chosen = new List<string>();
            form.Chosen += chosen.Add;
            _ = form.Handle;
            Assert.Equal("FABX — " + t.MessageTitle, form.Text);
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
            Assert.Contains(form.Descendants<Label>(), l => l.Text == view.Consequence && l.Font.Name == Theme.StrongFontName);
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
                ("info toast", () => new InfoToast("a", "b", t, "c")),
                ("history", () => Sample(t, MainPage.History)),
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
                    for (var i = 0; i < 2; i++)
                    {
                        form.SetData(DashboardSamples.View(level, t));
                        form.SetRecords(DashboardSamples.History(), DashboardSamples.Approvals(), DashboardSamples.Blocked());
                        form.ShowPage((MainPage)((int)(form.Page + 1) % 5));
                        Application.DoEvents();
                    }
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
            main.SetRecords(DashboardSamples.History(), DashboardSamples.Approvals(), DashboardSamples.Blocked());
            // The state's action, and "Reintentar"; the button of each list; none in the settings.
            foreach (var (level, page, buttons) in new[]
            {
                ("update-failed", MainPage.Status, 2), ("attention", MainPage.Status, 1), ("protected", MainPage.History, 1), ("offline", MainPage.Approvals, 1), ("protected", MainPage.Blocked, 1), ("offline", MainPage.Settings, 0),
            })
            {
                main.ShowPage(page);
                main.SetData(DashboardSamples.View(level, t));
                main.PerformLayout();
                Application.DoEvents();
                foreach (var child in main.Descendants<Control>())
                {
                    if (!child.Visible || child.Parent == null) continue;
                    var parent = child.Parent.DisplayRectangle;
                    Assert.True(child.Left >= parent.Left && child.Top >= parent.Top && child.Right <= parent.Right && child.Bottom <= parent.Bottom,
                        $"{level}, {page}: {child.GetType().Name} '{child.Text}' {child.Bounds} sticks out of {parent}");
                }
                Assert.Equal(buttons, main.Descendants<Button>().Count(b => b.Visible));
            }
            Assert.True(main.ShowInTaskbar && main.ShowIcon && main.MaximizeBox);
        });

        [Theory, MemberData(nameof(Cultures))]
        public void The_main_window_offers_the_update_and_shows_how_it_goes(string culture) => Sta(culture, t =>
        {
            using var main = new MainWindow(t, Theme.Light);
            var chosen = new List<string>();
            main.Chosen += chosen.Add;
            main.SetData(DashboardSamples.View("protected", t));
            ShowOffScreen(main);
            Assert.DoesNotContain(main.Descendants<Button>(), b => b.Visible);

            main.SetData(DashboardSamples.View("update", t));
            var update = main.Descendants<Button>().Single(b => b.Visible);
            Assert.Equal(t.UpdateNow, update.Text);
            Click(update);
            Assert.Equal(new[] { DashboardActions.Update }, chosen);

            var view = DashboardView.From(DashboardSamples.Status("protected"), true, "", null, t, DashboardSamples.Now, "1.2.3", DashboardSamples.Update(t, w => { w.Begin(); w.Downloaded(43); }));
            main.SetData(view);
            Assert.DoesNotContain(main.Descendants<Button>(), b => b.Visible);   // nothing to press twice
            Assert.Contains(main.Descendants<Label>(), l => l.Visible && l.Text == t.UpdateDownloading("1.3.0", 43));

            main.SetData(DashboardSamples.View("protected", t));
            Assert.DoesNotContain(main.Descendants<Label>(), l => l.Visible && l.Text.Contains("1.3.0"));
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
