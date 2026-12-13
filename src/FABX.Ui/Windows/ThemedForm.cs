using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Fabx.Ui
{
    /// <summary>
    /// Base of every window: Segoe UI 9 pt, light or dark colours, rounded corners, DPI scaling. A window only shows its view and
    /// raises <see cref="Chosen"/> with the id of the button pressed (see <see cref="Actions"/>); it never talks to the service,
    /// so it never blocks on the pipe. Fonts and images are made once per window and disposed with it.
    /// </summary>
    /// <remarks>
    /// Sizes of controls are in logical pixels (AutoScaleMode.Dpi scales them); things WinForms does not scale (images, list column
    /// widths) are made in device units with <see cref="Control.LogicalToDeviceUnits(int)"/>.
    /// </remarks>
    public abstract class ThemedForm : Form
    {
        /// <summary>Caption of every window; the heading inside says what it is about.</summary>
        public const string Caption = "FABX";

        private readonly Font _regularFont;
        private readonly Font _boldFont;
        private readonly Font _headingFont;
        private readonly List<IDisposable> _owned = new();

        protected Texts T { get; }
        protected Theme Colors { get; }
        protected Font BoldFont => _boldFont;
        protected Font HeadingFont => _headingFont;

        /// <summary>Width of the text column, in logical pixels.</summary>
        protected virtual int ContentWidth => 380;

        public event Action<string>? Chosen;

        /// <summary>False: the window appears without taking the focus (tests and quiet notices).</summary>
        public bool ActivateOnShow { get; set; } = true;

        /// <summary>Esc closes the window (it decides nothing; what was pending stays pending).</summary>
        protected virtual bool EscapeCloses => false;

        protected ThemedForm(Texts texts, Theme? theme)
        {
            T = texts;
            Colors = theme ?? Theme.Detect();
            _regularFont = Theme.CreateFont();
            _boldFont = Theme.CreateFont(bold: true);
            _headingFont = new Font("Segoe UI Semibold", 12f, FontStyle.Regular, GraphicsUnit.Point);
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = _regularFont;
            BackColor = Colors.Back;
            ForeColor = Colors.Fore;
            ShowIcon = false;
        }

        protected void Choose(string id) => Chosen?.Invoke(id);

        protected override bool ShowWithoutActivation => !ActivateOnShow;

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Colors.StyleWindow(Handle);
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

        /// <summary>An icon drawn at <paramref name="logicalSize"/> (scaled by the screen's DPI); the form disposes the image.</summary>
        protected Bitmap IconImage(Icon source, int logicalSize)
        {
            var size = LogicalToDeviceUnits(logicalSize);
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

        /// <summary>The FABX shield (the tray icon), drawn at <paramref name="logicalSize"/>.</summary>
        protected Bitmap ShieldImage(int logicalSize)
        {
            var image = TrayIcons.DrawBitmap(TrayIconState.Normal, LogicalToDeviceUnits(logicalSize));
            _owned.Add(image);
            return image;
        }

        protected PictureBox MakePicture(Image image) => new()
        {
            Image = image,
            SizeMode = PictureBoxSizeMode.AutoSize,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 2, 8, 0),
        };

        protected Label AddLabel(Control parent, string text, bool bold = false, Color? color = null)
        {
            var label = new Label
            {
                Text = text,
                AutoSize = true,
                MaximumSize = new Size(ContentWidth, 0),
                Font = bold ? _boldFont : _regularFont,
                ForeColor = color ?? Colors.Fore,
                BackColor = Color.Transparent,
                Margin = new Padding(0, 0, 0, 4),
                UseMnemonic = false,
            };
            parent.Controls.Add(label);
            return label;
        }

        /// <summary>The window's heading: 12 pt semibold, with an optional glyph at its left.</summary>
        protected Label AddHeading(Control parent, string text, Image? glyph = null, Color? color = null)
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
            if (glyph != null) row.Controls.Add(MakePicture(glyph));
            var label = new Label
            {
                Text = text,
                AutoSize = true,
                MaximumSize = new Size(ContentWidth - (glyph != null ? 30 : 0), 0),
                Font = _headingFont,
                ForeColor = color ?? Colors.Fore,
                BackColor = Color.Transparent,
                Margin = new Padding(0),
                UseMnemonic = false,
            };
            row.Controls.Add(label);
            parent.Controls.Add(row);
            return label;
        }

        protected Button AddButton(Control parent, string text, string id, bool primary = false, bool uac = false)
        {
            var button = MakeButton(text, primary, uac);
            button.Click += (_, _) => Choose(id);
            parent.Controls.Add(button);
            return button;
        }

        /// <summary>A themed flat button. One that needs Windows' confirmation (UAC) shows the shield image at its left.</summary>
        protected Button MakeButton(string text, bool primary, bool uac = false)
        {
            primary &= !uac;   // an approval is never the eye-catching choice
            var button = new Button
            {
                Text = text,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlatStyle = FlatStyle.Flat,
                UseVisualStyleBackColor = false,
                BackColor = primary ? Colors.Accent : Colors.ButtonBack,
                ForeColor = primary ? Colors.AccentFore : Colors.Fore,
                Padding = new Padding(8, 3, 8, 3),
                Margin = new Padding(0, 4, 8, 4),
                UseMnemonic = false,
            };
            button.FlatAppearance.BorderColor = primary ? Colors.Accent : Colors.Border;
            if (uac)
            {
                button.Image = IconImage(SystemIcons.Shield, 16);
                button.ImageAlign = ContentAlignment.MiddleLeft;
                button.TextImageRelation = TextImageRelation.ImageBeforeText;
            }
            return button;
        }

        /// <summary>A text link (keyboard and mouse both raise <paramref name="onClick"/>).</summary>
        protected LinkLabel MakeLink(string text, Action onClick)
        {
            var link = new LinkLabel
            {
                Text = text,
                AutoSize = true,
                LinkColor = Colors.Accent,
                ActiveLinkColor = Colors.Accent,
                VisitedLinkColor = Colors.Accent,
                LinkBehavior = LinkBehavior.HoverUnderline,
                BackColor = Color.Transparent,
                Margin = new Padding(0, 6, 8, 6),
                UseMnemonic = false,
            };
            link.LinkClicked += (_, _) => onClick();
            return link;
        }

        protected FlowLayoutPanel NewColumn(Color? back = null, int padding = 16) => new()
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Padding = new Padding(padding),
            BackColor = back ?? Color.Transparent,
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
