using System;
using System.Collections.Generic;
using System.Linq;
using Fabx.Core.Identity;
using Fabx.Core.Localization;
using Fabx.Core.State;
using static Fabx.Core.Engine.EngineText;

namespace Fabx.Core.Engine
{
    /// <summary>
    /// What an install upgraded from 0.2.0 still carries (programs without internet by precaution, others frozen for running as administrator) is undone.
    /// </summary>
    internal sealed class UpgradeFrom02 : EnginePart
    {
        private readonly ThiefNetwork _network;
        private readonly FrozenWatchdog _watchdog;

        public UpgradeFrom02(EngineCore core, ThiefNetwork network, FrozenWatchdog watchdog) : base(core)
        {
            _network = network;
            _watchdog = watchdog;
        }

        /// <summary>
        /// An install upgraded from 0.2.0 has state and firewall rules made by rules that no longer exist (new unsigned programs
        /// lost their internet; unsigned programs run as administrator were frozen). On start: every network notice is lifted (its rule
        /// removed, the notice dropped), the frozen groups of kind <see cref="FreezeKind.AdminRun"/> are resumed and dropped, and any rule left in FABX's
        /// own firewall group that belongs to no notice, frozen group or kept block goes too. Groups frozen for touching a decoy, a guarded file or a browser stay.
        /// Idempotent: with nothing to lift it does nothing and writes nothing.
        /// </summary>
        internal void MigrateRemovedRules()
        {
            List<NetworkNotice> notices;
            List<PendingFreeze> adminRun;
            bool hadQuarantinedHashes;
            lock (_gate)
            {
                notices = _state.NetworkNotices.ToList();
                adminRun = _state.Pending.Where(p => p.Kind == FreezeKind.AdminRun).ToList();
                hadQuarantinedHashes = _state.QuarantinedNetwork.Count > 0;
            }

            // The rules of programs a pending group left without internet belong to that group, and the kept ones to a thief whose file is still there: not stray.
            HashSet<string> held;
            lock (_gate) held = _network.HeldRulePathsLocked();

            // 1. The notices: rules off first, then the notices go whatever came of it (a rule that stays is retried by the self-check).
            var lifted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var notice in notices)
                foreach (var path in PathsOf(notice))
                    if (lifted.Add(path) && !held.Contains(path)) _act.Unblock(path);
            var stillBlocked = _act.BlockedPaths();
            bool Cleared(string path) => stillBlocked != null && !stillBlocked.Contains(path, StringComparer.OrdinalIgnoreCase);
            foreach (var notice in notices)
            {
                var leftRules = PathsOf(notice).Where(p => !Cleared(p)).ToList();
                lock (_gate)
                {
                    _state.NetworkNotices.Remove(notice);
                    foreach (var path in leftRules)
                        if (!_state.PendingUnblocks.Any(u => SamePath(u.Path, path))) _state.PendingUnblocks.Add(new PendingUnblock { ApprovalId = ThiefNetwork.MigrationApprovalId, Path = path });
                }
                SafeAlert(new EngineAlert(Verdict.LogOnly, Reasons.MigrationInternetBack.With(notice.ImagePath), IdentityOfNotice(notice), null, DateTime.UtcNow));
            }

            // 2. Programs frozen for being unsigned and elevated: resumed and dropped (the others stay frozen, waiting for the user).
            var resumed = new List<PendingFreeze>();
            foreach (var member in adminRun)
            {
                // FABX thaws it itself: the watchdog must not take that for somebody else waking it.
                lock (_gate)
                {
                    _known.UnmarkFrozen((member.Pid, member.StartTimeUtc));
                    _known.LeaveUnwatched((member.Pid, member.StartTimeUtc));
                }
                _watchdog.WaitForTheWatchdog();
                if (!IsSameProcess(member) || _act.ResumeFully(member)) resumed.Add(member);
                else lock (_gate) _known.MarkFrozen((member.Pid, member.StartTimeUtc));
            }
            List<string> releasedPaths;
            lock (_gate)
            {
                foreach (var member in resumed)
                {
                    _state.Pending.Remove(member);
                    _known.WatchAgain((member.Pid, member.StartTimeUtc));
                    if (_state.Pending.Any(o => o.Pid == member.Pid && o.StartTimeUtc == member.StartTimeUtc)) continue;
                    _known.ForgetRank((member.Pid, member.StartTimeUtc));
                }
                releasedPaths = _network.ReleasablePathsLocked(resumed);
            }
            _network.ReleaseNetwork(releasedPaths);
            foreach (var member in resumed.Where(m => m.Role == MemberRole.Culprit || resumed.All(o => o.GroupKey != m.GroupKey)))
                SafeAlert(new EngineAlert(Verdict.LogOnly, Reasons.MigrationResumed.With(member.ImagePath), IdentityOf(member), null, DateTime.UtcNow));

            // 3. A rule of FABX's group that no notice explains (the notices are gone now): off as well. Only the configured group is ever read.
            var strays = 0;
            lock (_gate) held = _network.HeldRulePathsLocked();
            if (_act.BlockedPaths() is { } blocked)
                foreach (var path in blocked.Distinct(StringComparer.OrdinalIgnoreCase))
                    if (!held.Contains(path) && _act.Unblock(path)) strays++;
            if (strays > 0)
                SafeAlert(new EngineAlert(Verdict.LogOnly, Reasons.MigrationStrayRules.With(strays), null, null, DateTime.UtcNow));

            lock (_gate)
            {
                // Nothing marks a program "without internet" any more: what was remembered by hash must not freeze its shells.
                _state.QuarantinedNetwork.Clear();
                if (notices.Count > 0 || resumed.Count > 0 || hadQuarantinedHashes || strays > 0) Save();
            }
            Flush();
            if (notices.Count > 0 || resumed.Count > 0 || strays > 0) Bump();
        }

        /// <summary>Every path a notice's program was seen at (older notices only have the latest).</summary>
        private static List<string> PathsOf(NetworkNotice n) =>
            n.Paths.Concat(new[] { n.ImagePath }).Where(p => !string.IsNullOrEmpty(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        private static ProcessIdentity IdentityOfNotice(NetworkNotice n) =>
            new(0, 0, n.ImagePath, n.Sha256,
                new SignatureInfo(n.SignatureState ?? SignatureState.Unsigned, n.Signer),
                DateTime.MinValue);
    }
}
