using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Fabx.Ui
{
    /// <summary>
    /// A list with columns, drawn in the window's colours: roomy rows apart by thin lines. Columns have the same three widths as
    /// <see cref="RowsPanel"/>, so the table fills the window and follows its size.
    /// </summary>
    internal sealed class RecordList : ListView
    {
        private readonly Look _look;
        private readonly int[] _widths;
        private readonly ImageList _rowHeight;   // the only way to say how tall the rows are
        // The widest text of each column. Measured when the rows are set, not from the list's own items: while Windows is still putting
        // them in the list (it is being created), asking for one gives null, and the list already changes size then.
        private int[] _textWidths;

        public RecordList(ThemedForm window, string name, int[] widths, params string[] columns)
        {
            _look = window.Look;
            _widths = widths;
            _textWidths = new int[widths.Length];
            DoubleBuffered = true;
            View = View.Details;
            FullRowSelect = true;
            HideSelection = false;
            MultiSelect = false;
            ShowItemToolTips = true;
            BorderStyle = BorderStyle.None;
            HeaderStyle = ColumnHeaderStyle.Nonclickable;
            OwnerDraw = true;
            AccessibleName = name;
            _rowHeight = new ImageList { ImageSize = new Size(1, Math.Min(256, _look.Text.Height + _look.Px(14))) };
            SmallImageList = _rowHeight;
            foreach (var column in columns) Columns.Add(column, _look.Px(120));
            window.Themed(() => { BackColor = _look.Theme.Back; ForeColor = _look.Theme.Fore; });
            window.ThemeScrollBars(this);
        }

        /// <summary>Replaces the rows; the list keeps its scroll position.</summary>
        public void SetRows(IReadOnlyList<HistoryRows.ListRow> rows)
        {
            var top = IsHandleCreated && TopItem != null ? TopItem.Index : 0;
            _textWidths = _widths.Select((width, i) => width != RowsPanel.Content || rows.Count == 0 ? 0 : rows.Max(row => Draw.Measure(row.Cells[i].Text, _look.Text).Width)).ToArray();
            BeginUpdate();
            try
            {
                Items.Clear();
                Items.AddRange(rows.Select(row => new ListViewItem(row.Cells.Select(c => c.Text).ToArray()) { ToolTipText = row.ToolTip ?? "", Tag = row }).ToArray());
            }
            finally { EndUpdate(); }
            FitColumns();
            if (top > 0) ScrollTo(top);
        }

        private void ScrollTo(int top)
        {
            if (Items.Count == 0) return;
            // Down to the end of the page and back to its first row: that row ends up at the top.
            EnsureVisible(Math.Min(Items.Count - 1, top + Math.Max(1, ClientSize.Height / _rowHeight.ImageSize.Height)));
            EnsureVisible(Math.Min(top, Items.Count - 1));
        }

        /// <summary>Fixed columns keep their width, those of the text are as wide as the widest one, and the "rest" column takes what is left.</summary>
        private void FitColumns()
        {
            if (Columns.Count < _widths.Length) return;
            var used = 0;
            var rest = -1;
            for (var i = 0; i < _widths.Length; i++)
            {
                if (_widths[i] == RowsPanel.Rest) { rest = i; continue; }
                var width = _widths[i] > 0 ? _look.Px(_widths[i]) : Math.Max(Draw.Measure(Columns[i].Text, _look.Small).Width, _textWidths[i]) + 2 * CellPadding;
                if (Columns[i].Width != width) Columns[i].Width = width;
                used += width;
            }
            if (rest < 0) return;
            var left = Math.Max(_look.Px(120), ClientSize.Width - used);
            if (Columns[rest].Width != left) Columns[rest].Width = left;
        }

        private int CellPadding => _look.Px(8);

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            FitColumns();
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
        {
            var theme = _look.Theme;
            using (var back = new SolidBrush(theme.Back)) e.Graphics.FillRectangle(back, e.Bounds);
            using (var line = new Pen(theme.Border)) e.Graphics.DrawLine(line, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            Draw.Line(e.Graphics, e.Header?.Text ?? "", _look.Small, Rectangle.Inflate(e.Bounds, -CellPadding, 0), theme.Muted);
        }

        protected override void OnDrawItem(DrawListViewItemEventArgs e) { }   // everything is in the cells

        protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
        {
            if (e.Item?.Tag is not HistoryRows.ListRow row || e.ColumnIndex >= row.Cells.Length) return;
            var theme = _look.Theme;
            var selected = e.Item.Selected;
            using (var back = new SolidBrush(selected ? theme.Selected : theme.Back)) e.Graphics.FillRectangle(back, e.Bounds);
            using (var line = new Pen(theme.Border)) e.Graphics.DrawLine(line, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            var cell = row.Cells[e.ColumnIndex];
            Draw.Line(e.Graphics, cell.Text, _look.Text, Rectangle.Inflate(e.Bounds, -CellPadding, 0), selected ? theme.SelectedFore : _look.Of(cell.Tone));
            // Where the keyboard is.
            if (e.ColumnIndex == 0 && Focused && e.Item.Focused)
                using (var bar = new SolidBrush(theme.IsHighContrast ? theme.Fore : theme.Accent))
                    e.Graphics.FillRectangle(bar, e.Bounds.Left, e.Bounds.Top, _look.Px(3), e.Bounds.Height);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) _rowHeight.Dispose();
        }
    }
}
