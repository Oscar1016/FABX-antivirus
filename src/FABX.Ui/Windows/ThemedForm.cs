using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Fabx.Ui
{
    /// <summary>
    /// Base of every window: Segoe UI 9 pt, the theme's colours (kept up to date while Windows' settings change, unless a theme
    /// was given), rounded corners, scaling by DPI and "text size", never bigger than its screen. A window only shows its view and
    /// raises <see cref="Chosen"/> with the id of the button pressed (see <see cref="Actions"/>); it never talks to the service,
    /// so it never blocks on the pipe. Fonts and images are made once per window and disposed with it.
    /// </summary>
    /// <remarks>
    /// Sizes of controls are written in logical pixels and scaled once, all together, by <see cref="EndBuild"/>, which every window
    /// calls when its controls exist. What is made or measured outside the controls (images, painting, list columns, sizes set
    /// later) uses <see cref="Scaled"/>.
    /// </remarks>
    public abstract class ThemedForm : Form
    {
        /// <summary>The product name; the start of the caption of the windows that say what they are about.</summary>
        public const string Caption = "FABX";

        private const int WmSettingChange = 0x001A;
        private const int WmSysColorChange = 0x0015;

        private readonly Font _regularFont;
        private readonly Font _boldFont;
        private readonly Font _headingFont;
        private readonly List<IDisposable> _owned = new();
        private readonly List<Action> _themers = new();
        private readonly List<Button> _neverByEnter = new();
        private readonly bool _followsSystem;
        private Control? _body;

        protected Texts T { get; }
        protected Theme Colors { get; private set; }
        protected Font BoldFont => _boldFont;
        protected Font HeadingFont => _headingFont;

        /// <summary>Windows' "text size" when the window was created (1 = 100 %).</summary>
        protected float TextScale { get; }

        /// <summary>Width of the text column, in logical pixels.</summary>
        protected virtual int ContentWidth => 380;

        public event Action<string>? Chosen;

        /// <summary>What this window told screen readers, for the tests.</summary>
        internal List<AccessibleEvents> Announced { get; } = new();

        /// <summary>False: the window appears without taking the focus (tests and quiet notices).</summary>
        public bool ActivateOnShow { get; set; } = true;

        /// <summary>Esc closes the window (it decides nothing; what was pending stays pending).</summary>
        protected virtual bool EscapeCloses => false;

        protected ThemedForm(Texts texts, Theme? theme)
        {
            SuspendLayout();   // until EndBuild: the scaling must find every control
            T = texts;
            _followsSystem = theme == null;
            Colors = theme ?? Theme.Detect();
            TextScale = UiEnvironment.TextScale();
            _regularFont = Theme.CreateFont(textScale: TextScale);
            _boldFont = Theme.CreateFont(bold: true, TextScale);
            _headingFont = new Font("Segoe UI Semibold", 12f * TextScale, FontStyle.Regular, GraphicsUnit.Point);
            Font = _regularFont;
            Themed(() => { BackColor = Colors.Back; ForeColor = Colors.Fore; });
            ShowIcon = false;
        }

        /// <summary>A logical size in this window's pixels: the screen's DPI and the "text size" together.</summary>
        protected int Scaled(float logical) => (int)Math.Round(logical * DeviceDpi / 96f * TextScale);

        /// <summary>Scales the controls built so far, lays them out and sizes the window. <paramref name="body"/> is what a dialog wraps.</summary>
        protected void EndBuild(Control? body = null)
        {
            _body = body;
            AutoScaleDimensions = new SizeF(96f / TextScale, 96f / TextScale);
            AutoScaleMode = AutoScaleMode.Dpi;
            ResumeLayout(false);
            PerformLayout();
            Fit();
        }

        /// <summary>
        /// A dialog takes the size of its content, but never more than its screen has room for: what does not fit scrolls. One that is
        /// already on the screen stays on it.
        /// </summary>
        protected virtual void Fit()
        {
            if (_body == null) return;
            AutoScroll = false;   // back to the top, and no bars while measuring
            _body.Location = new Point(Padding.Left, Padding.Top);
            var content = _body.PreferredSize + Padding.Size;
            _body.Size = _body.PreferredSize;
            var area = UiEnvironment.WorkingArea(this);
            var room = area.Size - SizeFromClientSize(Size.Empty);
            var tall = content.Height > room.Height;
            var wide = content.Width > room.Width;
            // Size, not ClientSize: the latter adds room for the scroll bars on top.
            Size = SizeFromClientSize(Size.Empty) + new Size(
                Math.Min(content.Width + (tall ? SystemInformation.VerticalScrollBarWidth : 0), room.Width),
                Math.Min(content.Height + (wide ? SystemInformation.HorizontalScrollBarHeight : 0), room.Height));
            AutoScroll = true;
            KeepOnScreen();
        }

        /// <summary>
        /// Fits again once the window exists: WinForms then applies the client size a second time, adding room for scroll bars.
        /// </summary>
        protected override void OnLoad(EventArgs e)
        {
            Fit();
            base.OnLoad(e);   // centres the window, at its final size
        }

        protected void KeepOnScreen()
        {
            if (!Visible) return;
            var area = UiEnvironment.WorkingArea(this);
            if (!area.IntersectsWith(Bounds)) return;   // placed elsewhere on purpose
            Location = new Point(
                Math.Max(area.Left, Math.Min(Left, area.Right - Width)),
                Math.Max(area.Top, Math.Min(Top, area.Bottom - Height)));
        }

        /// <summary>Applies colours now and again whenever the theme changes.</summary>
        protected void Themed(Action apply)
        {
            apply();
            _themers.Add(apply);
        }

        private void RefreshTheme()
        {
            var next = Theme.Detect();
            if (next == Colors && !next.IsHighContrast) return;
            Colors = next;
            foreach (var apply in _themers) apply();
            if (IsHandleCreated) Colors.StyleWindow(Handle);
            Invalidate(true);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            // High contrast or light/dark switched while the window is open. Posted: .NET refreshes its system colours first.
            if ((m.Msg == WmSettingChange || m.Msg == WmSysColorChange) && _followsSystem && IsHandleCreated && !Disposing) BeginInvoke(new Action(RefreshTheme));
        }

        /// <summary>Tells screen readers something happened to this window.</summary>
        protected void Announce(AccessibleEvents what)
        {
            Announced.Add(what);
            AccessibilityNotifyClients(what, -1);
        }

        protected void Choose(string id) => Chosen?.Invoke(id);

        protected override bool ShowWithoutActivation => !ActivateOnShow;

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Colors.StyleWindow(Handle);
        }

        /// <summary>This button lets something through: Enter never presses it (Space and the mouse do).</summary>
        protected void NeverByEnter(Button button) => _neverByEnter.Add(button);

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if ((keyData & Keys.KeyCode) == Keys.Enter && _neverByEnter.Any(b => b.Focused)) return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override bool ProcessDialogKey(Keys keyData)
        {
            if (keyData == Keys.Escape && EscapeCloses)
            {
                Close();
                return true;
            }
            return base.ProcessDialogKey(keyData);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                _regularFont.Dispose();
                _boldFont.Dispose();
                _headingFont.Dispose();
                foreach (var owned in _owned) owned.Dispose();
                _owned.Clear();
            }
        }

        /// <summary>An icon drawn at <paramref name="logicalSize"/> (scaled); the form disposes the image.</summary>
        protected Bitmap IconImage(Icon source, int logicalSize)
        {
            var size = Scaled(logicalSize);
            var image = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var icon = new Icon(source, size, size))
            using (var original = icon.ToBitmap())
            using (var g = Graphics.FromImage(image))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(original, new Rectangle(0, 0, size, size));
            }
            _owned.Add(image);
            return image;
        }

        /// <summary>The FABX logo (the tray icon; in the system's colours in high contrast), drawn at <paramref name="logicalSize"/>.</summary>
        protected PictureBox MakeLogo(int logicalSize)
        {
            Bitmap Draw() => Colors.IsHighContrast
                ? TrayIcons.DrawLogo(Scaled(logicalSize), Colors.Fore, Colors.Back)
                : TrayIcons.DrawBitmap(TrayIconState.Normal, Scaled(logicalSize));

            var image = Draw();
            _owned.Add(image);
            var picture = MakePicture(image);
            _themers.Add(() =>
            {
                var old = (Bitmap)picture.Image;
                var next = Draw();
                _owned.Add(next);
                picture.Image = next;
                _owned.Remove(old);
                old.Dispose();
            });
            return picture;
        }

        protected PictureBox MakePicture(Image image) => new()
        {
            Image = image,
            SizeMode = PictureBoxSizeMode.AutoSize,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 2, 8, 0),
        };

        protected Label AddLabel(Control parent, string text, bool bold = false, Func<Theme, Color>? color = null)
        {
            var label = new Label
            {
                Text = text,
                AutoSize = true,
                MaximumSize = new Size(ContentWidth, 0),
                Font = bold ? _boldFont : _regularFont,
                BackColor = Color.Transparent,
                Margin = new Padding(0, 0, 0, 4),
                UseMnemonic = false,
            };
            Themed(() => label.ForeColor = color?.Invoke(Colors) ?? Colors.Fore);
            parent.Controls.Add(label);
            return label;
        }

        /// <summary>The window's heading: 12 pt semibold, with an optional glyph at its left.</summary>
        protected Label AddHeading(Control parent, string text, Control? glyph = null, Func<Theme, Color>? color = null)
        {
            var row = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0, 0, 0, 8),
                BackColor = Color.Transparent,
            };
            if (glyph != null) row.Controls.Add(glyph);
            var label = new Label
            {
                Text = text,
                AutoSize = true,
                MaximumSize = new Size(ContentWidth - (glyph != null ? 30 : 0), 0),
                Font = _headingFont,
                BackColor = Color.Transparent,
                Margin = new Padding(0),
                UseMnemonic = false,
            };
            Themed(() => label.ForeColor = color?.Invoke(Colors) ?? Colors.Fore);
            row.Controls.Add(label);
            parent.Controls.Add(row);
            return label;
        }

        /// <summary>
        /// A themed flat button. One that needs Windows' confirmation (UAC) shows the shield image at its left, says so to screen
        /// readers and is never pressed by Enter.
        /// </summary>
        protected Button MakeButton(string text, bool primary, bool uac = false, Button? own = null)
        {
            primary &= !uac;   // an approval is never the eye-catching choice
            var button = own ?? new Button();
            button.Text = text;
            button.AutoSize = true;
            button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            button.FlatStyle = FlatStyle.Flat;
            button.UseVisualStyleBackColor = false;
            button.Padding = new Padding(8, 3, 8, 3);
            button.Margin = new Padding(0, 4, 8, 4);
            button.UseMnemonic = false;
            Themed(() => Colour(button, primary ? Colors.Accent : Colors.ButtonBack, primary ? Colors.AccentFore : Colors.ButtonFore,
                primary ? Colors.Accent : Colors.ControlBorder));
            ShowFocus(button, () => Colors.Fore);
            button.Paint += (_, e) => DrawDisabledText(button, e.Graphics);
            if (uac)
            {
                button.Image = IconImage(SystemIcons.Shield, 16);
                button.ImageAlign = ContentAlignment.MiddleLeft;
                button.TextImageRelation = TextImageRelation.ImageBeforeText;
                button.AccessibleDescription = T.NeedsUacHint;
                NeverByEnter(button);
            }
            return button;
        }

        /// <summary>
        /// A disabled flat button writes its text in a shade of its background, which on a black high-contrast button cannot be seen:
        /// there, it is written again in the system's colour for disabled text.
        /// </summary>
        private void DrawDisabledText(Button button, Graphics g)
        {
            if (button.Enabled || !Colors.IsHighContrast) return;
            var area = button.ClientRectangle;
            area.Inflate(-Scaled(2), -Scaled(2));
            if (button.Image != null) { area.X += button.Image.Width; area.Width -= button.Image.Width; }
            using (var back = new SolidBrush(button.BackColor)) g.FillRectangle(back, area);
            TextRenderer.DrawText(g, button.Text, button.Font, area, Colors.Disabled,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }

        /// <summary>The colours of a flat button or a button-like tab. In high contrast, hovering does not invent a colour of its own.</summary>
        protected void Colour(ButtonBase button, Color back, Color fore, Color border)
        {
            button.BackColor = back;
            button.ForeColor = fore;
            button.FlatAppearance.BorderColor = border;
            var hover = Colors.IsHighContrast ? back : Color.Empty;
            button.FlatAppearance.MouseOverBackColor = hover;
            button.FlatAppearance.MouseDownBackColor = hover;
        }

        /// <summary>
        /// While focused: a 2 px ring in <paramref name="ring"/> (the text colour of what surrounds the control) and, on a button, a
        /// 1 px line of its own text colour inside it, so the ring also stands out on a filled button.
        /// </summary>
        protected void ShowFocus(Control control, Func<Color> ring)
        {
            control.GotFocus += (_, _) => control.Invalidate();
            control.LostFocus += (_, _) => control.Invalidate();
            control.Paint += (_, e) =>
            {
                if (!control.Focused) return;
                var width = Math.Max(2, Scaled(2));
                var bounds = control.ClientRectangle;
                Frame(e.Graphics, bounds, ring(), width);
                if (control is not ButtonBase) return;
                bounds.Inflate(-width, -width);
                Frame(e.Graphics, bounds, control.ForeColor, Math.Max(1, width / 2));
            };
        }

        private static void Frame(Graphics g, Rectangle r, Color color, int width) =>
            ControlPaint.DrawBorder(g, r,
                color, width, ButtonBorderStyle.Solid, color, width, ButtonBorderStyle.Solid,
                color, width, ButtonBorderStyle.Solid, color, width, ButtonBorderStyle.Solid);

        /// <summary>A text link, always underlined (keyboard and mouse both raise <paramref name="onClick"/>).</summary>
        protected LinkLabel MakeLink(string text, Action onClick)
        {
            var link = new LinkLabel
            {
                Text = text,
                AutoSize = true,
                LinkBehavior = LinkBehavior.AlwaysUnderline,
                BackColor = Color.Transparent,
                Padding = new Padding(3),
                Margin = new Padding(0, 3, 8, 3),
                UseMnemonic = false,
            };
            Themed(() => link.LinkColor = link.ActiveLinkColor = link.VisitedLinkColor = Colors.Link);
            ShowFocus(link, () => Colors.Fore);
            link.LinkClicked += (_, _) => onClick();
            return link;
        }

        protected FlowLayoutPanel NewColumn(int padding = 16) => new()
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Margin = new Padding(0),
            Padding = new Padding(padding),
            BackColor = Color.Transparent,
        };

        protected FlowLayoutPanel NewButtonRow(IEnumerable<Button>? buttons = null)
        {
            var row = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                MaximumSize = new Size(ContentWidth, 0),
                Margin = new Padding(0, 6, 0, 0),
                BackColor = Color.Transparent,
            };
            if (buttons != null) foreach (var b in buttons) row.Controls.Add(b);
            return row;
        }

        /// <summary>One row, as wide as the content: <paramref name="left"/> at the left, <paramref name="right"/> aligned to the right.</summary>
        protected TableLayoutPanel NewSplitRow(Control? left, Control right)
        {
            var row = new TableLayoutPanel
            {
                ColumnCount = 3,
                RowCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(ContentWidth, 0),
                Margin = new Padding(0, 6, 0, 0),
                BackColor = Color.Transparent,
            };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            if (left != null) { left.Anchor = AnchorStyles.Left; row.Controls.Add(left, 0, 0); }
            right.Anchor = AnchorStyles.Right;
            row.Controls.Add(right, 2, 0);
            return row;
        }
    }
}
