using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Fabx.Core.Engine;

namespace Fabx.Ui
{
    /// <summary>
    /// History, approvals (removable) and programs without internet (each one actionable), in one window. It shows what it is given
    /// with <see cref="SetData"/>; the buttons raise <c>Chosen("removeApproval:&lt;approval id&gt;")</c> and
    /// <c>Chosen("allowInternet|allowFolder|close:&lt;notice id&gt;")</c>. Exporting the history writes a CSV the user picks (the user
    /// name hidden); it touches no pipe. Esc closes the window.
    /// </summary>
    public sealed class HistoryWindow : ThemedForm
    {
        private readonly ListView _history;
        private readonly ListView _approvals;
        private readonly ListView _notices;
        private readonly Button[] _tabs;
        private readonly Button _remove;
        private readonly Button _export;
        private readonly Button _allowInternet;
        private readonly Button _allowFolder;
        private readonly Button _closeProgram;
        private List<HistoryEntry> _entries = new();
        private List<ApprovalView> _approvalData = new();
        private List<NetworkNoticeView> _noticeData = new();
        private int _selectedApproval = -1;
        private int _selectedNotice = -1;
        private bool _offline;

        protected override bool EscapeCloses => true;

        /// <summary>
        /// While the service is away nothing can be decided: the buttons that call it stay disabled and the caption says why (<paramref
        /// name="reason"/>); null is online again. Exporting only writes a local file, so it keeps working.
        /// </summary>
        public void SetOffline(string? reason)
        {
            _offline = reason != null;
            Text = reason == null ? T.HistoryTitle : T.HistoryTitle + " — " + reason;
            _remove.Enabled = !_offline && _selectedApproval >= 0;
            UpdateNoticeButtons();
        }

        public HistoryWindow(Texts texts, Theme? theme = null) : base(texts, theme)
        {
            Text = T.HistoryTitle;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(820, 480);
            MinimumSize = new Size(560, 320);

            // Widths: >0 fixed (logical pixels), 0 fits the content, -1 takes the rest of the width.
            _history = NewList(new[] { 0, 280, 200, -1 }, T.ColDate, T.ColWhat, T.ColProgram, T.ColResource);
            _approvals = NewList(new[] { 0, -1, 0 }, T.ColKind, T.ColDetail, T.ColDate);
            _notices = NewList(new[] { -1, 0, 0 }, T.ColProgram, T.ColKind, T.ColDate);
            _approvals.SelectedIndexChanged += (_, _) => SelectApprovalIndex(_approvals.SelectedIndices.Count > 0 ? _approvals.SelectedIndices[0] : -1);
            _notices.SelectedIndexChanged += (_, _) => SelectNoticeIndex(_notices.SelectedIndices.Count > 0 ? _notices.SelectedIndices[0] : -1);

            var names = new[] { T.TabHistory, T.TabApprovals, T.TabWithoutInternet };
            var lists = new[] { _history, _approvals, _notices };
            var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(8, 8, 8, 0), BackColor = Color.Transparent };
            _tabs = new Button[3];
            for (var i = 0; i < 3; i++)
            {
                var index = i;
                _tabs[i] = MakeButton(names[i], primary: false);
                _tabs[i].Click += (_, _) => ShowList(index);
                top.Controls.Add(_tabs[i]);
            }

