using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Fabx.Core.Engine;
using Fabx.Core.State;
using Xunit;

namespace Fabx.Ui.Tests
{
    /// <summary>
    /// Renders every window to PNG files for a visual check. It does nothing unless the environment variable FABX_SHOTS names a folder:
    /// <c>FABX_SHOTS=C:\some\folder dotnet test tests/FABX.Ui.Tests --filter Gallery</c>. All data is fake. The test host is not
    /// DPI aware, so the pictures come out at the screen's own scale (one DPI per run; set Windows' scaling to see another).
    /// </summary>
    public class GalleryTests
    {
        [Fact]
        public void Gallery()
        {
            var folder = Environment.GetEnvironmentVariable("FABX_SHOTS");
            if (string.IsNullOrWhiteSpace(folder)) return;
            Directory.CreateDirectory(folder);
            foreach (var culture in new[] { "es", "en" })
                foreach (var dark in new[] { false, true })
                {
                    var theme = dark ? Theme.Dark : Theme.Light;
                    var prefix = $"{culture}-{(dark ? "dark" : "light")}";
                    WindowsSmokeTests.Sta(culture, t => RenderAll(folder!, prefix, t, theme));
                }
        }

        private static MemberView Member(string path, string? signer = null) => new() { Pid = 4242, ImagePath = path, Signer = signer, Sha256 = "9F2C41D7A0B35E86C1D4F7A92B6E03C85A17D4E9B2F60C38A1D5E7F94B20C6A3", SignatureState = signer == null ? "Unsigned" : "Valid" };

        private static FrozenGroupView Group(FreezeKind kind)
        {
            var browser = kind == FreezeKind.BrowserDebug;
            var g = new FrozenGroupView
            {
                Group = "g-" + kind,
                Kind = kind,
                // A browser driven through debugging: chrome.exe (signed) was launched by Updater.exe (unsigned, in Downloads).
                Culprit = browser ? Member(@"C:\Program Files\Google\Chrome\Application\chrome.exe", "Google LLC") : Member(@"C:\Users\ana\Downloads\Hack Launcher.exe"),
                Launcher = browser ? Member(@"C:\Users\ana\Downloads\Updater.exe") : null,
                // A shell started by a program without internet: that program is the suspect (no launcher is invented for it).
                Parent = kind == FreezeKind.QuarantinedChild ? Member(@"C:\Users\ana\Downloads\Updater.exe") : null,
                Reason = "Abrió el cebo de contraseñas de Chrome.",
                ResourceLabel = "contraseñas guardadas de Chrome (cebo)",
                FrozenUtc = new DateTime(2026, 12, 8, 17, 42, 7, DateTimeKind.Utc),
                QuarantinesFile = true,
            };
            // Members as the engine lists them: the culprit and the launcher are in it too.
            g.Members.Add(g.Culprit);
            if (g.Launcher != null) g.Members.Add(g.Launcher);
            g.Members.Add(new MemberView { Pid = 4243, ImagePath = @"C:\Windows\System32\conhost.exe", Role = MemberRole.Child });
            return g;
        }

        private static NetworkNoticeView Notice(bool enforced, string id = "n1", bool dismissed = false) => new()
        {
            Id = id, ImagePath = @"C:\Users\ana\Downloads\Tool.exe", Sha256 = "9F2C41D7A0B35E86C1D4F7A92B6E03C85A17D4E9B2F60C38A1D5E7F94B20C6A3", SignatureState = "Unsigned", Enforced = enforced, ProgramApprovable = true, FolderApprovable = true, Dismissed = dismissed,
            Reason = enforced ? "" : "El cortafuegos de Windows está apagado.", TimeUtc = new DateTime(2026, 12, 8, 17, 30, 0, DateTimeKind.Utc),
        };

