using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Fabx.Core.Engine;
using Fabx.Core.Identity;
using Fabx.Core.Localization;
using Fabx.Core.State;
using Xunit;
using static Fabx.Ui.Tests.WindowsSmokeTests;

namespace Fabx.Ui.Tests
{
    public class AccessibilityTests
    {
        private const int WmKeyDown = 0x0100;
        private const int WmKeyUp = 0x0101;
        private const int WmSettingChange = 0x001A;

        [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        /// <summary>A key as the message loop delivers it: first the dialog keys (Enter's default button), then the control.</summary>
        private static void Press(Control focused, Keys key)
        {
            var down = Message.Create(focused.Handle, WmKeyDown, (IntPtr)(int)key, IntPtr.Zero);
            if (focused.PreProcessMessage(ref down)) return;
            SendMessage(focused.Handle, WmKeyDown, (IntPtr)(int)key, IntPtr.Zero);
            SendMessage(focused.Handle, WmKeyUp, (IntPtr)(int)key, IntPtr.Zero);
        }

        private static void FocusOn(Form form, Control control)
        {
            form.ActiveControl = control;
            control.Focus();
            Assert.True(control.Focused, "the focus is really on " + control.Text);
        }

        private static AlertWindow Alert(Texts t, Theme? theme = null) =>
            new(FreezeAlertView.From(GalleryTests.Group(FreezeKind.Decoy), t), t, theme);

        private static ConfirmWindow Confirm(Texts t, Theme? theme = null) =>
            new(ConfirmView.ForRelease(GalleryTests.Group(FreezeKind.Decoy), t), t, theme);

        private static Button Named(Control root, string text) => root.Descendants<Button>().Single(b => b.Text == text);

        private static MainWindow Main(Texts t, string level = "attention", Theme? theme = null)
        {
            var main = new MainWindow(t, theme);
            main.SetData(DashboardSamples.View(level, t));
            return main;
        }

        private static HistoryWindow History(Texts t, Theme? theme = null)
        {
            var history = new HistoryWindow(t, theme);
            history.SetData(
                new[] { new HistoryEntry { TimeUtc = DashboardSamples.Now, Verdict = "Freeze", Reason = "motivo", ImagePath = @"C:\a.exe" } },
                new[] { new ApprovalView { Id = "a1", Kind = ApprovalKind.Network, ExeName = "a.exe", Signer = "Acme" } });
            return history;
        }

        private static IEnumerable<Func<Texts, Form>> EveryWindow() => new Func<Texts, Form>[]
        {
            t => Alert(t),
            t => new AlertWindow(FreezeAlertView.From(GalleryTests.Group(FreezeKind.AdminRun), t), t),
            t => Confirm(t),
            t => new ConfirmWindow(ConfirmView.ForRelease(GalleryTests.Group(FreezeKind.BrowserDebug), t), t),
            t => new MessageWindow(t.ApproveNotPending, t),
            t => new InfoToast("Hack Launcher.exe", t.ApproveLaunchFailed, t, t.Understood),
            t => History(t),
            t => Main(t),
            t => Main(t, "offline"),
        };

        // ---- Enter ----

        [Theory, MemberData(nameof(Cultures), MemberType = typeof(WindowsSmokeTests))]
        public void Enter_on_the_alerts_approval_does_nothing(string culture) => Sta(culture, t =>
        {
            using var env = new FakeEnvironment();
            using var form = Alert(t);
            var chosen = new List<string>();
            form.Chosen += chosen.Add;
            ShowOffScreen(form);
            var allow = Named(form, t.ItsMine);
            FocusOn(form, allow);
            Press(allow, Keys.Enter);
            Assert.Empty(chosen);
            Press(allow, Keys.Space);
            Assert.Equal(new[] { Actions.Allow }, chosen);

            chosen.Clear();
            var block = Named(form, t.CloseAndQuarantine);
            FocusOn(form, block);
            Press(block, Keys.Enter);
            Assert.Equal(new[] { Actions.Close }, chosen);
        });

        [Theory, MemberData(nameof(Cultures), MemberType = typeof(WindowsSmokeTests))]
        public void Enter_on_the_confirmations_yes_does_nothing(string culture) => Sta(culture, t =>
        {
            using var env = new FakeEnvironment();
            using var form = Confirm(t);
            var chosen = new List<string>();
            form.Chosen += chosen.Add;
            ShowOffScreen(form);
            FocusOn(form, Named(form, t.ConfirmCancel));   // the window is the active one of this thread from here on
            form.Gate.Activated(DateTime.UtcNow.AddSeconds(-5));
            form.RefreshYes(DateTime.UtcNow);
            var yes = Named(form, t.YesRelease);
            FocusOn(form, yes);
            Press(yes, Keys.Enter);
            Assert.Empty(chosen);
            Press(yes, Keys.Space);
            Assert.Equal(new[] { Actions.Yes }, chosen);

            chosen.Clear();
            var cancel = Named(form, t.ConfirmCancel);
            FocusOn(form, cancel);
            Press(cancel, Keys.Enter);
            Assert.Equal(new[] { Actions.Cancel }, chosen);
        });

        // ---- size ----

        [Theory]
        [InlineData(null, 1f)]
        [InlineData(100, 1f)]
        [InlineData(150, 1.5f)]
        [InlineData(225, 2.25f)]
        [InlineData(99, 1f)]
        [InlineData(226, 1f)]
        [InlineData("150", 1f)]
        public void The_text_size_setting_is_read_and_bad_values_are_ignored(object? value, float factor)
        {
            using var env = new FakeEnvironment(textScale: value);
            Assert.Equal(factor, UiEnvironment.TextScale());
        }

        [Theory, MemberData(nameof(Cultures), MemberType = typeof(WindowsSmokeTests))]
        public void Fonts_and_layout_grow_together_and_once(string culture) => Sta(culture, t =>
        {
            using var env = new FakeEnvironment(textScale: 200);
            using var alert = Alert(t);
            ShowOffScreen(alert);
            var dpi = alert.DeviceDpi / 96f;
            int Twice(int logical) => (int)Math.Round(logical * 2 * dpi);
            Assert.Equal(18f, alert.Font.SizeInPoints);
            var allow = Named(alert, t.ItsMine);
            Assert.Equal(Twice(8), allow.Padding.Left);
            Assert.Equal(Twice(16), allow.Image!.Width);
            Assert.InRange(alert.Descendants<TextBox>().Single().Width, Twice(380) - 2, Twice(380));   // its border is not scaled
            Assert.Equal(Twice(350), alert.Descendants<Label>().Single(l => l.Text == t.AlertTitle).MaximumSize.Width);

            using var toast = new InfoToast("a", "b", t, t.Understood);
            ShowOffScreen(toast);
            Assert.InRange(toast.Width, Twice(440), Twice(500));

            using var history = History(t);
            ShowOffScreen(history);
            Assert.True(history.ClientSize == new Size(Twice(820), Twice(480)) || AtWindowsLimit(history), "history " + history.ClientSize);

            using var main = Main(t);
            ShowOffScreen(main);
            // The window's own fonts, which the painting uses too: the headline is 13 pt at 100 %.
            Assert.Contains(main.Descendants<Label>(), l => l.Font.SizeInPoints == 26f);
            Assert.True((main.ClientSize.Width >= Twice(820) && main.ClientSize.Height >= Twice(600)) || AtWindowsLimit(main), "main window " + main.ClientSize);
        });

        /// <summary>
        /// Windows lets no window be bigger than the screen it runs on (a small one on the build machine), whatever the test's own
        /// screen says: there, the window scrolls.
        /// </summary>
        private static bool AtWindowsLimit(Form form) =>
            form.Width >= SystemInformation.MaxWindowTrackSize.Width || form.Height >= SystemInformation.MaxWindowTrackSize.Height;

        public static IEnumerable<object[]> Sizes() =>
            from culture in new[] { "es", "en" } from percent in new[] { 100, 125, 150, 200 } select new object[] { culture, percent };

        [Theory, MemberData(nameof(Sizes))]
        public void Nothing_is_cut(string culture, int percent) => Sta(culture, t =>
        {
            using var env = new FakeEnvironment(textScale: percent);
            foreach (var make in EveryWindow())
            {
                using var form = make(t);
                ShowOffScreen(form);
                var window = form.GetType().Name;
                form.AutoScrollPosition = Point.Empty;
                Assert.False(!AtWindowsLimit(form) && (form.VerticalScroll.Visible || form.HorizontalScroll.Visible), window + $" needs no scroll bars on a big screen: v{form.VerticalScroll.Visible} h{form.HorizontalScroll.Visible} {form.ClientSize} {form.DisplayRectangle} " + string.Join(" ", form.Controls.Cast<Control>().Select(c => c.GetType().Name + c.Bounds)));
                foreach (var control in form.Descendants<Control>().Where(c => c.Visible && c.Parent != null))
                {
                    var what = $"{window}: {control.GetType().Name} '{control.Text}' {control.Bounds}";
                    var parent = control.Parent!.DisplayRectangle;
                    Assert.True(control.Left >= 0 && control.Top >= 0 && control.Right <= parent.Right && control.Bottom <= parent.Bottom,
                        what + " sticks out of " + parent);
                    if (control is Label { AutoSize: true } or ButtonBase)
                        Assert.True(control.Width >= control.PreferredSize.Width && control.Height >= control.PreferredSize.Height,
                            what + " is smaller than " + control.PreferredSize);
                    if (control is Panel && control.AccessibleRole == AccessibleRole.Grouping)
                        Assert.True(control.Height >= control.GetPreferredSize(new Size(control.Width, 0)).Height,
                            what + " is lower than what it draws, " + control.GetPreferredSize(new Size(control.Width, 0)));
                }
            }
        });

        [Theory, MemberData(nameof(Cultures), MemberType = typeof(WindowsSmokeTests))]
        public void No_window_is_bigger_than_its_screen_and_what_does_not_fit_scrolls(string culture) => Sta(culture, t =>
        {
            using var env = new FakeEnvironment(textScale: 225);
            env.Area = new Rectangle(-30000, -30000, 800, 420);
            foreach (var make in EveryWindow())
            {
                using var form = make(t);
                ShowOffScreen(form);
                var window = form.GetType().Name;
                Assert.True(form.Width <= env.Area.Width && form.Height <= env.Area.Height, $"{window} is {form.Size} client {form.ClientSize} v{form.VerticalScroll.Visible} h{form.HorizontalScroll.Visible} frame {form.Size - form.ClientSize} min {form.MinimumSize} auto {form.AutoSize} {form.DisplayRectangle}");
                Assert.True(form.AutoScroll, window + " scrolls");
            }
        });

        [Theory, MemberData(nameof(Cultures), MemberType = typeof(WindowsSmokeTests))]
        public void The_alert_stays_on_screen_when_the_details_open(string culture) => Sta(culture, t =>
        {
            using var env = new FakeEnvironment(textScale: 150);
            env.Area = new Rectangle(-30000, -30000, 1200, 640);
            using var form = Alert(t);
            ShowOffScreen(form);
            form.Location = new Point(env.Area.Right - form.Width, env.Area.Bottom - form.Height);
            ClickLink(form.Descendants<LinkLabel>().Single());
            Assert.True(env.Area.Contains(form.Bounds), $"{form.Bounds} is inside {env.Area}");
        });

        // ---- screen readers ----

        [Theory, MemberData(nameof(Cultures), MemberType = typeof(WindowsSmokeTests))]
        public void Alert_confirmation_and_message_say_what_they_are_about(string culture) => Sta(culture, t =>
        {
            using var env = new FakeEnvironment();
            var view = FreezeAlertView.From(GalleryTests.Group(FreezeKind.AdminRun), t);
            using var alert = new AlertWindow(view, t);
            var sounds = 0;
            ShowOffScreen(alert, () => sounds++);
            Assert.Equal("FABX — " + view.Title, alert.Text);
            Assert.Equal(AccessibleRole.Alert, alert.AccessibleRole);
            foreach (var line in view.Lines) Assert.Contains(line, alert.AccessibleDescription);
            Assert.Contains(view.Warning!, alert.AccessibleDescription);
            Assert.Equal(new[] { AccessibleEvents.SystemAlert }, alert.Announced);
            alert.Hide();
            alert.Show();
            Assert.Equal(1, sounds);

            alert.SetOffline(t.NotRunning);
            Assert.Equal($"FABX — {view.Title} — {t.NotRunning}", alert.Text);
            alert.SetOffline(null);
            Assert.Equal("FABX — " + view.Title, alert.Text);

            var confirmView = ConfirmView.ForRelease(GalleryTests.Group(FreezeKind.Decoy), t);
            using var confirm = new ConfirmWindow(confirmView, t);
            ShowOffScreen(confirm);
            Assert.Equal("FABX — " + confirmView.Title, confirm.Text);
            Assert.Contains(confirmView.ProgramName, confirm.AccessibleDescription);
            Assert.Contains(confirmView.ImagePath, confirm.AccessibleDescription);
            Assert.Contains(confirmView.Consequence, confirm.AccessibleDescription);
            Assert.Contains(AccessibleEvents.SystemAlert, confirm.Announced);

            using var message = new MessageWindow(t.ApproveNotPending, t);
            ShowOffScreen(message);
            Assert.Equal("FABX — " + t.MessageTitle, message.Text);
            Assert.Equal(t.ApproveNotPending, message.AccessibleDescription);
            Assert.Contains(AccessibleEvents.SystemAlert, message.Announced);
        });

        [Theory, MemberData(nameof(Cultures), MemberType = typeof(WindowsSmokeTests))]
        public void A_toast_is_announced_and_its_cross_is_a_named_button(string culture) => Sta(culture, t =>
        {
            using var env = new FakeEnvironment();
            var toast = new InfoToast("a", "b", t);
            var chosen = new List<string>();
            toast.Chosen += chosen.Add;
            ShowOffScreen(toast);
            Assert.Equal("FABX — a", toast.Text);
            Assert.Equal(AccessibleRole.Alert, toast.AccessibleRole);
            Assert.Equal("b", toast.AccessibleDescription);
            Assert.Equal(new[] { AccessibleEvents.SystemAlert }, toast.Announced);
            var cross = Named(toast, "\u00D7");
            Assert.Equal(t.Close, cross.AccessibilityObject.Name);
            Assert.False(cross.CanSelect, "the cross never takes the focus");
            cross.AccessibilityObject.DoDefaultAction();   // what a screen reader does to press it
            Assert.True(toast.IsDisposed);
            Assert.Empty(chosen);
        });

        [Theory, MemberData(nameof(Cultures), MemberType = typeof(WindowsSmokeTests))]
        public void Showing_a_toast_focuses_none_of_its_controls(string culture) => Sta(culture, t =>
        {
            using var env = new FakeEnvironment();
            using var toast = new InfoToast("a", "b", t, t.Understood);
            var chosen = new List<string>();
            toast.Chosen += chosen.Add;
            ShowOffScreen(toast);
            // Its controls: a window of a program with no other one can still be Windows' active one (the build machine).
            Assert.DoesNotContain(toast.Descendants<Control>(), c => c.Focused);
            var button = Named(toast, t.Understood);
            Assert.False(button.CanSelect);
            button.AccessibilityObject.DoDefaultAction();   // a screen reader can still press it
            Assert.Equal(new[] { Actions.Close }, chosen);
        });

        [Theory, MemberData(nameof(Cultures), MemberType = typeof(WindowsSmokeTests))]
        public void Toasts_stay_long_enough_to_be_read(string culture) => Sta(culture, t =>
        {
            using var env = new FakeEnvironment();
            using (var brief = new InfoToast("a", "b", t)) Assert.Equal(TimeSpan.FromSeconds(20), brief.AutoHideAfter);
            UiEnvironment.MessageDurationSeconds = () => 60;
            using (var longer = new InfoToast("a", "b", t)) Assert.Equal(TimeSpan.FromSeconds(60), longer.AutoHideAfter);
            UiEnvironment.MessageDurationSeconds = () => null;
            using (var unknown = new InfoToast("a", "b", t)) Assert.Equal(TimeSpan.FromSeconds(20), unknown.AutoHideAfter);

            var error = new InfoToast("a", "b", t, isError: true);
            Assert.Equal(Timeout.InfiniteTimeSpan, error.AutoHideAfter);
            ShowOffScreen(error);
            Assert.Equal(0, error.HideTimersCreated);
            error.Dispose();

            var toast = new InfoToast("a", "b", t);
            ShowOffScreen(toast);
            var mouse = new Point(toast.Left + 5, toast.Top + 5);
            toast.CursorPosition = () => mouse;
            toast.HideTimerElapsed();
            Assert.False(toast.IsDisposed, "the mouse is over it");
            mouse = new Point(toast.Left - 5, toast.Top - 5);
            toast.HideTimerElapsed();
            Assert.True(toast.IsDisposed);
        });

        [Theory, MemberData(nameof(Cultures), MemberType = typeof(WindowsSmokeTests))]
        public void The_same_error_is_not_stacked_twice(string culture) => Sta(culture, t =>
        {
            using var env = new FakeEnvironment();
            var stack = new ToastStack(() => env.Area, toast => { _ = toast.Handle; });
            using var first = new InfoToast("a", "b", t, isError: true);
            var second = new InfoToast("a", "b", t, isError: true);
            using var other = new InfoToast("a", "c", t, isError: true);
            stack.Add(first); stack.Add(second); stack.Add(other);
            Assert.Equal(2, stack.Count);
            Assert.True(second.IsDisposed);
        });

        [Theory, MemberData(nameof(Cultures), MemberType = typeof(WindowsSmokeTests))]
        public void The_main_window_tells_a_screen_reader_what_it_draws(string culture) => Sta(culture, t =>
        {
            using var env = new FakeEnvironment();
            using var main = Main(t, "protected");
            ShowOffScreen(main);
            var view = DashboardSamples.View("protected", t);
            var panels = main.Descendants<Panel>().Where(p => p.AccessibleRole == AccessibleRole.Grouping).ToList();
            var recent = panels.Single(p => p.AccessibleName!.StartsWith(t.RecentTitle));
            foreach (var row in view.Recent)
            {
                Assert.Contains(row.Text, recent.AccessibleName);
                Assert.Contains(row.TimeText, recent.AccessibleName);
            }
            foreach (var card in view.Cards)
                Assert.Contains($"{card.Title}: {card.Value}. {card.Chip}.", panels.Single(p => p.AccessibleName!.StartsWith(card.Title + ":")).AccessibleName);

            main.Announced.Clear();
            main.SetData(view);
            Assert.DoesNotContain(AccessibleEvents.NameChange, main.Announced);
            main.SetData(DashboardSamples.View("offline", t));
            Assert.Contains(AccessibleEvents.NameChange, main.Announced);
            Assert.Contains(t.RecentEmpty, recent.AccessibleName);
        });

        [Theory, MemberData(nameof(Cultures), MemberType = typeof(WindowsSmokeTests))]
        public void Links_shields_details_and_lists_are_described(string culture) => Sta(culture, t =>
        {
            using var env = new FakeEnvironment();
            foreach (var make in EveryWindow())
            {
                using var form = make(t);
                Assert.All(form.Descendants<LinkLabel>(), l => Assert.Equal(LinkBehavior.AlwaysUnderline, l.LinkBehavior));
            }
            using var alert = Alert(t);
            Assert.Equal(t.NeedsUacHint, Named(alert, t.ItsMine).AccessibleDescription);
            Assert.Null(Named(alert, t.CloseAndQuarantine).AccessibleDescription);
            Assert.Equal(t.DetailsName, alert.Descendants<TextBox>().Single().AccessibleName);
            using var history = History(t);
            Assert.Equal(new[] { t.TabHistory, t.TabApprovals }, history.Descendants<ListView>().Select(l => l.AccessibleName).ToArray());
        });

        // ---- history tabs ----

        [Theory, MemberData(nameof(Cultures), MemberType = typeof(WindowsSmokeTests))]
        public void History_tabs_expose_the_selection_and_the_tab_order_reads_in_order(string culture) => Sta(culture, t =>
        {
            using var env = new FakeEnvironment();
            using var history = History(t);
            ShowOffScreen(history);
            var tabs = history.Descendants<RadioButton>().ToList();
            Assert.Equal(new[] { t.TabHistory, t.TabApprovals }, tabs.Select(r => r.Text).ToArray());
            Assert.All(tabs, r => Assert.Equal(Appearance.Button, r.Appearance));
            Assert.True(tabs[0].Checked && tabs[0].Font.Bold && !tabs[1].Font.Bold, "the selection shows in more than colour");

            var approvals = history.Descendants<ListView>().Last();
            tabs[1].Checked = true;
            Assert.True(approvals.Visible);
            Assert.True(tabs[1].Font.Bold && !tabs[0].Font.Bold);

            history.SelectApproval(0);
            var order = new List<string>();
            Control current = tabs[1];
            for (var i = 0; i < 3; i++)
            {
                FocusOn(history, current);
                Assert.True(history.SelectNextControl(current, true, true, true, true));
                current = history.ActiveControl!;
                order.Add(current is ListView ? "list" : current.Text);
            }
            Assert.Equal(new[] { "list", t.RemoveApproval, t.Close }, order.ToArray());
            tabs[0].Checked = true;
            var first = history.Descendants<ListView>().First();
            FocusOn(history, first);
            history.SelectNextControl(first, true, true, true, true);
            Assert.Equal(t.Export, history.ActiveControl!.Text);
        });

        // ---- focus ----

        private static Color Edge(Control control)
        {
            using var bitmap = new Bitmap(control.Width, control.Height);
            control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, control.Size));
            return bitmap.GetPixel(1, control.Height / 2);
        }

