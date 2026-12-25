using System.Windows.Forms;

namespace Fabx.Ui
{
    /// <summary>"Ajustes": the one thing there is to choose, and which FABX this is.</summary>
    internal sealed class SettingsPage : StackPage
    {
        internal const string Repository = "github.com/Oscar1016/FABX-antivirus";

        private readonly CheckBox _notices;
        private readonly Label _offline;
        private readonly RowsPanel _about;

        public SettingsPage(ThemedForm window) : base(window)
        {
            _notices = new FlatCheckBox(Look, T.SettingsNotices);
            window.Themed(() => { _notices.BackColor = window.Colors.Back; _notices.ForeColor = window.Colors.Fore; });
            _notices.Click += (_, _) => window.Choose(DashboardActions.Notices);
            _notices.AccessibleDescription = T.SettingsNoticesDetail;

            Stack(window.NewText(T.PageSettings, Look.Title), 0);
            Stack(window.NewText(T.SettingsUpdates, Look.Strong), 20);
            Stack(_notices, 8);
            Stack(window.NewText(T.SettingsNoticesDetail, color: c => c.Muted), 4);
            Stack(_offline = window.NewText("", color: c => c.Danger), 6);
            Stack(window.NewText(T.SettingsAbout, Look.Strong), 26);
            Stack(_about = new RowsPanel(Look, T.SettingsAbout, new[] { RowsPanel.Content, RowsPanel.Rest }, padding: 9, lines: true), 7);
        }

        public void SetData(DashboardView view)
        {
            _notices.Enabled = view.UpdateNotices != null;
            if (view.UpdateNotices is { } on) _notices.Checked = on;
            _offline.Text = view.OfflineReason ?? "";
            ShowPart(_offline, view.OfflineReason != null);
            _about.SetRows(new[]
            {
                new[] { new Cell(T.AboutVersion, Tone.Muted), new Cell(view.Version) },
                new[] { new Cell(T.AboutName, Tone.Muted), new Cell("Fake Antivirus Blocker by Xia") },
                new[] { new Cell(T.AboutCode, Tone.Muted), new Cell(Repository) },
                new[] { new Cell(T.AboutLicense, Tone.Muted), new Cell("MIT") },
            });
            PerformLayout();
        }
    }
}
