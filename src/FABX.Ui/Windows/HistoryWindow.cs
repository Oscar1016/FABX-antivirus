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
    /// History, approvals (removable) and programs without internet, in one window. It shows what it is given with
    /// <see cref="SetData"/>; removing an approval raises <c>Chosen("removeApproval:&lt;id&gt;")</c>. Exporting the history writes a CSV
    /// the user picks (the user name hidden); it touches no pipe.
    /// </summary>
    public sealed class HistoryWindow : ThemedForm
    {
        private readonly ListView _history;
        private readonly ListView _approvals;
        private readonly ListView _notices;
        private readonly Button[] _tabs;
        private readonly Button _remove;
        private readonly Button _export;
        private List<HistoryEntry> _entries = new();
        private List<ApprovalView> _approvalData = new();
        private int _selectedApproval = -1;

        public HistoryWindow(Texts texts, Theme? theme = null) : base(texts, theme)
        {
            Text = T.HistoryTitle;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(820, 480);
            MinimumSize = new Size(560, 320);

            _history = NewList(T.ColDate, T.ColWhat, T.ColProgram, T.ColResource);
            _approvals = NewList(T.ColKind, T.ColDetail, T.ColDate);
            _notices = NewList(T.ColProgram, T.ColKind, T.ColDate);
            _approvals.SelectedIndexChanged += (_, _) => SelectApprovalIndex(_approvals.SelectedIndices.Count > 0 ? _approvals.SelectedIndices[0] : -1);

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
            var closeButton = MakeButton(T.Close, primary: true);
            closeButton.Click += (_, _) => Close();
            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8), BackColor = Color.Transparent };
            bottom.Controls.Add(closeButton);
            bottom.Controls.Add(_export);
            bottom.Controls.Add(_remove);

            foreach (var list in lists) { list.Dock = DockStyle.Fill; Controls.Add(list); }
            Controls.Add(bottom);
            Controls.Add(top);
            ShowList(0);
        }

        private ListView NewList(params string[] columns)
        {
            var list = new ListView
            {
                View = View.Details,
                FullRowSelect = true,
                HideSelection = false,
                MultiSelect = false,
                BackColor = Colors.Surface,
                ForeColor = Colors.Fore,
                BorderStyle = BorderStyle.None,
                HeaderStyle = ColumnHeaderStyle.Nonclickable,
            };
            foreach (var c in columns) list.Columns.Add(c, 160);
            if (columns.Length == 4) { list.Columns[0].Width = 140; list.Columns[1].Width = 280; list.Columns[2].Width = 220; list.Columns[3].Width = 160; }
            return list;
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
        }

        /// <summary>Replaces what the window shows. Entries come oldest first (as the service gives them); the newest is listed first.</summary>
        public void SetData(IEnumerable<HistoryEntry> entries, IEnumerable<ApprovalView> approvals, IEnumerable<NetworkNoticeView> withoutInternet)
        {
            _entries = entries.ToList();
            _approvalData = approvals.ToList();
            Fill(_history, Enumerable.Reverse(_entries).Select(HistoryRows.Entry));
            Fill(_approvals, _approvalData.Select(a => HistoryRows.Approval(a, T)));
            Fill(_notices, withoutInternet.Select(n => HistoryRows.Notice(n, T)));
            SelectApprovalIndex(-1);
        }

        private static void Fill(ListView list, IEnumerable<string[]> rows)
        {
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach (var row in rows) list.Items.Add(new ListViewItem(row));
            }
            finally { list.EndUpdate(); }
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
            _remove.Enabled = index >= 0;
        }

        private void ExportHistory()
        {
            using var dialog = new SaveFileDialog { Filter = T.ExportFilter, FileName = "fabx-history.csv", DefaultExt = "csv", OverwritePrompt = true };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                var root = string.IsNullOrEmpty(profile) ? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) : Path.GetDirectoryName(profile.TrimEnd('\\')) ?? profile;
                HistoryExport.WriteFile(dialog.FileName, _entries, Environment.UserName, root, T);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, e.Message, T.HistoryTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
