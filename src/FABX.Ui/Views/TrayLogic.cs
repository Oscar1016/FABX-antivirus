using System.Linq;
using Fabx.Core.Engine;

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
        /// would escape the closing quote). Inner backslashes are fine: path-keyed notice ids have them. The tray and the helper share it.
        /// </summary>
        public static bool IsSafeId(string id) => id.Length > 0 && id[id.Length - 1] != '\\' && !id.Any(c => c == '"' || char.IsControl(c));

        /// <summary>
        /// The arguments for <c>FABX.Approve.exe</c>: the verb, the id as one quoted token and optionally <c>--folder</c>. Null when the
        /// id could not be one single safe token (see <see cref="IsSafeId"/>: empty, a quote, a trailing backslash or a control character).
        /// </summary>
        public static string? ApproveArguments(string verb, string id, bool folder)
        {
            if (!IsSafeId(id)) return null;
            return verb + " \"" + id + "\"" + (folder ? " --folder" : "");
        }
    }
}
