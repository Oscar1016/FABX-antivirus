using System;
using System.Collections.Generic;
using System.Linq;
using Fabx.Core.Config;
using Fabx.Core.Identity;
using Fabx.Core.Localization;
using Fabx.Core.Quarantine;
using Fabx.Core.Rules;
using Fabx.Core.State;
using static Fabx.Core.Engine.EngineText;

namespace Fabx.Core.Engine
{
    /// <summary>
    /// What becomes of a group of frozen programs: "Es mío" (it goes on), "Cerrar y poner en cuarentena", and the end of one that somebody woke.
    /// </summary>
    internal sealed class GroupDecisions : EnginePart
    {
        private readonly DecoyKeeper _decoys;
        private readonly ThiefNetwork _network;
        private readonly FrozenWatchdog _watchdog;

        public GroupDecisions(EngineCore core, DecoyKeeper decoys, ThiefNetwork network, FrozenWatchdog watchdog) : base(core)
        {
            _decoys = decoys;
            _network = network;
            _watchdog = watchdog;
        }

        /// <summary>The file "Cerrar" would move (null: none), and why not when there is none.</summary>
        internal sealed record FileChoice(PendingFreeze? File, ReasonText? WhyNot);

        /// <summary>
        /// The file "Cerrar" moves to the quarantine: the culprit's program for a decoy or a guarded file, the launcher
        /// for a browser driven through debugging. Never a program run as administrator, a script host's child, an
        /// interpreter (the threat is the script, not python.exe), anything outside the user's folders, nor one whose hash
        /// FABX does not have. The status view uses it too, so the button never promises a move that Close refuses.
        /// </summary>
        internal static FileChoice ChooseFile(FabxConfig config, IReadOnlyList<PendingFreeze> group)
        {
            if (group.Count == 0) return new FileChoice(null, Reasons.EmptyGroup.With());
            var kind = group[0].Kind;
            MemberRole role;
            switch (kind)
            {
                case FreezeKind.Decoy:
                case FreezeKind.GuardedFile: role = MemberRole.Culprit; break;
                case FreezeKind.BrowserDebug: role = MemberRole.Launcher; break;
                default: return new FileChoice(null, Reasons.NoFileForKind.With());
            }
            var member = group.FirstOrDefault(p => p.Role == role);
            if (member is null)
                return new FileChoice(null, (role == MemberRole.Launcher ? Reasons.NoLauncherFound : Reasons.NoCulpritFound).With());
            if (member.ImagePath.Length == 0) return new FileChoice(null, Reasons.NoProgramPath.With());
            if (!PathRules.IsUserWritable(member.ImagePath)) return new FileChoice(null, Reasons.ProgramNotUserFolder.With());
            // Strings only: ChooseFile runs under the engine's lock. The owner check reads the disk and runs outside it (ChooseFileChecked).
            if (FileQuarantine.IsProtectedByPath(member.ImagePath)) return new FileChoice(null, Reasons.FileProtected.With());
            // Only a validly signed interpreter (python.org, Node...): the threat is its script. A same-named file with no valid
            // signature (a stealer called cmd.exe in Downloads) is moved like any other culprit.
            if (member.SignatureState == SignatureState.Valid && ProcessRules.IsScriptHost(config, IdentityOf(member)))
                return new FileChoice(null, Reasons.SignedInterpreter.With());
            if (!FileQuarantine.IsSha256Hex(member.Sha256)) return new FileChoice(null, Reasons.NoHash.With());
            return new FileChoice(member, null);
        }

        /// <summary>Whether the administrators own the file at this path (reads the disk). Tests replace it to see where it is called from.</summary>
        internal Func<string, bool> OwnerCheck { get; set; } = FileQuarantine.IsOwnedByAdmins;

        /// <summary><see cref="ChooseFile"/> plus the owner rule of the file quarantine (disk access: never call it under <c>_gate</c>).</summary>
        private FileChoice ChooseFileChecked(FabxConfig config, IReadOnlyList<PendingFreeze> group)
        {
            var choice = ChooseFile(config, group);
            return choice.File is { } file && OwnerCheck(file.ImagePath)
                ? new FileChoice(null, Reasons.FileProtected.With()) : choice;
        }

        internal static PendingFreeze? FileToQuarantine(FabxConfig config, IReadOnlyList<PendingFreeze> group) => ChooseFile(config, group).File;

