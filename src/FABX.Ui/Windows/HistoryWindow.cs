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
    /// History and approvals (removable), in one window. It shows what it is given
    /// with <see cref="SetData"/>; the button raises <c>Chosen("removeApproval:&lt;approval id&gt;")</c>. Exporting the history writes a CSV the user picks (the user
    /// name hidden); it touches no pipe. Esc closes the window.
    /// </summary>
    public sealed class HistoryWindow : ThemedForm
    {
        private readonly ListView _history;
        private readonly ListView _approvals;
        private readonly RadioButton[] _tabs;
        private readonly Button _remove;
        private readonly Button _export;
        private List<HistoryEntry> _entries = new();
        private List<ApprovalView> _approvalData = new();
        private int _selectedApproval = -1;
        private bool _offline;

        protected override bool EscapeCloses => true;
        private Size? _minimum;   // the scaled minimum, before the screen limits it

        /// <summary>
        /// While the service is away nothing can be decided: the buttons that call it stay disabled and the caption says why (<paramref
        /// name="reason"/>); null is online again. Exporting only writes a local file, so it keeps working.
        /// </summary>
        public void SetOffline(string? reason)
        {
            _offline = reason != null;
            Text = reason == null ? T.HistoryTitle : T.HistoryTitle + " — " + reason;
            _remove.Enabled = !_offline && _selectedApproval >= 0;
        }

        public HistoryWindow(Texts texts, Theme? theme = null) : base(texts, theme)
        {
            Text = T.HistoryTitle;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScroll = true;
            ClientSize = new Size(820, 480);
            MinimumSize = new Size(560, 320);

            // Widths: >0 fixed (logical pixels), 0 fits the content, -1 takes the rest of the width.
            _history = NewList(new[] { 0, 280, 200, -1 }, T.ColDate, T.ColWhat, T.ColProgram, T.ColResource);
            _approvals = NewList(new[] { 0, -1, 0 }, T.ColKind, T.ColDetail, T.ColDate);
            _history.AccessibleName = T.TabHistory;
            _approvals.AccessibleName = T.TabApprovals;
            _approvals.SelectedIndexChanged += (_, _) => SelectApprovalIndex(_approvals.SelectedIndices.Count > 0 ? _approvals.SelectedIndices[0] : -1);

            var names = new[] { T.TabHistory, T.TabApprovals };
            var lists = new[] { _history, _approvals };
            var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(8, 8, 8, 0), BackColor = Color.Transparent, TabIndex = 0 };
            _tabs = new RadioButton[names.Length];
            for (var i = 0; i < names.Length; i++)
            {
                var index = i;
                _tabs[i] = MakeTab(names[i]);
                _tabs[i].CheckedChanged += (_, _) => { if (_tabs[index].Checked) ShowList(index); };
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
            var closeButton = MakeButton(T.Close, primary: true);
            closeButton.Click += (_, _) => Close();
            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8), BackColor = Color.Transparent, TabIndex = 2 };
            // Added from the right; Tab goes from the left.
            _remove.TabIndex = 0; _export.TabIndex = 1; closeButton.TabIndex = 2;
            bottom.Controls.Add(closeButton);
            bottom.Controls.Add(_export);
            bottom.Controls.Add(_remove);

            foreach (var list in lists) { list.Dock = DockStyle.Fill; list.TabIndex = 1; Controls.Add(list); }
            Controls.Add(bottom);
            Controls.Add(top);
            EndBuild();
            ShowList(0);
        }

        /// <summary>A button-like radio button, so screen readers tell which list is shown; bold and underlined too, not only coloured.</summary>
        private RadioButton MakeTab(string text)
        {
            var tab = new RadioButton
            {
                Text = text,
                Appearance = Appearance.Button,
                AutoSize = true,
                FlatStyle = FlatStyle.Flat,
                UseVisualStyleBackColor = false,
                TextAlign = ContentAlignment.MiddleCenter,
                Padding = new Padding(8, 3, 8, 3),
                Margin = new Padding(0, 4, 8, 4),
                UseMnemonic = false,
            };
            void Restyle()
            {
                Colour(tab, tab.Checked ? Colors.Accent : Colors.ButtonBack, tab.Checked ? Colors.AccentFore : Colors.ButtonFore,
                    tab.Checked ? Colors.Accent : Colors.ControlBorder);
                tab.FlatAppearance.CheckedBackColor = Colors.Accent;
            }
            Themed(Restyle);
            tab.CheckedChanged += (_, _) => { tab.Font = tab.Checked ? BoldFont : Font; Restyle(); };
            tab.Paint += (_, e) =>
            {
                if (!tab.Checked) return;
                using var bar = new SolidBrush(tab.ForeColor);
                e.Graphics.FillRectangle(bar, Scaled(8), tab.Height - Scaled(5), tab.Width - Scaled(16), Scaled(2));
            };
            ShowFocus(tab, () => Colors.Fore);
            return tab;
        }

        /// <summary>The window starts at its usual size (never more than its screen has room for) and can be made small again.</summary>
        protected override void Fit()
        {
            var area = UiEnvironment.WorkingArea(this);
            var minimum = _minimum ??= MinimumSize;
            var frame = SizeFromClientSize(Size.Empty);
            MinimumSize = new Size(Math.Min(minimum.Width, area.Width), Math.Min(minimum.Height, area.Height));
            Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
            // In a smaller window than the minimum layout, the rest scrolls.
            AutoScrollMinSize = minimum - frame;
        }

        private readonly Dictionary<ListView, int[]> _widths = new();
        // The widest text of each column. Measured when the rows are set, not from the list's own items: while Windows is still putting
        // them in the list (it is being created), asking for one gives null, and the list already changes size then.
        private readonly Dictionary<ListView, int[]> _textWidths = new();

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
                BorderStyle = BorderStyle.None,
                HeaderStyle = ColumnHeaderStyle.Nonclickable,
                OwnerDraw = true,
            };
            Themed(() => { list.BackColor = Colors.Surface; list.ForeColor = Colors.Fore; });
            foreach (var name in names) list.Columns.Add(name, Scaled(120));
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
            var padding = Scaled(24);
            var used = 0;
            var rest = -1;
            for (var i = 0; i < widths.Length; i++)
            {
                if (widths[i] < 0) { rest = i; continue; }
                int w;
                if (widths[i] > 0) w = Scaled(widths[i]);
                else
                {
                    w = TextRenderer.MeasureText(list.Columns[i].Text, BoldFont).Width;
                    if (_textWidths.TryGetValue(list, out var texts)) w = Math.Max(w, texts[i]);
                    w += padding;
                }
                list.Columns[i].Width = w;
                used += w;
            }
            if (rest >= 0) list.Columns[rest].Width = Math.Max(Scaled(120), list.ClientSize.Width - used);
        }

        private void DrawHeader(object? sender, DrawListViewColumnHeaderEventArgs e)
        {
            using (var back = new SolidBrush(Colors.ButtonBack)) e.Graphics.FillRectangle(back, e.Bounds);
            using (var line = new Pen(Colors.Border)) e.Graphics.DrawLine(line, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            var textBounds = Rectangle.Inflate(e.Bounds, -Scaled(6), 0);
            TextRenderer.DrawText(e.Graphics, e.Header?.Text ?? "", BoldFont, textBounds, Colors.ButtonFore,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        private void ShowList(int index)
        {
            _history.Visible = index == 0;
            _approvals.Visible = index == 1;
            _tabs[index].Checked = true;
            _export.Visible = index == 0;
            _remove.Visible = index == 1;
            FitColumns(index == 0 ? _history : _approvals);
        }

        /// <summary>The id of the approval selected in the list (null when none); the button "Quitar aprobación" acts on it.</summary>
        public string? SelectedApprovalId => _selectedApproval >= 0 && _selectedApproval < _approvalData.Count ? _approvalData[_selectedApproval].Id : null;

        /// <summary>
        /// Replaces what the window shows. Entries come oldest first (as the service gives them); the newest is listed first.
        /// The selected approval (by id) stays selected if it is still there, and the lists keep their scroll position.
        /// </summary>
        public void SetData(IEnumerable<HistoryEntry> entries, IEnumerable<ApprovalView> approvals)
        {
            var keepApproval = SelectedApprovalId;
            var tops = new[] { TopIndex(_history), TopIndex(_approvals) };
            _entries = entries.ToList();
            _approvalData = approvals.ToList();
            Fill(_history, Enumerable.Reverse(_entries).Select(e => HistoryRows.EntryForList(e, T)).Select(r => (r.Cells, r.ToolTip)));
            Fill(_approvals, _approvalData.Select(a => (HistoryRows.Approval(a, T), (string?)null)));
            SelectApprovalIndex(-1);
            var a = keepApproval == null ? -1 : _approvalData.FindIndex(x => x.Id == keepApproval);
            if (a >= 0) { _approvals.Items[a].Selected = true; SelectApprovalIndex(a); }
            RestoreTop(_history, tops[0]);
            RestoreTop(_approvals, tops[1]);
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
            var widths = _widths[list];
            var texts = new int[widths.Length];
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach (var row in rows)
                {
                    for (var i = 0; i < widths.Length; i++)
                        if (widths[i] == 0) texts[i] = Math.Max(texts[i], TextRenderer.MeasureText(row.Cells[i], Font).Width);
                    list.Items.Add(new ListViewItem(row.Cells) { ToolTipText = row.ToolTip ?? "" });
                }
                _textWidths[list] = texts;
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

        private void SelectApprovalIndex(int index)
        {
            _selectedApproval = index;
            _remove.Enabled = index >= 0 && !_offline;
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
