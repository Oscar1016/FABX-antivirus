using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace Fabx.Ui
{
    /// <summary>
    /// Base of every window: Segoe UI 9 pt, light or dark colours, rounded corners, DPI scaling. A window only shows its view and
    /// raises <see cref="Chosen"/> with the id of the button pressed (see <see cref="Actions"/>); it never talks to the service,
    /// so it never blocks on the pipe.
    /// </summary>
    public abstract class ThemedForm : Form
    {
        /// <summary>Width of the text column, in logical pixels (scaled with the screen's DPI).</summary>
        protected const int TextWidth = 380;

        protected Texts T { get; }
        protected Theme Colors { get; }

        public event Action<string>? Chosen;

        protected ThemedForm(Texts texts, Theme? theme)
        {
            T = texts;
            Colors = theme ?? Theme.Detect();
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = Theme.CreateFont();
            BackColor = Colors.Back;
            ForeColor = Colors.Fore;
            ShowIcon = false;
        }

        protected void Choose(string id) => Chosen?.Invoke(id);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Colors.StyleWindow(Handle);
        }

        protected Label AddLabel(Control parent, string text, bool bold = false, Color? color = null)
        {
            var label = new Label
            {
                Text = text,
                AutoSize = true,
                MaximumSize = new Size(TextWidth, 0),
                Font = bold ? Theme.CreateFont(bold: true) : Font,
                ForeColor = color ?? Colors.Fore,
                BackColor = Color.Transparent,
                Margin = new Padding(0, 0, 0, 4),
                UseMnemonic = false,
            };
            parent.Controls.Add(label);
            return label;
        }

        protected Button AddButton(Control parent, string text, string id, bool primary = false)
        {
            var button = MakeButton(text, primary);
            button.Click += (_, _) => Choose(id);
            parent.Controls.Add(button);
            return button;
        }

        protected Button MakeButton(string text, bool primary)
        {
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
            return button;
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
                MaximumSize = new Size(TextWidth, 0),
                Margin = new Padding(0, 6, 0, 0),
                BackColor = Color.Transparent,
            };
            if (buttons != null) foreach (var b in buttons) row.Controls.Add(b);
            return row;
        }
    }
}
