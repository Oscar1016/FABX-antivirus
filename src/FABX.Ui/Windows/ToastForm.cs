using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace Fabx.Ui
{
    /// <summary>
    /// A notice at the bottom right of the primary screen's working area (or in a <see cref="ToastStack"/>). It does not take the
    /// focus (a keystroke meant for another window never lands on it) and hides itself after <see cref="AutoHideAfter"/>.
    /// </summary>
    public abstract class ToastForm : ThemedForm
    {
        private const int WsExToolWindow = 0x00000080;
        private const int WsExNoActivate = 0x08000000;
        internal const int ToastMargin = 16;

        private Timer? _hideTimer;

        public TimeSpan AutoHideAfter { get; set; } = TimeSpan.FromSeconds(20);

        /// <summary>A <see cref="ToastStack"/> places this toast; it does not go to the corner by itself.</summary>
        internal bool ManagedPlacement { get; set; }

        /// <summary>How many hide timers this toast ever made (showing it again reuses the one it has).</summary>
        internal int HideTimersCreated { get; private set; }

        protected ToastForm(Texts texts, Theme? theme, string title, string? text, IEnumerable<ViewAction> actions) : base(texts, theme)
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            BackColor = Colors.Border;
            Padding = new Padding(1);

            var column = NewColumn(Colors.Surface, padding: 12);
            AddLabel(column, title, bold: true);
            if (!string.IsNullOrEmpty(text)) AddLabel(column, text!);
            var buttons = new List<Button>();
            var first = true;
            foreach (var action in actions)
            {
                var id = action.Id;
                var button = MakeButton(action.Text, primary: first, uac: action.NeedsUac);
                button.Click += (_, _) => Choose(id);
                buttons.Add(button);
                first = false;
            }
            if (buttons.Count > 0) column.Controls.Add(NewButtonRow(buttons));
            Controls.Add(column);
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WsExNoActivate | WsExToolWindow;
                return cp;
            }
        }

        /// <summary>Where a toast of this size goes: the bottom right corner of the working area, with a margin.</summary>
        public static Point LocationFor(Rectangle workingArea, Size size, int margin = ToastMargin) =>
            new(workingArea.Right - size.Width - margin, workingArea.Bottom - size.Height - margin);

        private void Place()
        {
            if (ManagedPlacement) return;
            var area = Screen.PrimaryScreen?.WorkingArea ?? SystemInformation.WorkingArea;
            var size = Size.IsEmpty || Width < 10 ? GetPreferredSize(Size.Empty) : Size;
            Location = LocationFor(area, size, LogicalToDeviceUnits(ToastMargin));
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            Place();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Place();   // the real size is known now
            if (_hideTimer == null)
            {
                _hideTimer = new Timer();
                _hideTimer.Tick += (_, _) => { _hideTimer!.Stop(); Close(); };
                HideTimersCreated++;
            }
            _hideTimer.Stop();
            _hideTimer.Interval = Math.Max(1, (int)AutoHideAfter.TotalMilliseconds);
            _hideTimer.Start();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _hideTimer?.Dispose(); _hideTimer = null; }
            base.Dispose(disposing);
        }
    }
}
