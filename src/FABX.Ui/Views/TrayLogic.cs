using System;
using System.IO;
using System.Linq;
using Fabx.Core.Engine;
using Fabx.Core.Ipc;

namespace Fabx.Ui
{
    public enum StatusChange
    {
        /// <summary>Older than what is shown (same service, lower version): ignore it.</summary>
        Stale,
        /// <summary>The same version of the same service while already online (a long poll that ended by its cap): nothing to do.</summary>
        Unchanged,
        /// <summary>Something to process (a new version, another service instance, or the service is back).</summary>
        Changed,
    }

    /// <summary>Decisions of the tray that do not need windows.</summary>
    public static class TrayLogic
    {
        /// <summary>Alert windows open at once; the rest wait in the menu ("Avisos pendientes (n)").</summary>
        public const int MaxAlertWindows = 3;

        /// <summary>What Windows Installer answers when the user says no to it (ERROR_INSTALL_USEREXIT).</summary>
        public const int InstallCancelled = 1602;

        /// <summary>
        /// What installs a downloaded version over this one: Windows asks for permission, a small window shows the progress, and FABX is opened
        /// again at the end (FABX_OPEN, see Package.wxs) because this tray is closed half way.
        /// </summary>
        public static string InstallArguments(string msi) => $"/i \"{msi}\" /qb /norestart FABX_OPEN=1";

        /// <summary>How many more alert windows may open when <paramref name="open"/> are open.</summary>
        public static int AlertRoom(int open) => Math.Max(0, MaxAlertWindows - open);

        /// <summary>The waits between the tries of <see cref="SendWithRetry"/>: three tries over two seconds.</summary>
        public static readonly TimeSpan[] RetryDelays = { TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(1500) };

        /// <summary>
        /// Sends, and sends again after a short wait while the service says "demasiadas conexiones" (a click right after another
        /// connection of the same client; it clears in a moment). Any other answer is final, and an exception is the caller's.
        /// </summary>
        public static PipeResponse SendWithRetry(Func<PipeResponse> send, Action<TimeSpan>? sleep = null)
        {
            sleep ??= System.Threading.Thread.Sleep;
            var answer = send();
            foreach (var delay in RetryDelays)
            {
                if (answer.Ok || answer.Error != StatusLoop.TooManyConnections) return answer;
                sleep(delay);
                answer = send();
            }
            return answer;
        }

        /// <summary>
        /// The image path the tray and the helper expect the server to run from: <c>FABX.Service.exe</c> in the program's own folder, in the
        /// long form Windows reports (as the service compares its clients), so a folder reached through 8.3 names is not refused.
        /// </summary>
        public static string ServerImageIn(string folder) => Path.Combine(FolderAccess.LongPath(folder), "FABX.Service.exe");

        /// <summary>What an incoming status means for the one the tray shows; <paramref name="wasOnline"/> is false after an outage.</summary>
        public static StatusChange Classify(EngineStatus? shown, EngineStatus incoming, bool wasOnline)
        {
            if (shown == null || shown.EngineId != incoming.EngineId) return StatusChange.Changed;
            if (incoming.Version < shown.Version) return StatusChange.Stale;
            if (incoming.Version == shown.Version && wasOnline) return StatusChange.Unchanged;
            return StatusChange.Changed;
        }

        /// <summary>Whether the history lists need loading again for this change (new version or another service, not a plain reconnection).</summary>
        public static bool NeedsHistoryRefresh(EngineStatus? shown, EngineStatus incoming) =>
            shown == null || shown.EngineId != incoming.EngineId || incoming.Version != shown.Version;

        /// <summary>
        /// Whether an id can travel as one quoted argv token: not empty, no quote, no control character and no trailing backslash (it
        /// would escape the closing quote). Inner backslashes are fine. The tray and the helper share it.
        /// </summary>
        public static bool IsSafeId(string id) => id.Length > 0 && id[id.Length - 1] != '\\' && !id.Any(c => c == '"' || char.IsControl(c));

        /// <summary>What <c>FABX.Approve.exe</c> is asked to do: let a frozen group go on, or give a closed program its internet back.</summary>
        public const string ReleaseVerb = "release";
        public const string NetworkVerb = "network";

        /// <summary>
        /// The arguments for <c>FABX.Approve.exe</c>: the verb and the id as one quoted token. Null when the
        /// id could not be one single safe token (see <see cref="IsSafeId"/>: empty, a quote, a trailing backslash or a control character).
        /// </summary>
        public static string? ApproveArguments(string id, string verb = ReleaseVerb) => IsSafeId(id) ? verb + " \"" + id + "\"" : null;
    }
}
