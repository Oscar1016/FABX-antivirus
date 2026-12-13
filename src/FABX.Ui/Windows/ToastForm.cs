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
        private readonly ToolTip _tip = new();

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
            column.Controls.Add(NewHeader());
            AddHeading(column, title);
            if (!string.IsNullOrEmpty(text)) AddLabel(column, text!);

            // One row of buttons where it fits; the advanced "whole folder" option is a link under them.
            var buttons = new List<Button>();
            ViewAction? folder = null;
            var first = true;
            foreach (var action in actions)
            {
                if (action.Id == Actions.AllowFolder) { folder = action; continue; }
                var id = action.Id;
                // The highlighted button is the first one that does not approve anything (never one that needs UAC).
                var primary = first && !action.NeedsUac;
                var button = MakeButton(action.Text, primary, uac: action.NeedsUac);
                button.Click += (_, _) => Choose(id);
                buttons.Add(button);
                if (primary) first = false;
            }
            if (buttons.Count > 0) column.Controls.Add(NewButtonRow(buttons));
            if (folder != null)
            {
                var id = folder.Id;
                column.Controls.Add(MakeLink(folder.Text, () => Choose(id)));
            }
            Controls.Add(column);
        }

        protected override int ContentWidth => 440;

        /// <summary>The small header: the FABX shield, "FABX" and a cross that closes the toast (no decision: the notice stays pending).</summary>
        private Control NewHeader()
        {
            var shield = MakePicture(ShieldImage(16));
            shield.Margin = new Padding(0, 0, 6, 0);
            var name = new Label { Text = Caption, AutoSize = true, Font = BoldFont, ForeColor = Colors.Muted, BackColor = Color.Transparent, Margin = new Padding(0), UseMnemonic = false };
            var cross = new Label
            {
                Text = "\u00D7",
                AutoSize = true,
                Font = HeadingFont,
                ForeColor = Colors.Muted,
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand,
                Margin = new Padding(0, -4, 0, 0),
                UseMnemonic = false,
            };
            cross.MouseEnter += (_, _) => cross.ForeColor = Colors.Fore;
            cross.MouseLeave += (_, _) => cross.ForeColor = Colors.Muted;
            cross.Click += (_, _) => Close();
            _tip.SetToolTip(cross, T.Close);

            var row = new TableLayoutPanel
            {
                ColumnCount = 3,
                RowCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(ContentWidth, 0),
                Margin = new Padding(0, 0, 0, 8),
                BackColor = Color.Transparent,
            };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            shield.Anchor = AnchorStyles.Left; name.Anchor = AnchorStyles.Left; cross.Anchor = AnchorStyles.Right;
            row.Controls.Add(shield, 0, 0);
            row.Controls.Add(name, 1, 0);
            row.Controls.Add(cross, 2, 0);
            return row;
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
            if (disposing) { _hideTimer?.Dispose(); _hideTimer = null; _tip.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