        /// <summary>
        /// The subject of a group, exactly what the confirmation shows: the launcher of a browser driven through debugging, else the
        /// culprit. Null when the culprit's row is gone: no other member is ever taken in its place.
        /// </summary>
        internal static PendingFreeze? SubjectOf(IReadOnlyList<PendingFreeze> members)
        {
            var culprit = members.FirstOrDefault(p => p.Role == MemberRole.Culprit);
            if (culprit is null) return null;
            if (culprit.Kind == FreezeKind.BrowserDebug && members.FirstOrDefault(p => p.Role == MemberRole.Launcher) is { } launcher) return launcher;
            return culprit;
        }

        /// <summary>Claims the group for one decision; null when there is none or another decision is running on it.</summary>
        private List<PendingFreeze>? ClaimGroup(string group)
        {
            lock (_gate)
            {
                var members = _state.Pending.Where(p => p.GroupKey == group).OrderBy(p => p.Role).ToList();
                if (members.Count == 0 || !_core.Deciding.Add(group)) return null;
                return members;
            }
        }

        /// <summary>Removes the members that were dealt with and lets the group be decided again.</summary>
        /// <param name="keepRules">The program's file is still there after a group closed because somebody woke it: its firewall rule stays, and the state says so (<see cref="FabxState.KeptBlocks"/>).</param>
        private void FinishGroup(string group, IReadOnlyCollection<PendingFreeze> done, bool keepRules = false)
        {
            List<string> unblock;
            lock (_gate)
            {
                foreach (var p in done) _state.Pending.Remove(p);
                foreach (var p in done)
                {
                    // A process frozen again into another group meanwhile keeps its entries.
                    if (_state.Pending.Any(o => o.Pid == p.Pid && o.StartTimeUtc == p.StartTimeUtc)) continue;
                    _known.UnmarkFrozen((p.Pid, p.StartTimeUtc));
                    _known.ForgetRank((p.Pid, p.StartTimeUtc));
                    _known.WatchAgain((p.Pid, p.StartTimeUtc));
                }
                if (keepRules)
                    foreach (var p in done.Where(p => p.NetworkBlocked && p.ImagePath.Length > 0))
                    {
                        _state.KeptBlocks.RemoveAll(k => SamePath(k.Path, p.ImagePath));
                        _state.KeptBlocks.Add(new KeptBlock { Path = p.ImagePath, Sha256 = p.Sha256, TimeUtc = DateTime.UtcNow });
                    }
                unblock = _network.ReleasablePathsLocked(done);
                _core.Deciding.Remove(group);
                Save();
                Bump();
            }
            Flush();
            _network.ReleaseNetwork(unblock);
        }

        /// <summary>
        /// "Es mío": approves what the group did, thaws every member that is still the same process, and drops the group.
        /// A member that cannot be thawed stays pending (still frozen).
        /// </summary>
        internal GroupOutcome Release(string group) => Release(group, null);

        /// <summary>
        /// Same as <see cref="Release(string)"/>, but when <paramref name="expectedSubjectPath"/> is given (the program the confirmation
        /// showed) and the group's subject is not that path (case-insensitive) or is gone, nothing is decided: <see cref="GroupOutcome.Changed"/>.
        /// </summary>
        public GroupOutcome Release(string group, string? expectedSubjectPath)
        {
            var members = ClaimGroup(group);
            if (members is null) return GroupOutcome.NotFound;
            if (expectedSubjectPath != null && (SubjectOf(members) is not { } subject || !SamePath(subject.ImagePath, expectedSubjectPath)))
            {
                lock (_gate) _core.Deciding.Remove(group);   // the claim goes back: the group can still be decided
                return GroupOutcome.Changed;
            }
            var done = new List<PendingFreeze>();
            try
            {
                var culprit = members.FirstOrDefault(p => p.Role == MemberRole.Culprit) ?? members[0];
                var notes = new List<ReasonText>();
                switch (culprit.Kind)
                {
                    case FreezeKind.Decoy:
                        if (culprit.Resource is { } decoy) _decoys.RetireDecoyAt(decoy, Reasons.MineDecoyRetired.With(NameOf(culprit)));
                        break;
                    case FreezeKind.GuardedFile:
                        Approve(culprit, ApprovalKind.Resource, culprit.Resource);
                        break;
                    case FreezeKind.BrowserDebug:
                        if (members.FirstOrDefault(p => p.Role == MemberRole.Launcher) is { } launcher)
                            Approve(launcher, ApprovalKind.Resource, DecisionEngine.BrowserDebuggingResource);
                        else notes.Add(Reasons.NoLauncherToApprove.With());
                        break;
                    case FreezeKind.AdminRun:
                        Approve(culprit, ApprovalKind.AdminRun, null);   // only that: it keeps its network quarantine
                        break;
                }

                _watchdog.WaitForTheWatchdog();
                var failed = 0;
                foreach (var p in members)
                {
                    if (!IsSameProcess(p)) { done.Add(p); continue; }   // a different or gone process is nothing to thaw
                    // No longer marked as frozen first: a child that starts from the thawed program must not join this group.
                    lock (_gate) _known.UnmarkFrozen((p.Pid, p.StartTimeUtc));
                    if (_act.ResumeFully(p)) done.Add(p);
                    else if (!IsSameProcess(p)) done.Add(p);   // it ended meanwhile
                    else
                    {
                        // Some of its threads may run by now: it is not the watchdog's to judge any more.
                        lock (_gate) { _known.MarkFrozen((p.Pid, p.StartTimeUtc)); _known.LeaveUnwatched((p.Pid, p.StartTimeUtc)); }
                        failed++;
                    }
                }
                // The user says it is theirs: nothing keeps it without internet any more.
                lock (_gate) _state.KeptBlocks.RemoveAll(k => members.Any(m => SamePath(k.Path, m.ImagePath)));
                if (failed > 0) notes.Add(Reasons.ReleaseLeftFrozen.With(failed));
                SafeAlert(new EngineAlert(Verdict.LogOnly,
                    Reasons.Join(Reasons.Released.With(NameOf(culprit), members.Count - failed, members.Count), notes.ToArray()),
                    IdentityOf(culprit), culprit.Resource, DateTime.UtcNow));

                void Approve(PendingFreeze who, ApprovalKind kind, string? resource)
                {
                    var identity = IdentityOf(who);
                    if (!Approvals.CanApprove(identity))
                    {
                        notes.Add(Reasons.ApprovalNotRemembered.With(NameOf(who)));
                        return;
                    }
                    lock (_gate)
                        if (!Approvals.IsApproved(_state, kind, identity, resource)) _state.Approvals.Add(Approvals.For(kind, identity, resource));
                }
            }
            finally { FinishGroup(group, done); }
            return GroupOutcome.Done;
        }

