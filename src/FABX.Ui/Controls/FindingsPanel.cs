using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Fabx.Ui
{
    /// <summary>
    /// A short list with marks that arrives after the window is open. Its height never changes, so the buttons below it do not move under the
    /// mouse: lines that do not fit are counted in the last one. Drawn in one piece; a screen reader gets it from the name of the control.
    /// </summary>
    internal sealed class FindingsPanel : Panel
    {
        private readonly Look _look;
        private readonly string _title;
        private readonly int _width;
        private int _room;
        private readonly Func<int, string> _more;
        private IReadOnlyList<string> _lines = Array.Empty<string>();
        private bool _waiting;

        /// <param name="width">Logical pixels.</param>
        /// <param name="room">How many lines of text it has room for.</param>
        /// <param name="more">What to say about the lines left out.</param>
        public FindingsPanel(Look look, string title, int width, int room, Func<int, string> more)
        {
            (_look, _title, _width, _room, _more) = (look, title, width, room, more);
            DoubleBuffered = true;
            BackColor = Color.Transparent;
            AutoSize = true;
            AccessibleRole = AccessibleRole.Grouping;
            AccessibleName = title;
        }

        /// <param name="waiting">It is not the list yet, only what is being done.</param>
        public void SetLines(IReadOnlyList<string> lines, bool waiting = false)
        {
            _lines = lines;
            _waiting = waiting;
            AccessibleName = _title + ": " + string.Join(" ", lines);
            Invalidate();
            AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
        }

        /// <summary>How many lines of text it has room for.</summary>
        public int Room
        {
            get => _room;
            set
            {
                if (_room == value) return;
                _room = value;
                Parent?.PerformLayout(this, nameof(PreferredSize));
                Invalidate();
            }
        }

        private int Gap => _look.Px(4);
        private int Indent => _look.Px(14);

        public override Size GetPreferredSize(Size proposedSize) => new(_look.Px(_width), _room * (_look.Text.Height + Gap));

        /// <summary>The lines there is room for, and whether they are all.</summary>
        internal IReadOnlyList<string> Shown()
        {
            var width = _look.Px(_width) - Indent;
            var heights = _lines.Select(line => Draw.Height(line, _look.Text, width) + Gap).ToList();
            var height = _room * (_look.Text.Height + Gap);
            if (heights.Sum() <= height) return _lines;
            height -= _look.Text.Height + Gap;   // for the line that counts the rest
            var fit = 0;
            while (fit < heights.Count && (height -= heights[fit]) >= 0) fit++;
            return _lines.Take(fit).Concat(new[] { _more(_lines.Count - fit) }).ToList();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var theme = _look.Theme;
            var color = _waiting ? theme.Muted : theme.Fore;
            var top = 0;
            Draw.Smooth(e.Graphics);
            var dot = _look.Px(4);
            foreach (var line in Shown())
            {
                var left = _waiting ? 0 : Indent;
                var height = Draw.Height(line, _look.Text, Width - left);
                if (!_waiting)
                    using (var brush = new SolidBrush(theme.Muted)) e.Graphics.FillEllipse(brush, _look.Px(2), top + (_look.Text.Height - dot) / 2 + 1, dot, dot);
                Draw.Wrapped(e.Graphics, line, _look.Text, new Rectangle(left, top, Width - left, height), color);
                top += height + Gap;
            }
        }
    }
}