        [Theory, MemberData(nameof(Cultures), MemberType = typeof(WindowsSmokeTests))]
        public void The_keyboard_focus_is_visible_on_buttons_links_and_tabs(string culture) => Sta(culture, t =>
        {
            using var env = new FakeEnvironment();
            foreach (var theme in new[] { Theme.Light, Theme.Dark })
            {
                var forms = new Form[] { Alert(t, theme), History(t, theme), Main(t, "attention", theme) };
                foreach (var form in forms)
                {
                    ShowOffScreen(form);
                    foreach (var control in form.Descendants<Control>().Where(c => c is ButtonBase or LinkLabel && c.Visible && c.CanSelect).ToList())
                    {
                        FocusOn(form, control);
                        // On the header's gradient the ring takes the header's text colour.
                        var onHeader = form is MainWindow && control is Button;
                        Assert.Equal((onHeader ? theme.HeaderFore : theme.Fore).ToArgb(), Edge(control).ToArgb());
                    }
                    form.Dispose();
                }
            }
        });

        // ---- high contrast ----

        [Theory, MemberData(nameof(Cultures), MemberType = typeof(WindowsSmokeTests))]
        public void A_disabled_button_can_still_be_read_in_high_contrast(string culture) => Sta(culture, t =>
        {
            using var env = new FakeEnvironment(highContrast: true);
            UiEnvironment.SystemColor = c => c switch
            {
                KnownColor.GrayText => Color.Lime,
                KnownColor.WindowText or KnownColor.ControlText => Color.White,
                _ => Color.Black,
            };
            using var form = Confirm(t);
            ShowOffScreen(form);
            var yes = Named(form, t.YesRelease);
            Assert.False(yes.Enabled);
            using var bitmap = new Bitmap(yes.Width, yes.Height);
            yes.DrawToBitmap(bitmap, new Rectangle(Point.Empty, yes.Size));
            var written = Enumerable.Range(0, bitmap.Width).Any(x => Enumerable.Range(0, bitmap.Height).Any(y =>
            {
                var p = bitmap.GetPixel(x, y);
                return p.G > 128 && p.R < 100;   // the disabled text colour (smoothed edges included)
            }));
            Assert.True(written, "the text of the disabled button shows");
        });

