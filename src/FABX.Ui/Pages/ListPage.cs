using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace Fabx.Ui
{
    /// <summary>
    /// A page with a list that takes all the room: the heading (and what the list is for) above, one button below at the right, and at its
    /// left why it cannot be pressed when the service is away.
    /// </summary>
    internal sealed class ListPage : Panel
    {
        private readonly Look _look;
        private readonly Label _heading;
        private readonly Label? _intro;
        private readonly Label _empty;
        private readonly Label _note;
        private readonly Button _button;

        public RecordList List { get; }

        public ListPage(ThemedForm window, string heading, string? intro, string empty, RecordList list, Button button)
        {
            _look = window.Look;
            Dock = DockStyle.Fill;
            window.Themed(() => BackColor = window.Colors.Back);
            _heading = window.NewText(heading, _look.Title);
            _intro = intro == null ? null : window.NewText(intro, color: c => c.Muted);
            _empty = window.NewText(empty, color: c => c.Muted);
            _note = window.NewText("", color: c => c.Muted);
            List = list;
            _button = button;
            Controls.Add(_heading);
            if (_intro != null) Controls.Add(_intro);
            Controls.Add(_empty);
            Controls.Add(list);
            Controls.Add(_note);
            Controls.Add(button);
            SetRows(Array.Empty<HistoryRows.ListRow>());
        }

        public void SetRows(IReadOnlyList<HistoryRows.ListRow> rows)
        {
            List.SetRows(rows);
            List.Visible = rows.Count > 0;
            _empty.Visible = rows.Count == 0;
        }

        /// <summary>What to say next to the button; empty for nothing.</summary>
        public void SetNote(string text)
        {
            _note.Text = text;
            PerformLayout();
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            var around = StackPage.Around(_look);
            var width = Math.Max(1, Width - around.Horizontal);
            var top = around.Top;
            top += Place(_heading, around.Left, top, width) + _look.Px(4);
            if (_intro != null) top += Place(_intro, around.Left, top, width);
            top += _look.Px(12);
            var button = _button.PreferredSize;
            var buttonTop = Height - around.Bottom - button.Height;
            _button.Location = new Point(around.Left + width - button.Width, buttonTop);
            var noteWidth = Math.Max(1, width - button.Width - _look.Px(16));
            Place(_note, around.Left, buttonTop + (button.Height - StackPage.HeightAt(_note, noteWidth)) / 2, noteWidth);
            // The text of the first column starts where the heading does.
            List.SetBounds(around.Left - _look.Px(8), top, width + _look.Px(16), Math.Max(_look.Px(60), buttonTop - _look.Px(14) - top));
            Place(_empty, around.Left, top + _look.Px(4), width);
            base.OnLayout(levent);
        }

        private static int Place(Label label, int left, int top, int width)
        {
            var height = StackPage.HeightAt(label, width);
            label.SetBounds(left, top, width, height);
            return height;
        }
    }
}