        /// <summary>
        /// "Cerrar y poner en cuarentena": ends every member that is still the same process (the culprit first), then moves
        /// the file chosen by <see cref="ChooseFile"/>, and writes the outcome to the history. A member that cannot be
        /// ended stays pending.
        /// </summary>
        public GroupOutcome Close(string group)
        {
            var members = ClaimGroup(group);
            if (members is null) return GroupOutcome.NotFound;
            var done = new List<PendingFreeze>();
            try
            {
                var culprit = members.FirstOrDefault(p => p.Role == MemberRole.Culprit) ?? members[0];
                var (outcome, _) = EndAndQuarantine(members, done);
                var left = members.Count - done.Count;
                var parent = CloseQuarantinedParent(members);
                SafeAlert(new EngineAlert(Verdict.LogOnly,
                    Reasons.Join(Reasons.Closed.With(NameOf(culprit), done.Count, members.Count, outcome), parent, left > 0 ? Reasons.CloseLeftFrozen.With(left) : null),
                    IdentityOf(culprit), culprit.Resource, DateTime.UtcNow));
            }
            finally { FinishGroup(group, done); }
            return GroupOutcome.Done;
        }

        /// <summary>
        /// Somebody thawed a frozen member: its whole group is ended at once, as "Cerrar y poner en cuarentena" would (the culprit's file goes
        /// to the quarantine when that button would move it), and the tray is told. The program's internet rule goes with its file; if the
        /// file stayed, the rule stays too.
        /// </summary>
        internal void CloseWoken(PendingFreeze woken)
        {
            var members = ClaimGroup(woken.GroupKey);
            if (members is null) return;   // decided meanwhile
            var done = new List<PendingFreeze>();
            var moved = false;
            try
            {
                var culprit = members.FirstOrDefault(p => p.Role == MemberRole.Culprit) ?? members[0];
                ReasonText outcome;
                (outcome, moved) = EndAndQuarantine(members, done);
                var left = members.Count - done.Count;
                var ruleKept = !moved && done.Any(p => p.NetworkBlocked);
                var name = NameOf(woken);
                SafeAlert(new EngineAlert(Verdict.AlertOnly,
                    (moved ? Reasons.ThiefWokenQuarantined : Reasons.ThiefWoken).With(name),
                    IdentityOf(woken), culprit.Resource, DateTime.UtcNow));
                SafeAlert(new EngineAlert(Verdict.LogOnly,
                    Reasons.Join(Reasons.WokenGroupClosed.With(name, NameOf(culprit), done.Count, members.Count, outcome),
                        ruleKept ? Reasons.WokenRuleKept.With() : null, left > 0 ? Reasons.WokenLeft.With(left) : null),
                    IdentityOf(culprit), culprit.Resource, DateTime.UtcNow));
                // What could not be ended is not judged again every 250 ms.
                lock (_gate)
                    foreach (var p in members.Except(done)) _known.LeaveUnwatched((p.Pid, p.StartTimeUtc));
            }
            finally { FinishGroup(woken.GroupKey, done, keepRules: !moved); }
        }

