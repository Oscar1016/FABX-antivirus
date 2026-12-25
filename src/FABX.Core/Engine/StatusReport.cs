using System;
using System.Collections.Generic;
using System.Linq;
using Fabx.Core.Rules;
using Fabx.Core.State;
using static Fabx.Core.Engine.EngineText;

namespace Fabx.Core.Engine
{
    /// <summary>
    /// What the tray shows, in one piece: a copy of the frozen groups, the approvals and the latest alerts.
    /// </summary>
    internal sealed class StatusReport : EnginePart
    {
        // What one status carries at most (it must fit in the pipe's 1 MiB message), the newest first kept; the rest is in the history.
        internal const int MaxStatusGroups = 100;
        internal const int MaxStatusApprovals = 200;
        internal const int MaxStatusBlocked = 100;
        internal const int MaxStatusMembers = 50;
        /// <summary>Members listed across all the groups of one status (about 700 bytes each): with the other lists it stays well under the pipe's 1 MiB.</summary>
        internal const int MaxStatusTotalMembers = 600;
        private readonly GroupDecisions _groups;
        /// <summary>Made when the engine is built: the tray sees a new value after a service restart (alert numbers start again).</summary>
        private readonly string _engineId = Guid.NewGuid().ToString("N");

        public StatusReport(EngineCore core, GroupDecisions groups) : base(core)
        {
            _groups = groups;
        }

        /// <summary>
        /// A copy of what the tray shows. With a <paramref name="sessionId"/> only the frozen groups and alerts of that
        /// Windows session (or whose session is unknown, -1, or 0, the services'); with null, everything. The tray-level actions use the same
        /// visibility: an id that is not in <c>Status(session)</c> is not the client's to decide.
        /// </summary>
        /// <param name="capped">False: nothing is left out (the service looks up an id with it; the tray's copy is capped, see <see cref="MaxStatusGroups"/>).</param>
        /// <param name="version">Read before anything else: what is read here is at least as new.</param>
        internal EngineStatus Status(long version, (int Decoys, int GuardedFiles) counts, int? sessionId, bool capped)
        {
            var status = new EngineStatus { Version = version, EngineId = _engineId, Decoys = counts.Decoys, GuardedFiles = counts.GuardedFiles };
            bool Visible(int session) => sessionId is not { } wanted || session == wanted || session <= 0;
            var moves = new Dictionary<FrozenGroupView, string>();
            lock (_gate)
            {
                // No learning period and no switch any more (the fields stay for the wire): freezing is always on.
                status.FreezingEnabled = true;
                status.UpdateNoticesOff = _state.UpdateNoticesOff;
                foreach (var group in _state.Pending.GroupBy(p => p.GroupKey))
                {
                    var members = group.OrderBy(p => p.Role).ToList();
                    var culprit = members.FirstOrDefault(p => p.Role == MemberRole.Culprit) ?? members[0];
                    if (!Visible(culprit.SessionId)) continue;
                    var launcher = members.FirstOrDefault(p => p.Role == MemberRole.Launcher);
                    var choice = GroupDecisions.ChooseFile(_config, members);
                    var view = new FrozenGroupView
                    {
                        Group = group.Key,
                        Kind = culprit.Kind,
                        Culprit = ViewOf(culprit),
                        Launcher = launcher is null ? null : ViewOf(launcher),
                        Parent = culprit.Kind == FreezeKind.QuarantinedChild && members.FirstOrDefault(m => m.HasParent) is { } withParent ? ParentViewOf(withParent) : null,
                        Members = members.Take(MaxStatusMembers).Select(ViewOf).ToList(),
                        OmittedMembers = Math.Max(0, members.Count - MaxStatusMembers),
                        CanRemember = CanRememberRelease(culprit, launcher),
                        Reason = culprit.Reason,
                        Code = culprit.Code,
                        Args = culprit.Args,
                        ResourceLabel = culprit.ResourceLabel,
                        FrozenUtc = culprit.FrozenUtc,
                        SessionId = culprit.SessionId,
                        QuarantinesFile = choice.File is not null,
                        SubjectMissing = GroupDecisions.SubjectOf(members) is null,
                    };
                    status.Frozen.Add(view);
                    if (choice.File is { } file) moves[view] = file.ImagePath;
                }
                status.Frozen.Sort((a, b) => a.FrozenUtc.CompareTo(b.FrozenUtc));
                if (capped && status.Frozen.Count > MaxStatusGroups)
                {
                    status.OmittedFrozen = status.Frozen.Count - MaxStatusGroups;
                    status.Frozen.RemoveRange(0, status.OmittedFrozen);   // oldest first in the list: the oldest go
                }
                if (capped)
                {
                    // A total budget on top of the per-group one: the newest groups first, the older ones left out, so a status always fits.
                    var total = 0;
                    var keepFrom = status.Frozen.Count;
                    while (keepFrom > 0 && total + status.Frozen[keepFrom - 1].Members.Count <= MaxStatusTotalMembers) total += status.Frozen[--keepFrom].Members.Count;
                    if (keepFrom > 0)
                    {
                        status.OmittedFrozen += keepFrom;
                        status.Frozen.RemoveRange(0, keepFrom);
                    }
                }
                status.Blocked = _state.KeptBlocks.OrderByDescending(k => k.TimeUtc).Take(capped ? MaxStatusBlocked : int.MaxValue)
                    .Select(k => new BlockedProgramView { ImagePath = k.Path, Sha256 = k.Sha256, SinceUtc = k.TimeUtc }).ToList();
                var approvals = _state.Approvals.OrderBy(a => a.CreatedUtc).ToList();
                if (capped && approvals.Count > MaxStatusApprovals)
                {
                    status.OmittedApprovals = approvals.Count - MaxStatusApprovals;
                    approvals.RemoveRange(0, status.OmittedApprovals);
                }
                foreach (var a in approvals)
                    status.Approvals.Add(new ApprovalView
                    {
                        Id = a.Id ?? "",
                        Kind = a.Kind,
                        Signer = a.Signer,
                        ExeName = a.ExeName,
                        Sha256 = a.Sha256,
                        Folder = a.Folder,
                        Resource = a.Resource,
                        CreatedUtc = a.CreatedUtc,
                    });
            }
            // Path work and disk access outside the lock.
            // Only for the groups that are shown.
            foreach (var view in status.Frozen)
                if (moves.TryGetValue(view, out var movePath) && _groups.OwnerCheck(movePath)) view.QuarantinesFile = false;
            status.RecentAlerts = _core.RecentAlerts(Visible).ToList();
            return status;
        }

