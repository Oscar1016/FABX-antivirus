using System;
using System.Drawing;
using System.Media;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Fabx.Ui
{
    /// <summary>
    /// The big alert for a frozen group (diseno 5.6): always on top and active. A red line, which program was frozen, what it did and how to
    /// recognise it; then a bar with "Ver detalles" at the left and the two decisions at the right, the main one (closing it) last.
    /// </summary>
    public sealed class AlertWindow : ThemedForm
    {
        private readonly Button _block;
        private readonly Button? _allow;   // none when the group's subject is gone: only "Cerrar" is offered
        private readonly TextBox _details;
        private readonly LinkLabel _toggle;
        private readonly string _caption;
        private bool _announced;

        /// <summary>The sound of an alarm: the one the user's sound scheme has for a warning.</summary>
        internal Action Alarm { get; set; } = () => SystemSounds.Exclamation.Play();

        public AlertWindow(FreezeAlertView view, Texts texts, Theme? theme = null) : base(texts, theme)
        {
            _caption = Caption + " — " + view.Title;
            Text = _caption;
            AccessibleRole = AccessibleRole.Alert;
            AccessibleDescription = view.Spoken();
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            TopMost = true;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen;

            var column = NewColumn(new Padding(22, 18, 22, 18));
            column.Controls.Add(NewText(view.Title, Look.Heading, width: ContentWidth));
            if (view.Message.Length > 0) column.Controls.Add(Below(NewText(view.Message, width: ContentWidth), 4));
            if (view.Warning != null) column.Controls.Add(Below(NewText(view.Warning, Look.Strong, c => c.Danger, ContentWidth), 8));
            column.Controls.Add(Below(NewFacts(T.DetailsName, view.Facts), 12));

            _block = MakeButton(view.Block.Text, primary: true, uac: view.Block.NeedsUac);
            _block.Click += (_, _) => Choose(view.Block.Id);
            if (view.Allow is { } allow)
            {
                _allow = MakeButton(allow.Text, uac: allow.NeedsUac);
                _allow.Click += (_, _) => Choose(allow.Id);
            }
            _toggle = MakeLink(T.ViewDetails, ToggleDetails);

            _details = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Text = view.Details,
                Visible = false,
                Size = new Size(ContentWidth, 160),
                BorderStyle = BorderStyle.FixedSingle,
                Margin = new Padding(0, 14, 0, 0),
                AccessibleName = T.DetailsName,
            };
            Themed(() => { _details.BackColor = Colors.Back; _details.ForeColor = Colors.Fore; });
            ThemeScrollBars(_details);
            column.Controls.Add(_details);
            BuildDialog(column, c => c.Danger, _toggle, _allow, _block);
            // The first focus is on something harmless: a stray Enter or space must never close or approve a program.
            ActiveControl = _toggle;
        }

        private void ToggleDetails()
        {
            _details.Visible = !_details.Visible;
            _toggle.Text = _details.Visible ? T.HideDetails : T.ViewDetails;
            Fit();
        }

        /// <summary>While the service is away the caption says why (<paramref name="reason"/>); null is online again.</summary>
        public void SetOffline(string? reason) => Text = reason == null ? _caption : _caption + " — " + reason;

        /// <summary>
        /// An alert must be seen even when another window (an installer's) is in front: it comes to the front and, if Windows does not
        /// let it take the focus, its taskbar button flashes until the user looks at it. It sounds and is announced once.
        /// </summary>
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (!_announced)
            {
                _announced = true;
                Announce(AccessibleEvents.SystemAlert);
                Alarm();
            }
            if (!ActivateOnShow) return;   // tests and quiet windows
            try
            {
                Activate();
                FlashTaskbarButton(Handle);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { /* the window is going away */ }
        }

        private const uint FlashAll = 3;          // FLASHW_ALL: caption and taskbar button
        private const uint FlashTimerNoForeground = 12;   // FLASHW_TIMERNOFG: until the window is in the foreground

        [StructLayout(LayoutKind.Sequential)]
        private struct FlashInfo
        {
            public uint Size;
            public IntPtr Window;
            public uint Flags;
            public uint Count;
            public uint Timeout;
        }

        [DllImport("user32.dll")] private static extern bool FlashWindowEx(ref FlashInfo info);

        internal static void FlashTaskbarButton(IntPtr window)
        {
            var info = new FlashInfo { Size = (uint)Marshal.SizeOf(typeof(FlashInfo)), Window = window, Flags = FlashAll | FlashTimerNoForeground, Count = uint.MaxValue, Timeout = 0 };
            FlashWindowEx(ref info);
        }

        /// <summary>Esc closes the window without deciding: the program stays frozen and pending.</summary>
        protected override bool EscapeCloses => true;

        /// <summary>Blocks both buttons while the tray calls the service (the answer comes later), so one click is one request.</summary>
        public void SetBusy(bool busy)
        {
            _block.Enabled = !busy;
            if (_allow != null) _allow.Enabled = !busy;
        }
    }
}
