using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Fabx.Ui
{
    /// <summary>
    /// Base of every window: Segoe UI 9 pt, light or dark colours, rounded corners, DPI scaling. A window only shows its view and
    /// raises <see cref="Chosen"/> with the id of the button pressed (see <see cref="Actions"/>); it never talks to the service,
    /// so it never blocks on the pipe. The two fonts are made once per window and disposed with it.
    /// </summary>
    public abstract class ThemedForm : Form
    {
        /// <summary>Width of the text column, in logical pixels (scaled with the screen's DPI).</summary>
        protected const int TextWidth = 380;

        private const int BcmSetShield = 0x160C;

        private readonly Font _regularFont;
        private readonly Font _boldFont;

        protected Texts T { get; }
        protected Theme Colors { get; }
        protected Font BoldFont => _boldFont;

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
            }
        }

        protected Label AddLabel(Control parent, string text, bool bold = false, Color? color = null)
        {
            var label = new Label
            {
                Text = text,
                AutoSize = true,
                MaximumSize = new Size(TextWidth, 0),
                Font = bold ? _boldFont : _regularFont,
                ForeColor = color ?? Colors.Fore,
                BackColor = Color.Transparent,
                Margin = new Padding(0, 0, 0, 4),
                UseMnemonic = false,
            };
            parent.Controls.Add(label);
            return label;
        }

        protected Button AddButton(Control parent, string text, string id, bool primary = false, bool uac = false)
        {
            var button = MakeButton(text, primary, uac);
            button.Click += (_, _) => Choose(id);
            parent.Controls.Add(button);
            return button;
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        /// <summary>
        /// A button. One that needs Windows' confirmation (UAC) wears the Windows shield; that needs the system look
        /// (<see cref="FlatStyle.System"/>), so it ignores the theme colours.
        /// </summary>
        protected Button MakeButton(string text, bool primary, bool uac = false)
        {
            var button = new Button
            {
                Text = text,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlatStyle = uac ? FlatStyle.System : FlatStyle.Flat,
                UseVisualStyleBackColor = false,
                Padding = new Padding(8, 3, 8, 3),
                Margin = new Padding(0, 4, 8, 4),
                UseMnemonic = false,
            };
            if (uac)
            {
                button.HandleCreated += (_, _) => SendMessage(button.Handle, BcmSetShield, IntPtr.Zero, new IntPtr(1));
            }
            else
            {
                button.BackColor = primary ? Colors.Accent : Colors.ButtonBack;
                button.ForeColor = primary ? Colors.AccentFore : Colors.Fore;
                button.FlatAppearance.BorderColor = primary ? Colors.Accent : Colors.Border;
            }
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