        /// <summary>Whether "Es mío" is remembered for the group's kind (the program it approves has a valid signer or a hash).</summary>
        private static bool CanRememberRelease(PendingFreeze culprit, PendingFreeze? launcher) => culprit.Kind switch
        {
            FreezeKind.GuardedFile or FreezeKind.AdminRun => Approvals.CanApprove(IdentityOf(culprit)),
            FreezeKind.BrowserDebug => launcher is not null && Approvals.CanApprove(IdentityOf(launcher)),
            _ => false,
        };

        private static MemberView ViewOf(PendingFreeze p) => new()
        {
            Pid = p.Pid,
            StartTimeUtc = p.StartTimeUtc,
            ImagePath = p.ImagePath,
            Sha256 = p.Sha256,
            Signer = p.Signer,
            SignatureState = p.SignatureState,
            Role = p.Role,
            Reason = p.Reason,
            Code = p.Code,
            Args = p.Args,
        };

        /// <summary>The program without internet that started a QuarantinedChild member, as the tray shows it.</summary>
        private static MemberView ParentViewOf(PendingFreeze p) => new()
        {
            Pid = p.ParentPid,
            StartTimeUtc = p.ParentStartUtc,
            ImagePath = p.ParentImagePath,
            Sha256 = p.ParentSha256,
            Signer = p.ParentSigner,
            SignatureState = p.ParentSignatureState,
            Role = MemberRole.Launcher,
        };
    }
}
