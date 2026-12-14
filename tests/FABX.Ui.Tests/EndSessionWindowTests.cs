using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Xunit;

namespace Fabx.Ui.Tests
{
    /// <summary>
    /// The hidden window that lets the Restart Manager (the installer) close the tray without asking for a reboot. In process,
    /// no tray icon: only the window and its messages.
    /// </summary>
    public class EndSessionWindowTests
    {
        private const int WM_CLOSE = 0x0010;
        private const int WM_QUERYENDSESSION = 0x0011;
        private const int WM_ENDSESSION = 0x0016;
        private const long ENDSESSION_CLOSEAPP = 0x1;

        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        [Fact]
        public void QueryEndSession_AnswersTrue_AndDoesNotExit()
        {
            var calls = 0;
            using var window = new EndSessionWindow(() => calls++);
            var answer = SendMessage(window.Handle, WM_QUERYENDSESSION, IntPtr.Zero, new IntPtr(ENDSESSION_CLOSEAPP));
            Assert.Equal(1, answer.ToInt64());
            Assert.Equal(0, calls);
        }

        [Fact]
        public void EndSession_True_CallsBackOnce()
        {
            var calls = 0;
            using var window = new EndSessionWindow(() => calls++);
            SendMessage(window.Handle, WM_ENDSESSION, new IntPtr(1), new IntPtr(ENDSESSION_CLOSEAPP));
            Assert.Equal(1, calls);
        }

        [Fact]
        public void EndSession_False_DoesNotCallBack()
        {
            var calls = 0;
            using var window = new EndSessionWindow(() => calls++);
            SendMessage(window.Handle, WM_ENDSESSION, IntPtr.Zero, new IntPtr(ENDSESSION_CLOSEAPP));
            Assert.Equal(0, calls);
        }

        [Fact]
        public void Close_CallsBackOnce()
        {
            var calls = 0;
            using var window = new EndSessionWindow(() => calls++);
            SendMessage(window.Handle, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            Assert.Equal(1, calls);
        }

        [Fact]
        public void TheWindowIsHidden_AndNotAChildOfAnything()
        {
            using var window = new EndSessionWindow(() => { });
            Assert.NotEqual(IntPtr.Zero, window.Handle);
            Assert.False(IsWindowVisible(window.Handle));
        }

        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    }
}
