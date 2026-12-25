using System;
using System.Drawing;
using System.Windows.Forms;

namespace Fabx.Ui
{
    /// <summary>
    /// A flat button with Windows 11's small rounded corners. Its colours are those of the control (<see cref="Control.BackColor"/>,
    /// <see cref="Control.ForeColor"/>, <see cref="FlatButtonAppearance.BorderColor"/>). The focus is a 2 px ring in the text colour, shown as everywhere in Windows: once the
    /// keyboard is used, or always if the user asked for it.
    /// </summary>
    internal sealed class FlatButton : Button
    {
        private readonly Look _look;
        private bool _over;
        private bool _down;

        /// <param name="selectable">False: it never takes the focus (a notice must not take it from what the user is doing).</param>
        public FlatButton(Look look, bool selectable = true)
        {
            _look = look;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            if (!selectable)
            {
                SetStyle(ControlStyles.Selectable, false);
                TabStop = false;
            }
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
            UseMnemonic = false;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
        }

        private int Border => FlatAppearance.BorderSize;
        private int ImageRoom => Image == null ? 0 : Image.Width + _look.Px(6);

        public override Size GetPreferredSize(Size proposedSize)
        {
            var text = Draw.Measure(Text, Font);
            return new Size(ImageRoom + text.Width + Padding.Horizontal + 2 * Border,
                Math.Max(Image?.Height ?? 0, text.Height) + Padding.Vertical + 2 * Border);
        }

        protected override void OnMouseEnter(EventArgs e) { _over = true; base.OnMouseEnter(e); Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { _over = _down = false; base.OnMouseLeave(e); Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { _down = e.Button == MouseButtons.Left; base.OnMouseDown(e); Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; base.OnMouseUp(e); if (!IsDisposed) Invalidate(); }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var theme = _look.Theme;
            var behind = Draw.Behind(this);
            g.Clear(behind);
            Draw.Smooth(g);
            var box = ClientRectangle;
            var radius = _look.Px(4);
            var back = Enabled ? BackColor : behind;
            if (Enabled && !theme.IsHighContrast && (_over || _down)) back = Draw.Blend(ForeColor, back, _down ? 0.16 : 0.08);
            using (var path = Draw.RoundRect(box, radius))
            using (var fill = new SolidBrush(back)) g.FillPath(fill, path);
            if (Border > 0) Draw.Outline(g, box, radius, Enabled ? FlatAppearance.BorderColor : theme.IsHighContrast ? theme.Disabled : theme.Border, Border);
            if (Focused && ShowFocusCues)
            {
                var ring = Math.Max(2, _look.Px(2));
                Draw.Outline(g, box, radius, theme.Fore, ring);
                // On a filled button, a line of its text's colour keeps the ring apart from the fill.
                if (BackColor != theme.ButtonBack) Draw.Outline(g, Rectangle.Inflate(box, -ring, -ring), radius - ring, ForeColor, Math.Max(1, ring / 2));
            }

            var text = Draw.Measure(Text, Font);
            var left = Math.Max(Border, (Width - ImageRoom - text.Width) / 2);
            if (Image != null) g.DrawImage(Image, new Rectangle(left, (Height - Image.Height) / 2, Image.Width, Image.Height));
            Draw.Line(g, Text, Font, new Rectangle(left + ImageRoom, 0, Width - left - ImageRoom, Height), Enabled ? ForeColor : theme.Disabled);
        }
    }

    /// <summary>
    /// A text that says how tall it is at a given width, and writes itself the way it was measured. In a dialog it has its own width and sizes
    /// itself; in a page of the main window, the page places it.
    /// </summary>
    internal sealed class TextLabel : Label
    {
        private readonly Look _look;
        private readonly int _width;

        /// <param name="width">The widest it may be, in logical pixels; 0: whoever places it says.</param>
        public TextLabel(Look look, int width)
        {
            _look = look;
            _width = width;
            SetStyle(ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            Margin = new Padding(0);
            UseMnemonic = false;
            AutoSize = width > 0;
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            var room = _width > 0 ? _look.Px(_width) : proposedSize.Width > 1 ? proposedSize.Width : int.MaxValue;
            return Text.Length == 0 ? new Size(0, Font.Height) : new Size(Math.Min(room, Draw.Measure(Text, Font).Width + 2), Draw.Height(Text, Font, room));
        }

        protected override void OnPaint(PaintEventArgs e) => Draw.Wrapped(e.Graphics, Text, Font, ClientRectangle, ForeColor);
    }

    /// <summary>A link with the same focus ring as the buttons.</summary>
    internal sealed class TextLink : LinkLabel
    {
        private readonly Look _look;

