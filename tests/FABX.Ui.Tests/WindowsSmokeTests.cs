using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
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
            Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "the window thread did not finish");
            if (error != null) throw new Exception("window test failed", error);
        }

        /// <summary>A form that was never shown is not Visible, so Button.PerformClick does nothing: raise the click directly.</summary>
        private static void Click(Button button) =>
            typeof(Button).GetMethod("OnClick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(button, new object[] { EventArgs.Empty });

        private static void ShowOffScreenAndClose(Form form)
        {
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-30000, -30000);
            form.Show();
            Application.DoEvents();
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

        private static NetworkNoticeView Notice(bool enforced = true) => new() { Id = "n", ImagePath = @"C:\Users\Test\x.exe", Enforced = enforced, ProgramApprovable = true, FolderApprovable = true };

        [Theory, MemberData(nameof(Cultures))]
        public void AlertWindow_opens_and_closes_for_every_kind(string culture) => Sta(culture, t =>
        {
            foreach (FreezeKind kind in Enum.GetValues(typeof(FreezeKind)))
            {
                var form = new AlertWindow(AlertView.From(Group(kind), t), t);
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
            var form = new AlertWindow(AlertView.From(Group(FreezeKind.Decoy), t), t);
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

        [Theory, MemberData(nameof(Cultures))]
        public void HistoryWindow_opens_with_data_and_with_none(string culture) => Sta(culture, t =>
        {
            var empty = new HistoryWindow(t);
            ShowOffScreenAndClose(empty);

            var form = new HistoryWindow(t);
            form.SetData(
                new[] { new HistoryEntry { TimeUtc = DateTime.UtcNow, Verdict = "Freeze", Reason = "motivo", ImagePath = @"C:\a.exe" }, new HistoryEntry { TimeUtc = DateTime.UtcNow, Verdict = "LogOnly", Reason = "otro" } },
                new[] { new ApprovalView { Id = "a1", Kind = ApprovalKind.Network, ExeName = "a.exe", Signer = "Acme" }, new ApprovalView { Id = "a2", Kind = ApprovalKind.AdminRun, Sha256 = "AB" } },
                new[] { Notice(), new NetworkNoticeView { Id = "d", Dismissed = true } });
            var chosen = new List<string>();
            form.Chosen += chosen.Add;
            _ = form.Handle;
            form.SelectApproval(0);
            Click(form.Descendants<Button>().First(b => b.Text == t.RemoveApproval));
            Assert.Equal(new[] { Actions.RemoveApproval + ":a1" }, chosen);
            ShowOffScreenAndClose(form);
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
            Assert.True(gdiAfter - gdiBefore < 10, $"GDI objects grew from {gdiBefore} to {gdiAfter}");
            Assert.True(userAfter - userBefore < 10, $"USER objects grew from {userBefore} to {userAfter}");
        }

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
