using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Fabx.Ui
{
    /// <summary>
    /// A page of the main window whose parts go one under another, each as tall as it needs at this width. What does not fit scrolls. Sizes
    /// here are pixels, set when it is laid out: the window's own scaling has nothing to do.
    /// </summary>
    internal abstract class StackPage : Panel
    {
        private sealed class Part
        {
            public Control Control = null!;
            public int Gap;
            public bool Shown = true;   // not Control.Visible: that is false while the page is not shown
        }

        private readonly List<Part> _parts = new();
        private bool _arranging;

        protected ThemedForm Window { get; }
        protected Look Look => Window.Look;
        protected Texts T => Window.T;

        protected StackPage(ThemedForm window)
        {
            Window = window;
            Dock = DockStyle.Fill;
            AutoScroll = true;
            window.Themed(() => BackColor = window.Colors.Back);
            window.ThemeScrollBars(this);
        }

        /// <summary>The room around what a page says.</summary>
        internal static Padding Around(Look look) => new(look.Px(26), look.Px(22), look.Px(26), look.Px(20));

        /// <param name="gap">Logical pixels between it and what is above.</param>
        protected void Stack(Control control, int gap)
        {
            control.TabIndex = _parts.Count;
            _parts.Add(new Part { Control = control, Gap = gap });
            Controls.Add(control);
        }

        protected void ShowPart(Control control, bool show)
        {
            _parts.Single(p => p.Control == control).Shown = show;
            control.Visible = show;
        }

        internal static int HeightAt(Control control, int width) => control.GetPreferredSize(new Size(width, 0)).Height;

        private int Total(int width) => _parts.Where(p => p.Shown).Sum(p => Look.Px(p.Gap) + HeightAt(p.Control, width));

        protected override void OnLayout(LayoutEventArgs levent)
        {
            Arrange();
            base.OnLayout(levent);
        }

        private void Arrange()
        {
            if (_arranging || _parts.Count == 0 || Width <= 0 || Height <= 0) return;
            _arranging = true;
            try
            {
                var around = Around(Look);
                var width = Math.Max(1, Width - around.Horizontal);
                var total = Total(width) + around.Vertical;
                var scrolls = total > Height;
                if (scrolls)
                {
                    width = Math.Max(1, width - SystemInformation.VerticalScrollBarWidth);
                    total = Total(width) + around.Vertical;
                }
                var minimum = scrolls ? new Size(0, total) : Size.Empty;
                if (AutoScrollMinSize != minimum) AutoScrollMinSize = minimum;
                var top = around.Top + AutoScrollPosition.Y;
                foreach (var part in _parts.Where(p => p.Shown))
                {
                    top += Look.Px(part.Gap);
                    var height = HeightAt(part.Control, width);
                    // What is seen is in line with the rest: the room that a check box and a link keep for their focus ring sticks out.
                    var (left, own) = part.Control switch
                    {
                        FlatCheckBox box => (around.Left - box.RingRoom, Math.Min(width, box.GetPreferredSize(Size.Empty).Width)),
                        HeadingRow => (around.Left, width + Look.Px(6)),
                        _ => (around.Left, width),
                    };
                    part.Control.SetBounds(left, top, own, height);
                    top += height;
                }
            }
            finally { _arranging = false; }
        }
    }

    /// <summary>A heading with a link at the right end.</summary>
    internal sealed class HeadingRow : Panel
    {
        private readonly Look _look;
        private readonly Label _heading;
        private readonly LinkLabel _link;

        public HeadingRow(Look look, Label heading, LinkLabel link)
        {
            (_look, _heading, _link) = (look, heading, link);
            BackColor = Color.Transparent;
            Controls.Add(heading);
            Controls.Add(link);
        }

        private int HeadingWidth(int width) => Math.Max(1, width - _link.PreferredSize.Width - _look.Px(12));

        public override Size GetPreferredSize(Size proposedSize) =>
            new(proposedSize.Width, Math.Max(StackPage.HeightAt(_heading, HeadingWidth(proposedSize.Width)), _link.PreferredSize.Height));

        protected override void OnLayout(LayoutEventArgs levent)
        {
            var height = StackPage.HeightAt(_heading, HeadingWidth(Width));
            _heading.SetBounds(0, (Height - height) / 2, HeadingWidth(Width), height);
            _link.Location = new Point(Width - _link.PreferredSize.Width, (Height - _link.PreferredSize.Height) / 2);
            base.OnLayout(levent);
        }
    }
}
