using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Fabx.Tray
{
    internal static class Program
    {
        /// <summary>Raised by a second start with <c>--open</c> (the Start-menu shortcut) to make the running tray show its main window.</summary>
        private const string OpenEventName = @"Local\FABX-Tray-Open";

        private const int AsfwAny = -1;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(int processId);

        [STAThread]
        private static int Main(string[] args)
        {
            var open = args.Any(a => string.Equals(a, "--open", StringComparison.OrdinalIgnoreCase));

            // One tray per Windows session: a second start leaves at once (after asking the first to open its window, if it was asked to).
            using var mutex = new Mutex(true, @"Local\FABX-Tray", out var first);
            if (!first)
            {
                if (open) SignalRunningTray();
                return 0;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // A recoverable error goes to the debug trace; the user never sees a crash dialog.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, e) => Trace.WriteLine("FABX tray: " + e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, e) => Trace.WriteLine("FABX tray: " + e.ExceptionObject);

            using var app = new TrayApp(openMain: open);
            // Best effort: if another program holds the name, the Start-menu shortcut just does not reach this tray.
            using var openRequested = TryCreateOpenEvent();
            var wait = openRequested == null ? null
                : ThreadPool.RegisterWaitForSingleObject(openRequested, (_, _) => app.RequestOpenMain(), null, Timeout.Infinite, executeOnlyOnce: false);
            try { Application.Run(app); }
            finally { wait?.Unregister(null); }
            return 0;
        }

        private static EventWaitHandle? TryCreateOpenEvent()
        {
            try { return new EventWaitHandle(false, EventResetMode.AutoReset, OpenEventName); }
            catch (Exception e) when (e is UnauthorizedAccessException || e is WaitHandleCannotBeOpenedException || e is System.IO.IOException)
            {
                Trace.WriteLine("FABX tray: the open event is not available: " + e.Message);
                return null;
            }
        }

        private static void SignalRunningTray()
        {
            try
            {
                using var handle = EventWaitHandle.OpenExisting(OpenEventName);
                // This process was started by the user (the shortcut), so it may hand the foreground on: the running tray's window comes to the front.
                AllowSetForegroundWindow(AsfwAny);
                handle.Set();
            }
            catch (Exception e) when (e is WaitHandleCannotBeOpenedException || e is UnauthorizedAccessException || e is System.IO.IOException)
            {
                // The running tray is still starting (or is an older one): nothing to ask.
            }
        }
    }
}
