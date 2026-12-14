using System;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Windows.Forms;
using Fabx.Core.Ipc;
using Fabx.Ui;

namespace Fabx.Approve
{
    /// <summary>
    /// The elevated helper. The tray starts it with an id; it shows WHAT is being approved in a window a program running without
    /// elevation cannot click (UIPI) and only then asks the service. It never skips the confirmation.
    /// </summary>
    internal static class Program
    {
        private static readonly TimeSpan ActionTimeout = TimeSpan.FromSeconds(60);

        [STAThread]
        private static int Main(string[] args)
        {
            // Before any control exists: an exception must reach the catch below, never WinForms' own unthemed dialog.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var texts = Texts.Current;
            var theme = Theme.Detect();
            try
            {
                if (!IsElevated())
                {
                    Show(texts.ApproveNotElevated, texts, theme);
                    return ConfirmFlow.Failed;
                }

                // Defence in depth: a .NET profiler named in the environment loads before Main and could approve for itself (diseno 5.1).
                if (HasProfilerVariables())
                {
                    Show(texts.ApproveUnsafeEnvironment, texts, theme);
                    return ConfirmFlow.Failed;
                }

                // One confirmation at a time: a second one (or one stacked over the first) is not shown.
                using var single = SingleInstance.Acquire(texts);
                if (!single.Acquired)
                {
                    Show(texts.ApproveAlreadyOpen, texts, theme);
                    return ConfirmFlow.Cancelled;
                }

                var folder = Path.GetDirectoryName(Path.GetFullPath(Application.ExecutablePath)) ?? AppDomain.CurrentDomain.BaseDirectory;
                var client = new FabxPipeClient(PipeNames.Main, TrayLogic.ServerImageIn(folder));
                var flow = new ConfirmFlow(
                    request => request.Op == Ops.Status ? client.Send(request) : client.Send(request, ActionTimeout),
                    view => Ask(view, texts, theme),
                    message => Show(message, texts, theme),
                    texts);
                return flow.Run(args);
            }
            catch (Exception e)
            {
                Trace.WriteLine("FABX approve: " + e);
                // Fails closed: nothing is sent, and the user is told in the helper's own window.
                try { Show(texts.ApproveFailed(e.Message), texts, theme); }
                catch (Exception shown) { Trace.WriteLine("FABX approve: " + shown); }
                return ConfirmFlow.Failed;
            }
        }

        /// <summary>COR_ENABLE_PROFILING, any COR_PROFILER* or COMPlus_* variable in this process's environment.</summary>
        internal static bool HasProfilerVariables()
        {
            foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
            {
                var name = (entry.Key as string) ?? "";
                if (name.Equals("COR_ENABLE_PROFILING", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("COR_PROFILER", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("COMPlus_", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static bool IsElevated()
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }

        /// <summary>The confirmation, modal: true only for the explicit "yes". Closing the window, Esc and Enter all cancel.</summary>
        private static bool Ask(ConfirmView view, Texts texts, Theme theme)
        {
            var accepted = false;
            using var window = new ConfirmWindow(view, texts, theme);
            window.Chosen += id =>
            {
                accepted = id == Actions.Yes;
                window.Close();
            };
            window.ShowDialog();
            return accepted;
        }

        private static void Show(string message, Texts texts, Theme theme)
        {
            using var window = new MessageWindow(message, texts, theme);
            window.ShowDialog();
        }
    }
}