        public TextLink(Look look)
        {
            _look = look;
            LinkBehavior = LinkBehavior.AlwaysUnderline;
            BackColor = Color.Transparent;
            Padding = new Padding(3);
            Margin = new Padding(0);
            UseMnemonic = false;
            AutoSize = true;
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (!Focused || !ShowFocusCues) return;
            Draw.Smooth(e.Graphics);
            Draw.Outline(e.Graphics, ClientRectangle, 1, _look.Theme.Fore, Math.Max(2, _look.Px(2)));
        }
    }

    /// <summary>A page in the main window's menu: a radio button, so that screen readers and the arrow keys know it is one of several.</summary>
    internal sealed class MenuItemButton : RadioButton
    {
        private readonly Look _look;
        private readonly string _icon;
        private bool _over;

        /// <param name="icon">A character of <see cref="Look.Icons"/>.</param>
        public MenuItemButton(Look look, string text, string icon)
        {
            _look = look;
            _icon = icon;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Text = text;
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
            UseMnemonic = false;
            AutoSize = false;
        }

        private int IconRoom => _look.Icons == null ? 0 : _look.Px(16 + 11);

        public override Size GetPreferredSize(Size proposedSize) => new(
            _look.Px(15) + IconRoom + Draw.Measure(Text, _look.Strong).Width + _look.Px(12),
            Draw.Measure(Text, _look.Strong).Height + _look.Px(19));

        public void ApplyColours()
        {
            var theme = _look.Theme;
            BackColor = Checked ? theme.Selected : theme.Side;
            ForeColor = Checked ? theme.SelectedFore : theme.Fore;
            Invalidate();
        }

        protected override void OnCheckedChanged(EventArgs e) { ApplyColours(); base.OnCheckedChanged(e); }
        protected override void OnMouseEnter(EventArgs e) { _over = true; base.OnMouseEnter(e); Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { _over = false; base.OnMouseLeave(e); Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var theme = _look.Theme;
            g.Clear(_over && !Checked && !theme.IsHighContrast ? Draw.Blend(ForeColor, BackColor, 0.05) : BackColor);
            if (Checked && !theme.IsHighContrast)   // there, the whole row has the colour of what is selected
                using (var bar = new SolidBrush(theme.Accent))
                    g.FillRectangle(bar, 0, 0, _look.Px(3), Height);
            var left = _look.Px(15);
            if (_look.Icons != null)
                Draw.Line(g, _icon, _look.Icons, new Rectangle(left, 0, _look.Px(20), Height), ForeColor, TextFormatFlags.Left | TextFormatFlags.NoClipping);
            left += IconRoom;
            Draw.Line(g, Text, Checked ? _look.Strong : _look.Text, new Rectangle(left, 0, Width - left, Height), ForeColor);
            if (!Focused || !ShowFocusCues) return;
            Draw.Smooth(g);
            Draw.Outline(g, ClientRectangle, 1, theme.IsHighContrast ? ForeColor : theme.Fore, Math.Max(2, _look.Px(2)));
        }
    }

    /// <summary>A check box in the window's colours. It shows what it is told: pressing it only raises <c>Click</c>.</summary>
    internal sealed class FlatCheckBox : CheckBox
    {
        private readonly Look _look;

        public FlatCheckBox(Look look, string text)
        {
            _look = look;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Text = text;
            AutoCheck = false;
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
            UseMnemonic = false;
            AutoSize = false;
        }

        private int Box => _look.Px(18);
        /// <summary>The room at the left of the box for the focus ring.</summary>
        public int RingRoom => _look.Px(4);

        public override Size GetPreferredSize(Size proposedSize)
        {
            var text = Draw.Measure(Text, Font);
            return new Size(RingRoom + Box + _look.Px(10) + text.Width + _look.Px(6), Math.Max(Box, text.Height) + _look.Px(8));
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var theme = _look.Theme;
            g.Clear(Draw.Behind(this));
            Draw.Smooth(g);
            var box = new Rectangle(RingRoom, (Height - Box) / 2, Box, Box);
            var radius = _look.Px(3);
            if (Checked)
            {
                using (var path = Draw.RoundRect(box, radius))
                using (var fill = new SolidBrush(Enabled ? theme.Accent : theme.Disabled)) g.FillPath(fill, path);
                Draw.Check(g, box, Enabled ? theme.AccentFore : theme.Back, Math.Max(1.5f, Box * 0.11f));
            }
            else Draw.Outline(g, box, radius, Enabled ? theme.ControlBorder : theme.Disabled, Math.Max(1, _look.Px(1)));
            var left = box.Right + _look.Px(10);
            Draw.Line(g, Text, Font, new Rectangle(left, 0, Width - left, Height), Enabled ? ForeColor : theme.Disabled);
            if (Focused && ShowFocusCues) Draw.Outline(g, ClientRectangle, radius, theme.Fore, Math.Max(2, _look.Px(2)));
        }
    }
}