        private static void RenderAll(string folder, string prefix, Texts t, Theme theme)
        {
            foreach (FreezeKind kind in Enum.GetValues(typeof(FreezeKind)))
            {
                Shoot(new AlertWindow(FreezeAlertView.From(Group(kind), t), t, theme), folder, $"{prefix}-alert-{kind}");
            }
            var gone = Group(FreezeKind.Decoy);
            gone.SubjectMissing = true;
            Shoot(new AlertWindow(FreezeAlertView.From(gone, t), t, theme), folder, $"{prefix}-alert-subject-gone");
            Shoot(new NetworkToast(NoticeView.From(Notice(enforced: true), t), t, theme), folder, $"{prefix}-network-toast-enforced");
            Shoot(new NetworkToast(NoticeView.From(Notice(enforced: false), t), t, theme), folder, $"{prefix}-network-toast-not-enforced");
            Shoot(new InfoToast("FABX", t.NotRunning, t, t.Close, theme: theme), folder, $"{prefix}-info-toast");
            Shoot(new LearningPrompt(t, theme), folder, $"{prefix}-learning-prompt");

            var history = new HistoryWindow(t, theme);
            history.SetData(
                new[]
                {
                    new HistoryEntry { TimeUtc = new DateTime(2026, 12, 8, 17, 42, 7, DateTimeKind.Utc), Verdict = "Freeze", Reason = "Abrió el cebo de contraseñas de Chrome.", ImagePath = @"C:\Users\ana\Downloads\Hack Launcher.exe", Resource = @"C:\Users\ana\AppData\Local\Google\Chrome\User Data\Default\Login Data" },
                    new HistoryEntry { TimeUtc = new DateTime(2026, 12, 8, 17, 30, 0, DateTimeKind.Utc), Verdict = "QuarantineNetwork", Reason = "Programa nuevo sin firmar: sin internet.", ImagePath = @"C:\Users\ana\Downloads\Tool.exe" },
                },
                new[]
                {
                    new ApprovalView { Id = "a1", Kind = ApprovalKind.Network, ExeName = "Tool.exe", Signer = "Acme Software", CreatedUtc = new DateTime(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc) },
                    new ApprovalView { Id = "a2", Kind = ApprovalKind.AdminRun, Sha256 = "9F2C41D7A0B35E86", CreatedUtc = new DateTime(2026, 12, 7, 9, 5, 0, DateTimeKind.Utc) },
                },
                new[] { Notice(true, "n1"), Notice(true, "n2", dismissed: true) });
            Shoot(history, folder, $"{prefix}-history-window");

            var withApprovals = new HistoryWindow(t, theme);
            withApprovals.SetData(new HistoryEntry[0], new[] { new ApprovalView { Id = "a1", Kind = ApprovalKind.Network, ExeName = "Tool.exe", Signer = "Acme Software", CreatedUtc = new DateTime(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc) } }, new NetworkNoticeView[0]);
            withApprovals.SelectApproval(0);
            Shoot(withApprovals, folder, $"{prefix}-history-window-approvals");

            Shoot(new ConfirmWindow(ConfirmView.ForRelease(Group(FreezeKind.Decoy), t), t, theme), folder, $"{prefix}-confirm-release");
            foreach (var kind in new[] { FreezeKind.GuardedFile, FreezeKind.BrowserDebug, FreezeKind.QuarantinedChild, FreezeKind.Other })
                Shoot(new ConfirmWindow(ConfirmView.ForRelease(Group(kind), t), t, theme), folder, $"{prefix}-confirm-release-{kind}");
            Shoot(new ConfirmWindow(ConfirmView.ForRelease(Group(FreezeKind.AdminRun), t), t, theme), folder, $"{prefix}-confirm-admin");
            Shoot(new ConfirmWindow(ConfirmView.ForNetwork(Notice(true), wholeFolder: false, t), t, theme), folder, $"{prefix}-confirm-network");
            Shoot(new ConfirmWindow(ConfirmView.ForNetwork(Notice(true), wholeFolder: true, t), t, theme), folder, $"{prefix}-confirm-network-folder");
            Shoot(new MessageWindow(t.ApproveNotPending, t, theme), folder, $"{prefix}-message");
            foreach (var level in DashboardSamples.Names)
            {
                var main = new MainWindow(t, theme);
                main.SetData(DashboardSamples.View(level, t));
                Shoot(main, folder, $"{prefix}-main-{level}");
            }
        }

        private static void Shoot(Form form, string folder, string name)
        {
            try
            {
                WindowsSmokeTests.ShowOffScreen(form);
                form.PerformLayout();
                using var bitmap = new Bitmap(form.Width, form.Height, PixelFormat.Format32bppArgb);
                form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
                bitmap.Save(Path.Combine(folder, name + ".png"), ImageFormat.Png);
            }
            finally
            {
                form.Close();
                form.Dispose();
            }
        }
    }
}
