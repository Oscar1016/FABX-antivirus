using System;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;

namespace Fabx.Tray
{
    internal static class Program
    {
        [STAThread]
        private static int Main()
        {
            // One tray per Windows session: a second start leaves at once.
            using var mutex = new Mutex(true, @"Local\FABX-Tray", out var first);
            if (!first) return 0;

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // A recoverable error goes to the debug trace; the user never sees a crash dialog.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, e) => Trace.WriteLine("FABX tray: " + e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, e) => Trace.WriteLine("FABX tray: " + e.ExceptionObject);

            using var app = new TrayApp();
            Application.Run(app);
            return 0;
        }
    }
}
