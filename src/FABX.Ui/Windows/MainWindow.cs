using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Fabx.Core.Engine;

namespace Fabx.Ui
{
    /// <summary>The pages of the main window, in the order of its menu.</summary>
    public enum MainPage { Status, History, Approvals, Settings }

    /// <summary>
    /// The main window: a menu at the left and one page at a time (state, history, approvals, settings). It shows what it is given
    /// (<see cref="SetData"/>, <see cref="SetRecords"/>) and raises <c>Chosen</c> with a <see cref="DashboardActions"/> id or
    /// <c>"removeApproval:&lt;approval id&gt;"</c>; it never talks to the service. Exporting the history writes a CSV the user picks (the user
    /// name hidden). No control is created after the constructor. Esc closes the window.
    /// </summary>
    public sealed class MainWindow : ThemedForm
    {
        private readonly Icon _icon;
        private readonly MenuPanel _menu;
        private readonly StatusPage _status;
        private readonly ListPage _history;
        private readonly ListPage _approvals;
        private readonly SettingsPage _settings;
        private readonly Panel[] _pages;
        private readonly Button _remove;
        private List<HistoryEntry> _entries = new();
        private List<ApprovalView> _approvalData = new();
        private bool _offline = true;
        private Size? _minimum;   // the scaled minimum, before the screen limits it

        protected override bool EscapeCloses => true;

        public MainWindow(Texts texts, Theme? theme = null) : base(texts, theme)
        {
            Text = Caption;
            ShowIcon = true;
            ShowInTaskbar = true;
            _icon = TrayIcons.Create(TrayIconState.Normal, 32);
            Icon = _icon;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScroll = true;
            ClientSize = new Size(880, 580);
            MinimumSize = new Size(640, 420);

            _status = new StatusPage(this, () => ShowPage(MainPage.History));

            var export = MakeButton(T.Export);
            export.Click += (_, _) => ExportHistory();
            _history = new ListPage(this, T.TabHistory, intro: null, T.HistoryEmpty,
                new RecordList(this, T.TabHistory, new[] { RowsPanel.Content, 160, RowsPanel.Rest, RowsPanel.Content }, T.ColDate, T.ColProgram, T.ColWhat, T.ColResult), export);

            _remove = MakeButton(T.RemoveApproval);
            _remove.Click += (_, _) => { if (SelectedApprovalId is { } id) Choose(Actions.RemoveApproval + ":" + id); };
            var approvals = new RecordList(this, T.TabApprovals, new[] { RowsPanel.Rest, RowsPanel.Content, RowsPanel.Content }, T.ColProgram, T.ColKind, T.ColDate);
            approvals.SelectedIndexChanged += (_, _) => RefreshRemove();
            _approvals = new ListPage(this, T.TabApprovals, T.ApprovalsIntro, T.ApprovalsEmpty, approvals, _remove);

            _settings = new SettingsPage(this);
            _pages = new Panel[] { _status, _history, _approvals, _settings };
            foreach (var page in _pages) { page.TabIndex = 1; page.Visible = false; Controls.Add(page); }
            _menu = new MenuPanel(this, ShowPage) { Dock = DockStyle.Left, TabIndex = 0 };
            Controls.Add(_menu);

            SetData(DashboardView.From(null, false, T.NotRunning, null, T, DateTime.UtcNow, ""));
            ShowPage(MainPage.Status);
            EndBuild();
        }

        /// <summary>The usual size, never more than the screen has room for; in a window smaller than the smallest layout, the rest scrolls.</summary>
        protected override void Fit()
        {
            var area = UiEnvironment.WorkingArea(this);
            var minimum = _minimum ??= MinimumSize;
            _menu.Width = _menu.GetPreferredSize(Size.Empty).Width;
            MinimumSize = new Size(Math.Min(minimum.Width, area.Width), Math.Min(minimum.Height, area.Height));
            Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
            // Low, the pages and the lists scroll by themselves: only what the menu needs is kept.
            AutoScrollMinSize = new Size((minimum - SizeFromClientSize(Size.Empty)).Width, Scaled(300));
        }

        /// <summary>The page shown.</summary>
        public MainPage Page { get; private set; }

        public void ShowPage(MainPage page)
        {
            Page = page;
            SuspendLayout();
            for (var i = 0; i < _pages.Length; i++) _pages[i].Visible = i == (int)page;
            ResumeLayout(true);
            _menu.Select(page);
        }

        /// <summary>Shows this state in place: nothing is created again, only text, colours and what is drawn change.</summary>
        public void SetData(DashboardView view)
        {
            SuspendLayout();
            try
            {
                if (_status.SetData(view, speak: Visible) && Visible) Announced.Add(AccessibleEvents.NameChange);
                _settings.SetData(view);
                _menu.SetVersion(view.Version.Length == 0 ? "" : T.Version(view.Version));
                _offline = view.OfflineReason != null;
                _approvals.SetNote(view.OfflineReason ?? "");
                RefreshRemove();
            }
            finally { ResumeLayout(true); }
        }

