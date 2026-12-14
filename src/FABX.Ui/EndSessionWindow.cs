using System;
using System.Windows.Forms;

namespace Fabx.Ui
{
    /// <summary>
    /// A hidden top-level window whose only job is to answer the Restart Manager: the installer asks a program to close by sending
    /// <c>WM_QUERYENDSESSION</c> (with <c>ENDSESSION_CLOSEAPP</c>) and then <c>WM_ENDSESSION</c> (or <c>WM_CLOSE</c> to a window).
    /// A tray with only a <c>NotifyIcon</c> has no window that answers them, so the installer would ask for a reboot.
    /// </summary>
    public sealed class EndSessionWindow : NativeWindow, IDisposable
    {
        private const int WM_CLOSE = 0x0010;
        private const int WM_QUERYENDSESSION = 0x0011;
        private const int WM_ENDSESSION = 0x0016;

        private readonly Action _exit;

        /// <param name="exit">What ends the program; called on the window's thread.</param>
        public EndSessionWindow(Action exit)
        {
            _exit = exit ?? throw new ArgumentNullException(nameof(exit));
            // No parent (not a message-only window: those do not get the broadcast), never shown.
            CreateHandle(new CreateParams { Caption = "FABX", Style = 0 });   // WinForms' own class: superclassing a system class fails the second time in a process
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case WM_QUERYENDSESSION:
                    m.Result = new IntPtr(1);   // yes: nothing here needs to be saved
                    return;
                case WM_ENDSESSION:
                    if (m.WParam != IntPtr.Zero) _exit();
                    m.Result = IntPtr.Zero;
                    return;
                case WM_CLOSE:
                    _exit();
                    m.Result = IntPtr.Zero;
                    return;
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero) DestroyHandle();
        }
    }
}
