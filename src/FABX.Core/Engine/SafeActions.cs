using System;
using System.Collections.Generic;
using System.Linq;
using Fabx.Core.Freezing;
using Fabx.Core.Identity;
using Fabx.Core.Quarantine;
using Fabx.Core.State;

namespace Fabx.Core.Engine
{
    /// <summary>
    /// The actions on the outside world, as the engine calls them: one that throws counts as one that did not work, and never takes the
    /// engine with it.
    /// </summary>
    internal sealed class SafeActions
    {
        private readonly IEngineActions _actions;

        public SafeActions(IEngineActions actions) => _actions = actions;

        private static T Try<T>(Func<T> action, T failed)
        {
            try { return action(); }
            catch (Exception e) when (e is not OutOfMemoryException) { return failed; }
        }

        public bool Freeze(int pid, DateTime startUtc) => Try(() => _actions.Freeze(new[] { new ProcessKey(pid, startUtc) }), false);
        public void Resume(int pid) => Try(() => _actions.Resume(pid), false);
        public bool ResumeFully(PendingFreeze p) => Try(() => _actions.ResumeFully(p.Pid, p.StartTimeUtc), false);
        public bool Kill(PendingFreeze p) => Kill(p.Pid, p.StartTimeUtc);
        public bool Kill(int pid, DateTime startUtc) => Try(() => _actions.Kill(pid, startUtc), false);
        /// <summary>None when it cannot be told: nothing proves they were woken.</summary>
        public IReadOnlyCollection<ProcessKey> RunningAgain(IReadOnlyList<ProcessKey> frozen) => Try(() => _actions.RunningAgain(frozen), Array.Empty<ProcessKey>());
        public FileQuarantineOutcome QuarantineFile(string path, string sha256) =>
            Try(() => _actions.QuarantineFile(path, sha256), new FileQuarantineOutcome(QuarantineFileResult.Failed));
        /// <returns>How many connections were cut.</returns>
        public int CutConnections(int pid) => Try(() => _actions.CutConnections(pid), 0);
        public NetworkQuarantineResult QuarantineNetwork(ProcessIdentity who) => Try(() => _actions.QuarantineNetwork(who), NetworkQuarantineResult.Failed);
        public bool Unblock(string path) => Try(() => _actions.Unblock(path), false);
        /// <summary>The paths with a firewall rule; null when the firewall could not be asked ("unknown", never "no rules").</summary>
        public List<string>? BlockedPaths() => Try(() => _actions.BlockedPaths()?.ToList(), null);
        public IReadOnlyList<EngineAlert> SelfCheck(IReadOnlyCollection<string> rulesThatStay) => Try(() => _actions.SelfCheck(rulesThatStay), Array.Empty<EngineAlert>());

        public void Alert(EngineAlert alert) => Try(() => { _actions.Alert(alert); return true; }, false);
    }
}