        /// <summary>
        /// Replaces the lists. Entries come oldest first (as the service gives them); the newest is listed first. The selected approval (by
        /// id) stays selected if it is still there, and the lists keep their scroll position.
        /// </summary>
        public void SetRecords(IEnumerable<HistoryEntry> entries, IEnumerable<ApprovalView> approvals)
        {
            var keep = SelectedApprovalId;
            _entries = entries.ToList();
            _approvalData = approvals.ToList();
            _history.SetRows(Enumerable.Reverse(_entries).Select(e => HistoryRows.EntryForList(e, T)).ToList());
            _approvals.SetRows(_approvalData.Select(a => new HistoryRows.ListRow(HistoryRows.Approval(a, T), null)).ToList());
            var index = keep == null ? -1 : _approvalData.FindIndex(a => a.Id == keep);
            if (index >= 0) _approvals.List.Items[index].Selected = true;
            RefreshRemove();
        }

        /// <summary>The id of the approval selected in the list (null when none); the button "Quitar aprobación" acts on it.</summary>
        public string? SelectedApprovalId => _approvalData.Where((_, i) => i < _approvals.List.Items.Count && _approvals.List.Items[i].Selected).FirstOrDefault()?.Id;

        /// <summary>Shows the approvals with this one selected.</summary>
        public void SelectApproval(int index)
        {
            if (index < 0 || index >= _approvals.List.Items.Count) return;
            ShowPage(MainPage.Approvals);
            _approvals.List.Items[index].Selected = true;
            RefreshRemove();
        }

        private void RefreshRemove() => _remove.Enabled = !_offline && SelectedApprovalId != null;

        private void ExportHistory()
        {
            using var dialog = new SaveFileDialog { Filter = T.ExportFilter, FileName = "fabx-history.csv", DefaultExt = "csv", OverwritePrompt = true };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                var profile = (Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) ?? "").TrimEnd('\\', '/');
                var root = profile.Length == 0 ? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) : Path.GetDirectoryName(profile) ?? profile;
                HistoryExport.WriteFile(dialog.FileName, _entries, Environment.UserName, root, T, profile.Length == 0 ? null : Path.GetFileName(profile));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, e.Message, Caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) _icon.Dispose();
        }

        /// <summary>The menu: the pages, one under another, and the version at the bottom.</summary>
        private sealed class MenuPanel : Panel
        {
            // Characters of Windows' icon font: shield, history, check mark, settings.
            private static readonly string[] Icons = { "\uEA18", "\uE81C", "\uE73E", "\uE713" };

            private readonly Look _look;
            private readonly MenuItemButton[] _items;
            private readonly Label _version;

            public MenuPanel(ThemedForm window, Action<MainPage> choose)
            {
                _look = window.Look;
                var t = window.T;
                AccessibleName = t.MenuName;
                AccessibleRole = AccessibleRole.Grouping;
                var names = new[] { t.PageStatus, t.TabHistory, t.TabApprovals, t.PageSettings };
                _items = names.Select((name, i) => new MenuItemButton(_look, name, Icons[i]) { TabIndex = i }).ToArray();
                _version = window.NewText("", _look.Small, c => c.Muted);
                Controls.Add(_version);   // from here on it is laid out: everything it places exists
                for (var i = 0; i < _items.Length; i++)
                {
                    var page = (MainPage)i;
                    var item = _items[i];
                    item.CheckedChanged += (_, _) => { if (item.Checked) choose(page); };
                    Controls.Add(item);
                }
                window.Themed(() =>
                {
                    BackColor = _look.Theme.Side;
                    foreach (var item in _items) item.ApplyColours();
                });
            }

            public void Select(MainPage page) { if (!_items[(int)page].Checked) _items[(int)page].Checked = true; }

            public void SetVersion(string text)
            {
                _version.Text = text;
                PerformLayout();
            }

            public override Size GetPreferredSize(Size proposedSize) =>
                new(Math.Max(_look.Px(168), _items.Max(item => item.GetPreferredSize(Size.Empty).Width)), Height);

            protected override void OnLayout(LayoutEventArgs levent)
            {
                var top = _look.Px(10);
                foreach (var item in _items)
                {
                    var height = item.GetPreferredSize(Size.Empty).Height;
                    item.SetBounds(0, top, Width, height);
                    top += height;
                }
                var width = Math.Max(1, Width - _look.Px(20));
                var version = StackPage.HeightAt(_version, width);
                _version.SetBounds(_look.Px(15), Height - version - _look.Px(12), width, version);
                base.OnLayout(levent);
            }
        }
    }
}
