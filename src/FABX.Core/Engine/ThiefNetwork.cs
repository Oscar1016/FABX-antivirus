using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Fabx.Core.Identity;
using Fabx.Core.Localization;
using Fabx.Core.Rules;
using Fabx.Core.State;
using static Fabx.Core.Engine.EngineText;

namespace Fabx.Core.Engine
{
    /// <summary>
    /// A caught thief loses its internet while its group is frozen (a firewall rule for its own program, or only its open connections), and gets it
    /// back when the group ends. The rule of one that somebody woke, and whose file is still there, is kept.
    /// </summary>
    internal sealed class ThiefNetwork : EnginePart
    {
        /// <summary>Firewall rule of a group that ended and whose removal failed: the self-check retries it (see <see cref="FabxState.PendingUnblocks"/>).</summary>
        internal const string FreezeApprovalId = "freeze";
        /// <summary>The "approval" id of a firewall rule that the migration could not remove yet: the self-check retries it.</summary>
        internal const string MigrationApprovalId = "migration";
        // Lock order: _netGate, then _gate. Never taken while holding _gate. Serializes making and removing a program's firewall rule.
        private readonly object _netGate = new();
        // Under _selfCheckGate. The size and write time of each kept file when it was last hashed: a padded 1 GB thief is not read again every few minutes.
        private readonly Dictionary<string, (long Length, DateTime LastWriteUtc)> _keptSeen = new(StringComparer.OrdinalIgnoreCase);

        public ThiefNetwork(EngineCore core) : base(core) { }
        internal bool CanCutNetwork(ProcessIdentity who) => who.ImagePath.Length > 0 && who.Pid > 4 && !_core.IsNeverFreezeImage(who.ImagePath);

        /// <summary>
        /// A firewall rule is per program path: for a program the whole PC shares it would cut every copy (all of Chrome when a browser
        /// was driven, all of PowerShell when a script was the thief). Only the thief's own program, in a folder the user can write to,
        /// gets a rule; any other loses the connections of its frozen process only.
        /// </summary>
        private bool BlocksByPath(ProcessIdentity who) =>
            PathRules.IsUserWritable(who.ImagePath) && !ProcessRules.IsBrowser(_config, who) && !ProcessRules.IsScriptHost(_config, who);

        private void SafeCutConnections(ProcessIdentity who)
        {
            var cut = _act.CutConnections(who.Pid);
            if (cut > 0) SafeAlert(new EngineAlert(Verdict.LogOnly, Reasons.ConnectionsCut.With(cut, ExeNameOf(who.ImagePath)), who, null, DateTime.UtcNow));
        }

        /// <summary>
        /// Cuts the internet of the culprit (and the launcher) of a group that was just frozen: a firewall rule for its image plus
        /// its open connections. This is not precaution: somebody can wake a frozen thief, and one that opened a socket before touching
        /// the secret could still send. Never under <c>_gate</c> (it calls the firewall).
        /// </summary>
        internal void CutNetwork(IReadOnlyList<ProcessIdentity> targets)
        {
            foreach (var who in targets)
            {
                if (!BlocksByPath(who))
                {
                    SafeCutConnections(who);
                    continue;
                }
                var name = ExeNameOf(who.ImagePath);
                NetworkQuarantineResult result;
                string? stale = null;
                lock (_netGate)
                {
                    result = _act.QuarantineNetwork(who);
                    if (result is NetworkQuarantineResult.Blocked or NetworkQuarantineResult.NotEnforcing)
                    {
                        lock (_gate)
                        {
                            var members = _state.Pending.Where(m => m.Pid == who.Pid && m.StartTimeUtc == who.StartTimeUtc && m.Role != MemberRole.Child).ToList();
                            foreach (var m in members) m.NetworkBlocked = true;
                            if (members.Count > 0) Save();
                            // The group was decided while the rule was being made: nobody will remove it later.
                            else if (!HeldRulePathsLocked().Contains(who.ImagePath)) stale = who.ImagePath;
                        }
                        if (stale is not null) _act.Unblock(stale);
                    }
                }
                switch (result)
                {
                    case NetworkQuarantineResult.Blocked:
                        if (stale is null) SafeAlert(new EngineAlert(Verdict.LogOnly, Reasons.NetworkCut.With(name), who, null, DateTime.UtcNow));
                        break;
                    case NetworkQuarantineResult.NotEnforcing:
                        if (stale is null)
                            SafeAlert(new EngineAlert(Verdict.LogOnly, Reasons.NetworkCutNotEnforced.With(name), who, null, DateTime.UtcNow));
                        break;
                    case NetworkQuarantineResult.Failed:
                        SafeAlert(new EngineAlert(Verdict.LogOnly, Reasons.NetworkCutFailed.With(name), who, null, DateTime.UtcNow));
                        break;
                }
            }
            Flush();
        }