            _remove = MakeButton(T.RemoveApproval, primary: false);
            _remove.Enabled = false;
            _remove.Click += (_, _) =>
            {
                if (_selectedApproval >= 0 && _selectedApproval < _approvalData.Count)
                    Choose(Actions.RemoveApproval + ":" + _approvalData[_selectedApproval].Id);
            };
            _export = MakeButton(T.Export, primary: false);
            _export.Click += (_, _) => ExportHistory();
            _allowInternet = NoticeButton(T.AllowInternet, Actions.AllowInternet, uac: true);
            _allowFolder = NoticeButton(T.AllowFolderAlways, Actions.AllowFolder, uac: true);
            _closeProgram = NoticeButton(T.CloseProgram, Actions.Close, uac: false);
            var closeButton = MakeButton(T.Close, primary: true);
            closeButton.Click += (_, _) => Close();
            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8), BackColor = Color.Transparent };
            bottom.Controls.Add(closeButton);
            bottom.Controls.Add(_export);
            bottom.Controls.Add(_remove);
            bottom.Controls.Add(_closeProgram);
            bottom.Controls.Add(_allowFolder);
            bottom.Controls.Add(_allowInternet);

            foreach (var list in lists) { list.Dock = DockStyle.Fill; Controls.Add(list); }
            Controls.Add(bottom);
            Controls.Add(top);
            ShowList(0);
            UpdateNoticeButtons();
        }

        private Button NoticeButton(string text, string action, bool uac)
        {
            var button = MakeButton(text, primary: false, uac: uac);
            button.Enabled = false;
            button.Click += (_, _) =>
            {
                if (_selectedNotice >= 0 && _selectedNotice < _noticeData.Count)
                    Choose(action + ":" + _noticeData[_selectedNotice].Id);
            };
            return button;
        }

        private readonly Dictionary<ListView, int[]> _widths = new();

        /// <summary>The header is drawn by hand so the dark theme reaches it; column widths follow <see cref="FitColumns"/>.</summary>
        private ListView NewList(int[] widths, params string[] names)
        {
            var list = new ListView
            {
                View = View.Details,
                FullRowSelect = true,
                HideSelection = false,
                MultiSelect = false,
                ShowItemToolTips = true,
                BackColor = Colors.Surface,
                ForeColor = Colors.Fore,
                BorderStyle = BorderStyle.None,
                HeaderStyle = ColumnHeaderStyle.Nonclickable,
                OwnerDraw = true,
            };
            foreach (var name in names) list.Columns.Add(name, LogicalToDeviceUnits(120));
            _widths[list] = widths;
            list.DrawColumnHeader += DrawHeader;
            list.DrawItem += (_, e) => e.DrawDefault = true;
            list.DrawSubItem += (_, e) => e.DrawDefault = true;
            list.SizeChanged += (_, _) => FitColumns(list);
            return list;
        }

        /// <summary>
        /// Fixed columns keep their (scaled) width, "content" columns are as wide as their widest text, and the "rest" column takes
        /// what is left, so the table fills the window and follows its size.
        /// </summary>
        private void FitColumns(ListView list)
        {
            var widths = _widths[list];
            var padding = LogicalToDeviceUnits(24);
            var used = 0;
            var rest = -1;
            for (var i = 0; i < widths.Length; i++)
            {
                if (widths[i] < 0) { rest = i; continue; }
                int w;
                if (widths[i] > 0) w = LogicalToDeviceUnits(widths[i]);
                else
                {
                    w = TextRenderer.MeasureText(list.Columns[i].Text, BoldFont).Width;
                    foreach (ListViewItem item in list.Items)
                        w = Math.Max(w, TextRenderer.MeasureText(item.SubItems[i].Text, Font).Width);
                    w += padding;
                }
                list.Columns[i].Width = w;
                used += w;
            }
            if (rest >= 0) list.Columns[rest].Width = Math.Max(LogicalToDeviceUnits(120), list.ClientSize.Width - used);
        }

        private void DrawHeader(object? sender, DrawListViewColumnHeaderEventArgs e)
        {
            using (var back = new SolidBrush(Colors.ButtonBack)) e.Graphics.FillRectangle(back, e.Bounds);
            using (var line = new Pen(Colors.Border)) e.Graphics.DrawLine(line, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            var textBounds = Rectangle.Inflate(e.Bounds, -LogicalToDeviceUnits(6), 0);
            TextRenderer.DrawText(e.Graphics, e.Header?.Text ?? "", BoldFont, textBounds, Colors.Fore,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        private void ShowList(int index)
        {
            _history.Visible = index == 0;
            _approvals.Visible = index == 1;
            _notices.Visible = index == 2;
            for (var i = 0; i < _tabs.Length; i++)
            {
                _tabs[i].BackColor = i == index ? Colors.Accent : Colors.ButtonBack;
                _tabs[i].ForeColor = i == index ? Colors.AccentFore : Colors.Fore;
            }
            _export.Visible = index == 0;
            _remove.Visible = index == 1;
            _allowInternet.Visible = _allowFolder.Visible = _closeProgram.Visible = index == 2;
            FitColumns(index == 0 ? _history : index == 1 ? _approvals : _notices);
        }

        /// <summary>The id of the approval selected in the list (null when none); the button "Quitar aprobación" acts on it.</summary>
        public string? SelectedApprovalId => _selectedApproval >= 0 && _selectedApproval < _approvalData.Count ? _approvalData[_selectedApproval].Id : null;

        /// <summary>The id of the program without internet selected in the list (null when none).</summary>
        public string? SelectedNoticeId => _selectedNotice >= 0 && _selectedNotice < _noticeData.Count ? _noticeData[_selectedNotice].Id : null;

        /// <summary>
        /// Replaces what the window shows. Entries come oldest first (as the service gives them); the newest is listed first.
        /// The selected approval and program (by id) stay selected if they are still there, and the lists keep their scroll position.
        /// </summary>
        public void SetData(IEnumerable<HistoryEntry> entries, IEnumerable<ApprovalView> approvals, IEnumerable<NetworkNoticeView> withoutInternet)
        {
            var keepApproval = SelectedApprovalId;
            var keepNotice = SelectedNoticeId;
            var tops = new[] { TopIndex(_history), TopIndex(_approvals), TopIndex(_notices) };
            _entries = entries.ToList();
            _approvalData = approvals.ToList();
            _noticeData = withoutInternet.ToList();
            Fill(_history, Enumerable.Reverse(_entries).Select(HistoryRows.EntryForList).Select(r => (r.Cells, r.ToolTip)));
            Fill(_approvals, _approvalData.Select(a => (HistoryRows.Approval(a, T), (string?)null)));
            Fill(_notices, _noticeData.Select(n => (HistoryRows.Notice(n, T), string.IsNullOrWhiteSpace(n.ImagePath) ? null : Fmt.Visible(n.ImagePath))));
            SelectApprovalIndex(-1);
            SelectNoticeIndex(-1);
            var a = keepApproval == null ? -1 : _approvalData.FindIndex(x => x.Id == keepApproval);
            if (a >= 0) { _approvals.Items[a].Selected = true; SelectApprovalIndex(a); }
            var n = keepNotice == null ? -1 : _noticeData.FindIndex(x => x.Id == keepNotice);
            if (n >= 0) { _notices.Items[n].Selected = true; SelectNoticeIndex(n); }
            RestoreTop(_history, tops[0]);
            RestoreTop(_approvals, tops[1]);
            RestoreTop(_notices, tops[2]);
        }

        private static int TopIndex(ListView list) => list.IsHandleCreated && list.TopItem != null ? list.TopItem.Index : 0;

        private static void RestoreTop(ListView list, int top)
        {
            if (!list.IsHandleCreated || top <= 0 || list.Items.Count == 0) return;
            try
            {
                // Scroll to the end of the page and back to its first row: that row ends up at the top.
                list.EnsureVisible(Math.Min(list.Items.Count - 1, top + Math.Max(1, list.ClientSize.Height / Math.Max(1, list.Font.Height + 4))));
                list.EnsureVisible(Math.Min(top, list.Items.Count - 1));
            }
            catch (ArgumentOutOfRangeException) { }
        }

        private void Fill(ListView list, IEnumerable<(string[] Cells, string? ToolTip)> rows)
        {
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach (var row in rows) list.Items.Add(new ListViewItem(row.Cells) { ToolTipText = row.ToolTip ?? "" });
            }
            finally { list.EndUpdate(); }
            FitColumns(list);
        }

        /// <summary>Selects the approval at this position (the one the "Quitar aprobación" button acts on) and shows that list.</summary>
        public void SelectApproval(int index)
        {
            if (index < 0 || index >= _approvals.Items.Count) return;
            ShowList(1);
            _approvals.Items[index].Selected = true;
            SelectApprovalIndex(index);
        }

        /// <summary>Shows the list of programs without internet.</summary>
        public void ShowNotices() => ShowList(2);

        /// <summary>Selects the program without internet at this position (the one the notice buttons act on) and shows that list.</summary>
        public void SelectNotice(int index)
        {
            if (index < 0 || index >= _notices.Items.Count) return;
            ShowList(2);
            _notices.Items[index].Selected = true;
            SelectNoticeIndex(index);
        }

        private void SelectApprovalIndex(int index)
        {
            _selectedApproval = index;
            _remove.Enabled = index >= 0 && !_offline;
        }

        private void SelectNoticeIndex(int index)
        {
            _selectedNotice = index;
            UpdateNoticeButtons();
        }

        /// <summary>The same buttons the toast offers for that program (dismissed ones too), minus "Mantener bloqueado".</summary>
        private void UpdateNoticeButtons()
        {
            var ids = _selectedNotice >= 0 && _selectedNotice < _noticeData.Count
                ? NoticeView.From(_noticeData[_selectedNotice], T).Actions.Select(a => a.Id).ToList()
                : new List<string>();
            _allowInternet.Enabled = !_offline && ids.Contains(Actions.AllowInternet);
            _allowFolder.Enabled = !_offline && ids.Contains(Actions.AllowFolder);
            _closeProgram.Enabled = !_offline && ids.Contains(Actions.Close);
        }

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
                MessageBox.Show(this, e.Message, T.HistoryTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
