using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Fabx.Core.Analysis;
using Fabx.Core.Engine;
using Fabx.Core.Localization;
using Fabx.Core.State;
using Fabx.Core.Identity;
using Xunit;

namespace Fabx.Ui.Tests
{
    /// <summary>
    /// Renders every window to PNG files for a visual check. It does nothing unless the environment variable FABX_SHOTS names a folder:
    /// <c>FABX_SHOTS=C:\some\folder dotnet test tests/FABX.Ui.Tests --filter Gallery</c>. All data is fake. The test host is not
    /// DPI aware: a bigger scale is simulated with the "text size" factor, which scales fonts and layout as a DPI would, and high
    /// contrast with a black palette (what Windows draws by itself, such as scroll bars, keeps the machine's colours).
    /// Names are window_language_scale_theme.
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
                    Render(folder!, culture, 100, dark ? "dark" : "light", dark ? Theme.Dark : Theme.Light);
            foreach (var percent in new[] { 150, 200 })
                foreach (var dark in new[] { false, true })
                    Render(folder!, "es", percent, dark ? "dark" : "light", dark ? Theme.Dark : Theme.Light);
            foreach (var percent in new[] { 100, 200 })
                Render(folder!, "es", percent, "contrast", null);
            // What a 1366 x 768 laptop does with them at 200 %: they scroll.
            Render(folder!, "es", 200, "light-small-screen", Theme.Light, new Rectangle(-30000, -30000, 1366, 728));
        }

        private static Color HighContrastBlack(KnownColor color) => color switch
        {
            KnownColor.Window or KnownColor.ButtonFace => Color.Black,
            KnownColor.Highlight => Color.FromArgb(0x8E, 0xE3, 0xF0),
            KnownColor.HighlightText => Color.Black,
            KnownColor.HotTrack => Color.FromArgb(0xFF, 0xFF, 0x00),
            KnownColor.GrayText => Color.FromArgb(0x3F, 0xF2, 0x3F),
            _ => Color.White,
        };

        /// <param name="theme">Null: high contrast.</param>
        private static void Render(string folder, string culture, int percent, string name, Theme? theme, Rectangle? screen = null)
        {
            using var env = new FakeEnvironment(textScale: percent, highContrast: theme == null);
            if (theme == null) UiEnvironment.SystemColor = HighContrastBlack;
            if (screen != null) env.Area = screen.Value;
            WindowsSmokeTests.Sta(culture, t => RenderAll(folder, $"{culture}_{percent}_{name}", t, theme));
        }

        private static MemberView Member(string path, string? signer = null) => new() { Pid = 4242, ImagePath = path, Signer = signer, Sha256 = "9F2C41D7A0B35E86C1D4F7A92B6E03C85A17D4E9B2F60C38A1D5E7F94B20C6A3", SignatureState = signer == null ? SignatureState.Unsigned : SignatureState.Valid };

        private static readonly ReasonText Opened = Reasons.DecoyOpened.With("contraseñas de Chrome");
        private static readonly ReasonText Signed = Reasons.SignedGuarded.With("Acme Backup", "contraseñas de Chrome");

        internal static FrozenGroupView Group(FreezeKind kind)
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
                Reason = Opened.Es,
                Code = Opened.Code,
                Args = Opened.Args,
                ResourceLabel = "contraseñas de Chrome",
                FrozenUtc = new DateTime(2026, 12, 8, 17, 42, 7, DateTimeKind.Utc),
                QuarantinesFile = true,
            };
            // Members as the engine lists them: the culprit and the launcher are in it too.
            g.Members.Add(g.Culprit);
            if (g.Launcher != null) g.Members.Add(g.Launcher);
            g.Members.Add(new MemberView { Pid = 4243, ImagePath = @"C:\Windows\System32\conhost.exe", Role = MemberRole.Child });
            return g;
        }

        /// <summary>What the reader would say of a typical thief, with the shipped list.</summary>
        internal static readonly ProgramReport Report = new(ReadOutcome.Read,
            TraitList.Load(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config", "rasgos.json")).Traits
                .Where(t => t.Id is "browser-passwords" or "browser-cookies" or "discord" or "roblox" or "send-discord" or "stays" or "defender").ToList(), FromSite: "cdn.discordapp.com");

        /// <summary>One that would do everything on the list.</summary>
        internal static readonly ProgramReport Everything = Report with { Traits = TraitList.Load(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config", "rasgos.json")).Traits, Hidden = true };

        private static void RenderAll(string folder, string suffix, Texts t, Theme? theme)
        {
            foreach (FreezeKind kind in Enum.GetValues(typeof(FreezeKind)))
            {
                var alert = new AlertWindow(FreezeAlertView.From(Group(kind), t), t, theme);
                // As it opens, once with everything there may be to tell, and with the least.
                if (kind != FreezeKind.Decoy) alert.SetReport(kind == FreezeKind.GuardedFile ? Report : kind == FreezeKind.QuarantinedChild ? Everything : new ProgramReport(ReadOutcome.Read, Report.Traits.Take(2).ToList()));
                Shoot(alert, folder, $"alert-{kind}_{suffix}");
            }
            var details = new AlertWindow(FreezeAlertView.From(Group(FreezeKind.BrowserDebug), t), t, theme);
            details.SetReport(Report);
            WindowsSmokeTests.ShowOffScreen(details);
            WindowsSmokeTests.ClickLink(details.Descendants<LinkLabel>().Single());
            Shoot(details, folder, $"alert-details_{suffix}");
            Shoot(new InfoToast(t.AlertTitle, t.ApproveLaunchFailed, t, t.Understood, theme: theme, isError: true), folder, $"error-toast_{suffix}");
            var gone = Group(FreezeKind.Decoy);
            gone.SubjectMissing = true;
            Shoot(new AlertWindow(FreezeAlertView.From(gone, t), t, theme), folder, $"alert-subject-gone_{suffix}");
            Shoot(new InfoToast("FABX", t.NotRunning, t, t.Close, theme: theme), folder, $"info-toast_{suffix}");

            Shoot(new InfoToast(t.UpdateAvailable("1.3.0"), t.UpdateNotice("1.2.3"), t, t.UpdateNow, Actions.Update, theme), folder, $"update-toast_{suffix}");

            Shoot(new ConfirmWindow(ConfirmView.ForRelease(Group(FreezeKind.Decoy), t), t, theme), folder, $"confirm-release_{suffix}");
            foreach (var kind in new[] { FreezeKind.GuardedFile, FreezeKind.BrowserDebug, FreezeKind.QuarantinedChild, FreezeKind.Other })
                Shoot(new ConfirmWindow(ConfirmView.ForRelease(Group(kind), t), t, theme), folder, $"confirm-release-{kind}_{suffix}");
            Shoot(new ConfirmWindow(ConfirmView.ForRelease(Group(FreezeKind.AdminRun), t), t, theme), folder, $"confirm-admin_{suffix}");
            Shoot(new MessageWindow(t.ApproveNotPending, t, theme), folder, $"message_{suffix}");
            foreach (var level in DashboardSamples.Names) Shoot(Main(t, theme, level, MainPage.Status), folder, $"main-{level}_{suffix}");
            Shoot(Main(t, theme, "protected", MainPage.History), folder, $"main-history_{suffix}");
            var approvals = Main(t, theme, "protected", MainPage.Approvals);
            approvals.SelectApproval(0);
            Shoot(approvals, folder, $"main-approvals_{suffix}");
            var blocked = Main(t, theme, "protected", MainPage.Blocked);
            blocked.SelectBlocked(0);
            Shoot(blocked, folder, $"main-blocked_{suffix}");
            Shoot(new ConfirmWindow(ConfirmView.ForNetwork(DashboardSamples.Blocked()[0], t), t, theme), folder, $"confirm-network_{suffix}");
            Shoot(Main(t, theme, "offline", MainPage.Settings), folder, $"main-settings-offline_{suffix}");
            Shoot(Main(t, theme, "protected", MainPage.Settings), folder, $"main-settings_{suffix}");
            Shoot(new MainWindow(t, theme), folder, $"main-empty_{suffix}");
        }

        private static MainWindow Main(Texts t, Theme? theme, string level, MainPage page)
        {
            var main = new MainWindow(t, theme);
            main.SetData(DashboardSamples.View(level, t));
            main.SetRecords(DashboardSamples.History(), DashboardSamples.Approvals(), page == MainPage.Blocked ? DashboardSamples.Blocked() : new List<BlockedProgramView>());
            main.ShowPage(page);
            return main;
        }

        private static void Shoot(Form form, string folder, string name)
        {
            try
            {
                if (!form.Visible) WindowsSmokeTests.ShowOffScreen(form);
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
