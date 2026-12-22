using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace Fabx.Ui
{
    /// <summary>
    /// A notice at the bottom right of the primary screen's working area (or in a <see cref="ToastStack"/>). It does not take the
    /// focus (a keystroke meant for another window never lands on it). It hides itself after <see cref="AutoHideAfter"/>, but not
    /// while the mouse is over it; an error stays until it is closed.
    /// </summary>
    public abstract class ToastForm : ThemedForm
    {
        private const int WsExToolWindow = 0x00000080;
        private const int WsExNoActivate = 0x08000000;
        internal const int ToastMargin = 16;
        private static readonly TimeSpan MinimumOnScreen = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan AfterTheMouse = TimeSpan.FromSeconds(5);

        private Timer? _hideTimer;
        private readonly ToolTip _tip = new();
        private bool _announced;

        /// <summary><see cref="Timeout.InfiniteTimeSpan"/>: only the user closes it.</summary>
        public TimeSpan AutoHideAfter { get; set; }

        /// <summary>A <see cref="ToastStack"/> places this toast; it does not go to the corner by itself.</summary>
        internal bool ManagedPlacement { get; set; }

        /// <summary>How many hide timers this toast ever made (showing it again reuses the one it has).</summary>
        internal int HideTimersCreated { get; private set; }

        internal Func<Point> CursorPosition { get; set; } = () => Cursor.Position;

        protected ToastForm(Texts texts, Theme? theme, string title, string? text, ViewAction? action, bool isError) : base(texts, theme)
        {
            Text = Caption + " — " + title;
            AccessibleRole = AccessibleRole.Alert;
            AccessibleDescription = text;
            AutoHideAfter = isError ? Timeout.InfiniteTimeSpan : ReadingTime();
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Themed(() => BackColor = Colors.Border);
            Padding = new Padding(1);

            var column = NewColumn(padding: 12);
            Themed(() => column.BackColor = Colors.Surface);
            column.Controls.Add(NewHeader());
            AddHeading(column, title);
            if (!string.IsNullOrEmpty(text)) AddLabel(column, text!);

            if (action != null)
            {
                var button = MakeButton(action.Text, primary: !action.NeedsUac, uac: action.NeedsUac, own: new QuietButton());
                button.Click += (_, _) => Choose(action.Id);
                column.Controls.Add(NewButtonRow(new[] { button }));
            }
            Controls.Add(column);
            EndBuild(column);
        }

        protected override int ContentWidth => 440;

        /// <summary>At least 20 s, or Windows' own "show notifications for" time when that is longer.</summary>
        private static TimeSpan ReadingTime()
        {
            var system = TimeSpan.FromSeconds(Math.Min(UiEnvironment.MessageDurationSeconds() ?? 0, 24 * 60 * 60));
            return system > MinimumOnScreen ? system : MinimumOnScreen;
        }

        /// <summary>The small header: the FABX shield, "FABX" and a cross that closes the toast (no decision: the notice stays pending).</summary>
        private Control NewHeader()
        {
            var shield = MakeLogo(16);
            shield.Margin = new Padding(0, 0, 6, 0);
            var name = new Label { Text = Caption, AutoSize = true, Font = BoldFont, BackColor = Color.Transparent, Margin = new Padding(0), UseMnemonic = false };
            var cross = new QuietButton
            {
                Text = "\u00D7",
                AccessibleName = T.Close,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlatStyle = FlatStyle.Flat,
                UseVisualStyleBackColor = false,
                Font = HeadingFont,
                Cursor = Cursors.Hand,
                Margin = new Padding(0, -4, 0, 0),
                Padding = new Padding(0),
                UseMnemonic = false,
            };
            cross.FlatAppearance.BorderSize = 0;
            Themed(() =>
            {
                name.ForeColor = Colors.Muted;
                Colour(cross, Colors.Surface, Colors.Muted, Colors.Surface);
            });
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

        /// <summary>
        /// Never focused: neither showing the toast nor pressing the button takes the focus from what the user is doing. Screen
        /// readers can still press it.
        /// </summary>
        private sealed class QuietButton : Button
        {
            public QuietButton()
            {
                SetStyle(ControlStyles.Selectable, false);
                TabStop = false;
            }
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
            Location = LocationFor(UiEnvironment.WorkingArea(this), Size, Scaled(ToastMargin));
        }

        internal int Spacing(int logical) => Scaled(logical);

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            Place();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Place();
            if (!_announced)
            {
                _announced = true;
                Announce(AccessibleEvents.SystemAlert);
            }
            if (AutoHideAfter == Timeout.InfiniteTimeSpan) return;
            if (_hideTimer == null)
            {
                _hideTimer = new Timer();
                _hideTimer.Tick += (_, _) => HideTimerElapsed();
                HideTimersCreated++;
            }
            StartHideTimer(AutoHideAfter);
        }

        private void StartHideTimer(TimeSpan after)
        {
            if (_hideTimer == null) return;
            _hideTimer.Stop();
            _hideTimer.Interval = Math.Max(1, (int)after.TotalMilliseconds);
            _hideTimer.Start();
        }

        /// <summary>The time is up: the toast closes, unless the mouse is over it (someone is reading it).</summary>
        internal void HideTimerElapsed()
        {
            if (Bounds.Contains(CursorPosition())) { StartHideTimer(AfterTheMouse); return; }
            _hideTimer?.Stop();
            Close();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _hideTimer?.Dispose(); _hideTimer = null; _tip.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
