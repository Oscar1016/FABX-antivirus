using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Fabx.Ui
{
    /// <summary>
    /// A small table: rows of text, apart by thin lines or only by room. Every row is as tall as its text needs, so nothing is cut. It is drawn
    /// in one piece; a screen reader gets the rows from the name of the control.
    /// </summary>
    internal sealed class RowsPanel : Panel
    {
        /// <summary>The columns' width: a fixed number of logical pixels, what the text needs, or what is left.</summary>
        public const int Content = 0;
        public const int Rest = -1;

        private readonly Look _look;
        private readonly string _title;
        private readonly int[] _widths;
        private readonly int _padding;
        private readonly bool _lines;
        private IReadOnlyList<Cell[]> _rows = Array.Empty<Cell[]>();
        private string _empty = "";

        /// <param name="title">What the table is about, for screen readers.</param>
        /// <param name="padding">Logical pixels above and below the text of a row.</param>
        /// <param name="lines">Thin lines above every row and below the last one.</param>
        public RowsPanel(Look look, string title, int[] widths, int padding, bool lines)
        {
            _look = look;
            _title = title;
            _widths = widths;
            _padding = padding;
            _lines = lines;
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Color.Transparent;
            AccessibleRole = AccessibleRole.Grouping;
            AccessibleName = title;
        }

        /// <summary>The width of the table inside a dialog (logical pixels); 0: the one it is given.</summary>
        public int OwnWidth { get; init; }

        /// <param name="empty">What it says without rows.</param>
        public void SetRows(IReadOnlyList<Cell[]> rows, string empty = "")
        {
            _rows = rows;
            _empty = empty;
            AccessibleName = _title + ": " + (rows.Count == 0 ? empty : string.Join("; ", rows.Select(row => string.Join(", ", row.Select(c => c.Text).Where(text => text.Length > 0)))));
            Invalidate();
        }

        private Font FontOf(Cell cell) => cell.Tone == Tone.Strong ? _look.Strong : _look.Text;

        /// <summary>Left edge and width of each column in a table this wide.</summary>
        private (int Left, int Width)[] Columns(int width)
        {
            var gap = _look.Px(16);
            var sizes = new int[_widths.Length];
            var used = gap * (_widths.Length - 1);
            for (var i = 0; i < sizes.Length; i++)
            {
                if (_widths[i] == Rest) continue;
                var column = i;
                sizes[i] = _widths[i] > 0 ? _look.Px(_widths[i]) : _rows.Count == 0 ? 0 : _rows.Max(row => Draw.Measure(row[column].Text, FontOf(row[column])).Width) + 1;
                sizes[i] = Math.Min(sizes[i], width * 2 / 5);
                used += sizes[i];
            }
            var rest = Array.IndexOf(_widths, Rest);
            if (rest >= 0) sizes[rest] = Math.Max(_look.Px(40), width - used);
            var result = new (int, int)[sizes.Length];
            for (int i = 0, left = 0; i < sizes.Length; left += sizes[i] + gap, i++) result[i] = (left, sizes[i]);
            return result;
        }

        private int RowHeight(Cell[] row, (int Left, int Width)[] columns) =>
            row.Select((cell, i) => Draw.Height(cell.Text, FontOf(cell), columns[i].Width)).Max() + 2 * _look.Px(_padding) + (_lines ? 1 : 0);

        public override Size GetPreferredSize(Size proposedSize)
        {
            var width = OwnWidth > 0 ? _look.Px(OwnWidth) : proposedSize.Width > 1 && proposedSize.Width < int.MaxValue / 2 ? proposedSize.Width : Width;
            if (_rows.Count == 0) return new Size(width, _empty.Length == 0 ? 0 : Draw.Height(_empty, _look.Text, width) + 2 * _look.Px(_padding));
            var columns = Columns(width);
            return new Size(width, _rows.Sum(row => RowHeight(row, columns)) + (_lines ? 1 : 0));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            var theme = _look.Theme;
            var padding = _look.Px(_padding);
            if (_rows.Count == 0)
            {
                Draw.Wrapped(g, _empty, _look.Text, new Rectangle(0, padding, Width, Height - padding), theme.Muted);
                return;
            }
            var columns = Columns(Width);
            var top = 0;
            using var line = new Pen(theme.Border);
            foreach (var row in _rows)
            {
                if (_lines) g.DrawLine(line, 0, top, Width, top);
                var height = RowHeight(row, columns);
                for (var i = 0; i < row.Length; i++)
                {
                    // A last column of figures or words is aligned with the right edge.
                    var right = i > 0 && i == row.Length - 1 && _widths[i] == Content;
                    Draw.Wrapped(g, row[i].Text, FontOf(row[i]), new Rectangle(columns[i].Left, top + padding + (_lines ? 1 : 0), columns[i].Width, height), _look.Of(row[i].Tone), right);
                }
                top += height;
            }
            if (_lines) g.DrawLine(line, 0, top, Width, top);
        }
    }
}
