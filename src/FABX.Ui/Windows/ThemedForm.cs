using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Fabx.Ui
{
    /// <summary>
    /// Base of every window: Segoe UI, the theme's colours (kept up to date while Windows' settings change, unless a theme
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

        private readonly List<IDisposable> _owned = new();
        private readonly List<Font> _fonts = new();   // disposed last: the controls use them until the end
        private readonly List<Action> _themers = new();
        private readonly List<Button> _neverByEnter = new();
        private readonly bool _followsSystem;
        private Control? _body;

        protected internal Texts T { get; }
        protected internal Theme Colors { get; private set; }
        /// <summary>The theme, scale and fonts for what is drawn by hand.</summary>
        internal Look Look { get; }

        /// <summary>Windows' "text size" when the window was created (1 = 100 %).</summary>
        protected float TextScale { get; }

        /// <summary>Width of the text column, in logical pixels.</summary>
        protected virtual int ContentWidth => 460;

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
            Look = new Look(() => Colors, Scaled)
            {
                Small = NewFont(Theme.FontName, 9f),
                Text = NewFont(Theme.FontName, Theme.TextPoints),
                Strong = NewFont(Theme.StrongFontName, Theme.TextPoints),
                Heading = NewFont(Theme.StrongFontName, 13.5f),
                Title = NewFont(Theme.StrongFontName, 15f),
                Icons = NewIconFont(),
            };
            Font = Look.Text;
            Themed(() => { BackColor = Colors.Back; ForeColor = Colors.Fore; });
            ShowIcon = false;
        }

        private Font NewFont(string family, float points)
        {
            var font = new Font(family, points * TextScale, FontStyle.Regular, GraphicsUnit.Point);
            _fonts.Add(font);
            return font;
        }

        /// <summary>Windows 11's icon font, or Windows 10's (the same characters); null without either.</summary>
        private Font? NewIconFont()
        {
            foreach (var family in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
            {
                var font = NewFont(family, 12f);
                if (font.Name == family) return font;   // a family that is not there gives another font, without an error
            }
            return null;
        }

        /// <summary>A logical size in this window's pixels: the screen's DPI and the "text size" together.</summary>
        protected internal int Scaled(float logical) => (int)Math.Round(logical * DeviceDpi / 96f * TextScale);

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
        protected internal void Themed(Action apply)
        {
            apply();
            _themers.Add(apply);
        }

        /// <summary>Windows draws the scroll bars of this control: they follow the theme too.</summary>
        protected internal void ThemeScrollBars(Control control)
        {
            void Apply() { if (control.IsHandleCreated) Colors.StyleScrollBars(control.Handle); }
            control.HandleCreated += (_, _) => Apply();
            _themers.Add(Apply);
        }

        private void RefreshTheme()
        {
            var next = Theme.Detect();
            if (next == Colors && !next.IsHighContrast) return;
            Colors = next;
            foreach (var apply in _themers) apply();
            if (IsHandleCreated) StyleHandle();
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

        protected internal void Choose(string id) => Chosen?.Invoke(id);

        protected override bool ShowWithoutActivation => !ActivateOnShow;

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            StyleHandle();
        }

        private void StyleHandle()
        {
            Colors.StyleWindow(Handle);
            Colors.StyleScrollBars(Handle);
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
                foreach (var owned in _owned) owned.Dispose();
                _owned.Clear();
                foreach (var font in _fonts) font.Dispose();
                _fonts.Clear();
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
        private protected PictureBox MakeLogo(int logicalSize)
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

        /// <summary>A text of the window, <paramref name="width"/> logical pixels wide at most; 0 in a page of the main window, which places it.</summary>
        internal Label NewText(string text, Font? font = null, Func<Theme, Color>? color = null, int width = 0)
        {
            var label = new TextLabel(Look, width) { Font = font ?? Look.Text, Text = text };
            Themed(() => label.ForeColor = color?.Invoke(Colors) ?? Colors.Fore);
            return label;
        }

        /// <summary>
        /// A flat button. The primary one is filled with the accent colour. One that needs Windows' confirmation (UAC) shows the shield
        /// at its left, says so to screen readers, is never primary and is never pressed by Enter.
        /// </summary>
        internal Button MakeButton(string text, bool primary = false, bool uac = false, bool selectable = true)
        {
            primary &= !uac;   // an approval is never the eye-catching choice
            var button = new FlatButton(Look, selectable) { Text = text, Padding = new Padding(15, 6, 15, 6), Margin = new Padding(8, 0, 0, 0) };
            Themed(() =>
            {
                button.BackColor = primary ? Colors.Accent : Colors.ButtonBack;
                button.ForeColor = primary ? Colors.AccentFore : Colors.ButtonFore;
                button.FlatAppearance.BorderColor = primary ? Colors.Accent : Colors.ControlBorder;
            });
            if (uac)
            {
                button.Image = IconImage(SystemIcons.Shield, 16);
                button.AccessibleDescription = T.NeedsUacHint;
                NeverByEnter(button);
            }
            return button;
        }

        /// <summary>While focused: a 2 px ring in the text colour of what surrounds the control.</summary>
        private void ShowFocus(Control control)
        {
            control.GotFocus += (_, _) => control.Invalidate();
            control.LostFocus += (_, _) => control.Invalidate();
            control.Paint += (_, e) =>
            {
                if (!control.Focused) return;
                var width = Math.Max(2, Scaled(2));
                ControlPaint.DrawBorder(e.Graphics, control.ClientRectangle,
                    Colors.Fore, width, ButtonBorderStyle.Solid, Colors.Fore, width, ButtonBorderStyle.Solid,
                    Colors.Fore, width, ButtonBorderStyle.Solid, Colors.Fore, width, ButtonBorderStyle.Solid);
            };
        }

        /// <summary>A text link, always underlined (keyboard and mouse both raise <paramref name="onClick"/>).</summary>
        protected internal LinkLabel MakeLink(string text, Action onClick)
        {
            var link = new LinkLabel
            {
                Text = text,
                AutoSize = true,
                LinkBehavior = LinkBehavior.AlwaysUnderline,
                BackColor = Color.Transparent,
                Padding = new Padding(3),
                Margin = new Padding(0),
                UseMnemonic = false,
            };
            Themed(() => link.LinkColor = link.ActiveLinkColor = link.VisitedLinkColor = Colors.Link);
            ShowFocus(link);
            link.LinkClicked += (_, _) => onClick();
            return link;
        }

        /// <summary>What a dialog says, from top to bottom.</summary>
        internal FlowLayoutPanel NewColumn(Padding padding) => new()
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Margin = new Padding(0),
            Padding = padding,
            BackColor = Color.Transparent,
        };

        /// <summary>The control, this far (logical pixels) from what is above it.</summary>
        internal static T Below<T>(T control, int gap) where T : Control
        {
            control.Margin = new Padding(0, gap, 0, 0);
            return control;
        }

        /// <summary>A name and a value per row (path, signature, time...).</summary>
        internal RowsPanel NewFacts(string title, IReadOnlyList<Cell[]> facts)
        {
            var panel = new RowsPanel(Look, title, new[] { RowsPanel.Content, RowsPanel.Rest }, padding: 3, lines: false) { OwnWidth = ContentWidth, AutoSize = true, Margin = new Padding(0) };
            panel.SetRows(facts);
            return panel;
        }

        /// <summary>
        /// Builds a dialog: what it says and, below, a bar across the window with the buttons at the right and a link at the left.
        /// </summary>
        /// <param name="line">The colour of a thin line across the top; null: none.</param>
        protected void BuildDialog(Control content, Func<Theme, Color>? line, Control? left, params Button?[] buttons)
        {
            var body = new TableLayoutPanel
            {
                ColumnCount = 1,
                RowCount = 3,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = new Padding(0),
                Padding = new Padding(0),
                BackColor = Color.Transparent,
            };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, line == null ? 0 : 3));
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            if (line != null)
            {
                var strip = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0) };
                Themed(() => strip.BackColor = line(Colors));
                body.Controls.Add(strip, 0, 0);
            }
            body.Controls.Add(content, 0, 1);

            var bar = new TableLayoutPanel
            {
                ColumnCount = buttons.Length + 2,
                RowCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Margin = new Padding(0),
                Padding = new Padding(22, 12, 22, 12),
            };
            Themed(() => bar.BackColor = Colors.Side);
            bar.Paint += (_, e) =>
            {
                using var edge = new Pen(Colors.Border);
                e.Graphics.DrawLine(edge, 0, 0, bar.Width, 0);
            };
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            bar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            if (left != null) { left.Anchor = AnchorStyles.Left; bar.Controls.Add(left, 0, 0); }
            for (var i = 0; i < buttons.Length; i++)
            {
                bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                if (buttons[i] is not { } button) continue;
                button.Anchor = AnchorStyles.Right;
                bar.Controls.Add(button, i + 2, 0);
            }
            body.Controls.Add(bar, 0, 2);
            Controls.Add(body);
            EndBuild(body);
        }
    }
}