        /// <summary>
        /// Gives the internet back to programs whose group ended (never under <c>_gate</c>). A rule that cannot be removed now goes to
        /// <see cref="FabxState.PendingUnblocks"/>, and the self-check retries it.
        /// </summary>
        internal void ReleaseNetwork(IReadOnlyCollection<string> paths)
        {
            if (paths.Count == 0) return;
            List<string> left;
            lock (_netGate)
            {
                // Taken again under the net lock: a group that froze the same program meanwhile needs its rule.
                lock (_gate)
                {
                    var held = HeldRulePathsLocked();
                    paths = paths.Where(p => !held.Contains(p)).ToList();
                }
                foreach (var path in paths) _act.Unblock(path);
                var stillBlocked = _act.BlockedPaths();
                // Unknown is not empty: when the firewall cannot be asked, nothing is called removed.
                left = paths.Where(p => stillBlocked is null || stillBlocked.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList();
            }
            if (paths.Count == 0) return;
            lock (_gate)
            {
                foreach (var path in left)
                    if (!_state.PendingUnblocks.Any(u => SamePath(u.Path, path))) _state.PendingUnblocks.Add(new PendingUnblock { ApprovalId = FreezeApprovalId, Path = path });
                if (left.Count > 0) Save();
            }
            Flush();
            foreach (var path in paths)
                SafeAlert(new EngineAlert(Verdict.LogOnly,
                    (left.Contains(path, StringComparer.OrdinalIgnoreCase) ? Reasons.NetworkRuleLeft : Reasons.NetworkBack).With(ExeNameOf(path)),
                    null, null, DateTime.UtcNow));
        }

        /// <summary>Under <c>_gate</c>: the program paths whose firewall rule must stay: a pending member asked for it, or it is a kept one.</summary>
        internal HashSet<string> HeldRulePathsLocked() =>
            new(_state.Pending.Where(p => p.NetworkBlocked && p.ImagePath.Length > 0).Select(p => p.ImagePath).Concat(_state.KeptBlocks.Select(k => k.Path)),
                StringComparer.OrdinalIgnoreCase);

        /// <summary>Under <c>_gate</c>: the rules of the removed members that nothing else needs (a path two groups share goes when both end; a kept one stays).</summary>
        internal List<string> ReleasablePathsLocked(IEnumerable<PendingFreeze> removed)
        {
            var held = HeldRulePathsLocked();
            return removed.Where(m => m.NetworkBlocked && m.ImagePath.Length > 0).Select(m => m.ImagePath)
                .Distinct(StringComparer.OrdinalIgnoreCase).Where(path => !held.Contains(path)).ToList();
        }

        /// <summary>
        /// The self-check's retry of the firewall rules that could not be removed (<see cref="FabxState.PendingUnblocks"/>), and nothing
        /// else. A rule asked for by an approval that is gone (state from 0.2.x) stays and leaves the list; a path that is done leaves it too.
        /// </summary>
        private void RetryPendingUnblocks()
        {
            List<PendingUnblock> work;
            lock (_gate) work = _state.PendingUnblocks.ToList();
            if (work.Count == 0) return;
            var attempted = new List<PendingUnblock>();
            var dropped = new List<PendingUnblock>();
            foreach (var item in work)
            {
                bool attempt;
                lock (_gate)
                {
                    // A group that is still frozen needs its rule (when it ends it asks for the removal again), and a kept one stays.
                    if (HeldRulePathsLocked().Contains(item.Path)) { _state.PendingUnblocks.Remove(item); continue; }
                    attempt = item.ApprovalId is MigrationApprovalId or FreezeApprovalId || _state.Approvals.Any(a => a.Id == item.ApprovalId);
                    if (!attempt) { _state.PendingUnblocks.Remove(item); dropped.Add(item); }   // kept blocked
                }
                if (!attempt) continue;
                _act.Unblock(item.Path);
                attempted.Add(item);
            }
            foreach (var item in dropped)
                SafeAlert(new EngineAlert(Verdict.LogOnly, Reasons.SelfCheckRuleStays.With(Path.GetFileName(item.Path)), null, null, DateTime.UtcNow));
            // The firewall is asked once for the whole pass. If it cannot be asked the result is unknown: every entry stays for the next check.
            if (attempted.Count > 0 && _act.BlockedPaths() is { } stillBlocked)
            {
                foreach (var item in attempted.Where(i => !stillBlocked.Contains(i.Path, StringComparer.OrdinalIgnoreCase)))
                {
                    lock (_gate) _state.PendingUnblocks.Remove(item);
                    SafeAlert(new EngineAlert(Verdict.LogOnly, Reasons.SelfCheckRuleRemoved.With(Path.GetFileName(item.Path)), null, null, DateTime.UtcNow));
                }
            }
            lock (_gate) Save();
            Bump();
        }

        /// <summary>
        /// "Devolver internet": the user does not want the kept rule of this program any more. If a group that is frozen now needs the same
        /// rule, it stays until that group ends.
        /// </summary>
        /// <returns>False when no kept rule is for this path.</returns>
        internal bool ReturnNetwork(string path)
        {
            lock (_gate)
            {
                if (_state.KeptBlocks.RemoveAll(k => SamePath(k.Path, path)) == 0) return false;
                Save();
                Bump();
            }
            Flush();
            SafeAlert(new EngineAlert(Verdict.LogOnly, Reasons.NetworkReturned.With(ExeNameOf(path)), null, path, DateTime.UtcNow));
            ReleaseNetwork(new[] { path });
            return true;
        }

        /// <summary>
        /// The self-check ends the kept rules (<see cref="FabxState.KeptBlocks"/>) of programs whose file is gone, or is another program by now:
        /// a rule is per path, and a name like setup.exe is used again.
        /// </summary>
        private void ReleaseKeptRulesOfGoneFiles()
        {
            List<KeptBlock> kept;
            lock (_gate) kept = _state.KeptBlocks.ToList();
            var ended = kept.Where(k => !IsStillThere(k)).ToList();
            if (ended.Count == 0) return;
            lock (_gate)
            {
                foreach (var k in ended) _state.KeptBlocks.Remove(k);
                Save();
            }
            ReleaseNetwork(ended.Select(k => k.Path).ToList());
        }

        /// <summary>The self-check's part: kept rules that are not needed any more, orphan rules, and the ones that could not be removed. Each on its own.</summary>
        internal void SelfCheck()
        {
            try { ReleaseKeptRulesOfGoneFiles(); }
            catch (Exception e) when (e is not OutOfMemoryException) { }
            HashSet<string> keep;
            lock (_gate) keep = HeldRulePathsLocked();
            foreach (var alert in _act.SelfCheck(keep)) SafeAlert(alert);
            try { RetryPendingUnblocks(); }
            catch (Exception e) when (e is not OutOfMemoryException) { }
        }

        private bool IsStillThere(KeptBlock kept)
        {
            (long, DateTime) now;
            try
            {
                var file = new FileInfo(kept.Path);
                if (!file.Exists) return false;
                now = (file.Length, file.LastWriteTimeUtc);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException) { return true; }
            if (kept.Sha256.Length == 0 || (_keptSeen.TryGetValue(kept.Path, out var seen) && seen == now)) return true;
            var sha = ProcessIdentity.Sha256Of(kept.Path);
            if (sha.Length == 0) return true;   // in use or unreadable: nothing says it is another one
            if (!string.Equals(sha, kept.Sha256, StringComparison.OrdinalIgnoreCase)) return false;
            _keptSeen[kept.Path] = now;
            return true;
        }
    }
}