        [Fact]
        public void The_high_contrast_theme_uses_only_system_colours()
        {
            using var env = new FakeEnvironment(highContrast: true);
            var theme = Theme.Detect();
            Assert.True(theme.IsHighContrast);
            foreach (var p in typeof(Theme).GetProperties().Where(p => p.PropertyType == typeof(Color)))
                Assert.True(((Color)p.GetValue(theme)!).IsSystemColor, p.Name + " is a system colour");
            Assert.Equal(theme.Header, theme.HeaderEnd);
            Assert.Equal(theme.HeaderWarn, theme.HeaderWarnEnd);
            Assert.Equal(theme.HeaderOff, theme.HeaderOffEnd);
        }

        [Theory, MemberData(nameof(Cultures), MemberType = typeof(WindowsSmokeTests))]
        public void Open_windows_follow_high_contrast_as_it_is_turned_on_and_off(string culture) => Sta(culture, t =>
        {
            using var env = new FakeEnvironment();
            foreach (var make in EveryWindow())
            {
                using var form = make(t);
                ShowOffScreen(form);
                var usual = form.BackColor;
                var button = form.Descendants<ButtonBase>().First();
                var usualButton = button.ForeColor;

                env.HighContrast = true;
                SendMessage(form.Handle, WmSettingChange, IntPtr.Zero, IntPtr.Zero);
                Application.DoEvents();
                Assert.True(form.BackColor.IsSystemColor, form.GetType().Name);
                foreach (var control in form.Descendants<Control>())
                {
                    Assert.True(control.ForeColor.IsSystemColor, $"{form.GetType().Name}: {control.GetType().Name} '{control.Text}' {control.ForeColor}");
                    Assert.True(control.BackColor.IsSystemColor || control.BackColor.A == 0, $"{form.GetType().Name}: {control.GetType().Name} '{control.Text}' {control.BackColor}");
                }

                env.HighContrast = false;
                SendMessage(form.Handle, WmSettingChange, IntPtr.Zero, IntPtr.Zero);
                Application.DoEvents();
                Assert.Equal(usual, form.BackColor);
                Assert.Equal(usualButton, button.ForeColor);
            }
        });
    }
}
