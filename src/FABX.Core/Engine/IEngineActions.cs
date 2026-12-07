using System;
using System.Collections.Generic;
using System.Linq;
using Fabx.Core.Freezing;
using Fabx.Core.Identity;

namespace Fabx.Core.Engine
{
    /// <param name="Who">The process; null for FABX's own problems (broken configuration, damaged state...).</param>
    /// <param name="Resource">The decoy or guarded file involved, if any.</param>
    public sealed record EngineAlert(Verdict Verdict, string Reason, ProcessIdentity? Who, string? Resource, DateTime TimeUtc);

    /// <summary>What the engine does to the outside world. Tests replace it; implementations must not throw.</summary>
    public interface IEngineActions
    {
        /// <summary>Freezes the processes; true when the first one (the culprit) was frozen.</summary>
        bool Freeze(IReadOnlyList<int> pids);

        void QuarantineNetwork(ProcessIdentity who);

        /// <summary>Every decision except Ignore, and FABX's own problems.</summary>
        void Alert(EngineAlert alert);
    }

    /// <summary>Freezes with <see cref="ProcessFreezer"/> and writes everything to the history.</summary>
    public sealed class DefaultEngineActions : IEngineActions
    {
        private readonly History _history;

        public DefaultEngineActions(History history) => _history = history;

        public bool Freeze(IReadOnlyList<int> pids)
        {
            var results = pids.Select(ProcessFreezer.Suspend).ToList();
            return results.Count > 0 && results[0];
        }

        // The real firewall rules come in Plan 3; until then the decision is only recorded.
        public void QuarantineNetwork(ProcessIdentity who) =>
            Alert(new EngineAlert(Verdict.QuarantineNetwork, "cuarentena de red pendiente del Plan 3 (todavía no se bloquea)", who, null, DateTime.UtcNow));

        public void Alert(EngineAlert alert)
        {
            try { _history.Append(alert); }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { /* a full disk must not stop the protection */ }
        }
    }
}
