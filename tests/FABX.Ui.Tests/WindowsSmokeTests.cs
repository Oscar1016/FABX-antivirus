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
            var active = Assert.IsType<Button>(form.ActiveControl);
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
        public void Buttons_that_need_UAC_show_the_shield_style(string culture) => Sta(culture, t =>
        {
            var alert = new AlertWindow(FreezeAlertView.From(Group(FreezeKind.Decoy), t), t);
            Assert.Equal(FlatStyle.System, alert.Descendants<Button>().Single(b => b.Text == t.ItsMine).FlatStyle);
            Assert.Equal(FlatStyle.Flat, alert.Descendants<Button>().Single(b => b.Text == t.CloseAndQuarantine).FlatStyle);
            _ = alert.Handle;
            alert.Dispose();

            var toast = new NetworkToast(NoticeView.From(Notice(), t), t);
            var styles = toast.Descendants<Button>().ToDictionary(b => b.Text, b => b.FlatStyle);
            Assert.Equal(FlatStyle.System, styles[t.AllowInternet]);
            Assert.Equal(FlatStyle.System, styles[t.AllowFolderAlways]);
            Assert.Equal(FlatStyle.Flat, styles[t.KeepBlocked]);
            Assert.Equal(FlatStyle.Flat, styles[t.CloseProgram]);
            toast.Dispose();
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
                new LearningPrompt(t),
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
            form.Dispose();
            Assert.Equal(new[] { Actions.AllowInternet, Actions.AllowFolder, Actions.KeepBlocked, Actions.Close }, chosen);
        });

        [Theory, MemberData(nameof(Cultures))]
        public void LearningPrompt_offers_enable_and_later(string culture) => Sta(culture, t =>
        {
            var form = new LearningPrompt(t);
            var chosen = new List<string>();
            form.Chosen += chosen.Add;
            _ = form.Handle;
            foreach (var b in form.Descendants<Button>().ToList()) Click(b);
            form.Dispose();
            Assert.Equal(new[] { Actions.Enable, Actions.Later }, chosen);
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

        [Theory, MemberData(nameof(Cultures))]
        public void HistoryWindow_escape_closes_and_columns_follow_the_dpi(string culture) => Sta(culture, t =>
        {
            var form = SampleHistory(t);
            _ = form.Handle;
            var list = form.Descendants<ListView>().First();
            Assert.Equal(form.LogicalToDeviceUnits(140), list.Columns[0].Width);
            ShowOffScreen(form);
            Assert.True(PressEscape(form));
            Application.DoEvents();
            Assert.True(form.IsDisposed);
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
                Assert.NotEqual(normal.GetPixel(16, 12), offline.GetPixel(16, 12));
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
                ("learning", () => new LearningPrompt(t)),
                ("history", () => SampleHistory(t)),
                ("confirm", () => new ConfirmWindow(ConfirmView.ForRelease(Group(FreezeKind.Decoy), t), t)),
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