        /// <summary>
        /// Ends every member that is still the same process (the culprit first) and moves the file <see cref="ChooseFile"/> chose to the
        /// quarantine. Shared by "Cerrar" and by the watchdog. <paramref name="done"/> gets the members that are gone now.
        /// </summary>
        /// <returns>What happened to the file, for the history, and whether it was moved.</returns>
        private (ReasonText Outcome, bool Moved) EndAndQuarantine(List<PendingFreeze> members, List<PendingFreeze> done)
        {
            var choice = ChooseFileChecked(_config, members);   // outside the lock: reads the file's owner
            var file = choice.File;
            var ended = new HashSet<PendingFreeze>();
            var alreadyGone = false;
            foreach (var p in members)
            {
                if (!IsSameProcess(p)) { done.Add(p); ended.Add(p); alreadyGone |= p == file; }
                else if (_act.Kill(p) || !IsSameProcess(p)) { done.Add(p); ended.Add(p); }
            }
            ReasonText outcome;
            var movedFile = false;
            if (file is null) outcome = Reasons.NotMoved.With(choice.WhyNot);
            else if (!ended.Contains(file)) outcome = Reasons.NotMoved.With(Reasons.MoveNotClosed.With());
            else
            {
                var moved = _act.QuarantineFile(file.ImagePath, file.Sha256);
                outcome = moved.Result switch
                {
                    QuarantineFileResult.Moved => (alreadyGone ? Reasons.FileMovedAfterExit : Reasons.FileMoved).With(),
                    QuarantineFileResult.NotUserWritable => Reasons.NotMoved.With(Reasons.MoveNotUserFolder.With()),
                    QuarantineFileResult.Changed => Reasons.NotMoved.With(Reasons.MoveChanged.With()),
                    QuarantineFileResult.NotARegularFile => Reasons.NotMoved.With(Reasons.MoveNotRegular.With()),
                    QuarantineFileResult.Protected => Reasons.NotMoved.With(Reasons.MoveProtected.With()),
                    QuarantineFileResult.Missing => Reasons.NotMoved.With(Reasons.MoveMissing.With()),
                    _ => Reasons.NotMoved.With(Reasons.MoveFailed.With()),
                };
                if (moved.Result == QuarantineFileResult.Moved)
                {
                    movedFile = true;
                    lock (_gate)
                        _state.QuarantinedFiles.Add(new QuarantinedFile { OriginalPath = file.ImagePath, Sha256 = file.Sha256, StoredAs = moved.StoredAs ?? "", TimeUtc = DateTime.UtcNow });
                }
            }
            return (outcome, movedFile);
        }

        /// <summary>
        /// "Cerrar" on a group of shells a program without internet started: the program goes too, unless its PID is no longer the same
        /// process. Moves no file. Returns what to add to the history line (null when the group has no such program).
        /// </summary>
        private ReasonText? CloseQuarantinedParent(IReadOnlyList<PendingFreeze> members)
        {
            if (members.FirstOrDefault(m => m.Kind == FreezeKind.QuarantinedChild && m.HasParent) is not { } m) return null;
            var name = NameOf(m.ParentImagePath, m.ParentPid);
            if (ProcessIdentity.StartTimeOf(m.ParentPid) is not { } live || (live - m.ParentStartUtc).Duration() > SameStartTolerance)
                return Reasons.ParentEnded.With(name);
            return (_act.Kill(m.ParentPid, m.ParentStartUtc) ? Reasons.ParentClosed : Reasons.ParentNotClosed).With(name);
        }

        /// <summary>Forgets an approval: the program is asked about again.</summary>
        public bool RemoveApproval(string id)
        {
            Approval? removed;
            lock (_gate)
            {
                removed = _state.Approvals.FirstOrDefault(a => a.Id == id && !string.IsNullOrEmpty(id));
                if (removed is null) return false;
                _state.Approvals.Remove(removed);
                Save();
            }
            Flush();
            Bump();
            var what = removed.Folder ?? removed.Signer ?? removed.Sha256 ?? removed.Resource ?? "";
            SafeAlert(new EngineAlert(Verdict.LogOnly, Reasons.ApprovalRemoved.With(removed.Kind, removed.ExeName ?? what), null, removed.Resource, DateTime.UtcNow));
            return true;
        }
    }
}
