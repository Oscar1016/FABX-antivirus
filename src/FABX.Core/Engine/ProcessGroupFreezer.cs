using System;
using System.Collections.Generic;
using Fabx.Core.Identity;
using Fabx.Core.Localization;
using Fabx.Core.State;
using static Fabx.Core.Engine.EngineText;

namespace Fabx.Core.Engine
{
    /// <summary>
    /// Freezes a culprit with what it started (and the program that launched a driven browser), and writes the group down as waiting for the user.
    /// </summary>
    internal sealed class ProcessGroupFreezer : EnginePart
    {
        private readonly ProcessInspector _inspector;
        private readonly HoldRules _holds;
        private readonly ThiefNetwork _network;
        private readonly FrozenWatchdog _watchdog;

        public ProcessGroupFreezer(EngineCore core, ProcessInspector inspector, HoldRules holds, ThiefNetwork network, FrozenWatchdog watchdog) : base(core)
        {
            _inspector = inspector;
            _holds = holds;
            _network = network;
            _watchdog = watchdog;
        }

        /// <param name="joined">The pending of the frozen parent: the process joins its group instead of starting one.</param>
        internal void Freeze(SecurityEvent e, Decision decision, ProcessIdentity who, bool preFrozen, List<ProcessIdentity> toBlock, List<EngineAlert> said, PendingFreeze? joined = null)
        {
            var now = DateTime.UtcNow;
            var key = (who.Pid, who.StartTimeUtc);
            var culpritFrozen = preFrozen || _known.IsFrozen(key) || _act.Freeze(who.Pid, who.StartTimeUtc);
            if (!culpritFrozen)
            {
                // Refused (explorer, a critical process) or gone: its children are left alone too.
                said.Add(new EngineAlert(decision.Verdict, Reasons.NotFrozen.With(decision.Text), who, ResourceOf(e), now));
                return;
            }
            _known.MarkFrozen(key);
            FreezeGroup group;
            MemberRole role;
            if (joined is not null)
            {
                group = new FreezeGroup(joined.GroupKey, joined.Kind, joined.Resource, joined.ResourceLabel);
                role = MemberRole.Child;
            }
            else
            {
                group = new FreezeGroup($"{who.Pid}-{who.StartTimeUtc.Ticks}", KindOf(e, decision), ResourceOf(e), LabelOf(e));
                role = MemberRole.Culprit;
            }
            AddPending(who.Pid, who.StartTimeUtc, who.ImagePath, decision.Text, now, group, role, who);
            if (role == MemberRole.Culprit && _network.CanCutNetwork(who)) toBlock.Add(who);

            if (!_core.Tree.TryGetParent(who.Pid, out _)) _core.Tree.Started(who.Pid, who.ParentPid, who.StartTimeUtc);
            FreezeDescendants(who.Pid, Reasons.ChildOfProcess.With(who.Pid, decision.Text), now, group);

            // The program that launched the browser to drive it is the real culprit (§5.3).
            if (decision.IncludeParent && e is ProcessStarted { Parent: { } parent } && _holds.CanFreezeParent(parent))
            {
                var parentKey = (parent.Pid, parent.StartTimeUtc);
                if (_known.IsFrozen(parentKey) || _act.Freeze(parent.Pid, parent.StartTimeUtc))
                {
                    if (_known.MarkFrozen(parentKey))
                    {
                        AddPending(parent.Pid, parent.StartTimeUtc, parent.ImagePath, Reasons.LaunchedProcess.With(who.Pid, decision.Text), now, group, MemberRole.Launcher, parent);
                        if (_network.CanCutNetwork(parent)) toBlock.Add(parent);
                    }
                    _known.SetRank(parentKey, FreezeRank);
                    if (!_core.Tree.TryGetParent(parent.Pid, out _)) _core.Tree.Started(parent.Pid, parent.ParentPid, parent.StartTimeUtc);
                    FreezeDescendants(parent.Pid, Reasons.ChildOfProcess.With(parent.Pid, decision.Text), now, group);
                }
            }
            Save();
            Bump();
            said.Add(new EngineAlert(decision.Verdict, decision.Text, who, ResourceOf(e), now));
        }

        // Every descendant the tree saw start, except Windows processes that are never frozen.
        private void FreezeDescendants(int rootPid, ReasonText reason, DateTime now, FreezeGroup group)
        {
            foreach (var pid in _core.Tree.Descendants(rootPid))
            {
                // Only the process the tree saw start: a child that exited may have left its PID to another.
                if (!_core.Tree.TryGetStart(pid, out var treeStart) || ProcessIdentity.Peek(pid) is not { } child) continue;
                if ((child.StartTimeUtc - treeStart).Duration() > SameStartTolerance) continue;
                if (_core.IsNeverFreezeImage(child.ImagePath) || _known.IsFrozen((pid, child.StartTimeUtc))) continue;
                if (!_act.Freeze(pid, child.StartTimeUtc)) continue;
                _known.MarkFrozen((pid, child.StartTimeUtc));
                _known.SetRank((pid, child.StartTimeUtc), FreezeRank);
                AddPending(pid, child.StartTimeUtc, child.ImagePath, reason, now, group, MemberRole.Child, null);
            }
        }

        /// <param name="identity">Who it is, when already identified; else what the engine remembers of it (no hashing under the lock).</param>
        private void AddPending(int pid, DateTime start, string imagePath, ReasonText reason, DateTime now, FreezeGroup group, MemberRole role, ProcessIdentity? identity)
        {
            identity ??= _known.IdentityOf((pid, start));
            _state.Pending.Add(new PendingFreeze
            {
                Pid = pid,
                StartTimeUtc = start,
                ImagePath = imagePath,
                Reason = reason.Es,
                Code = reason.Code,
                Args = reason.Args,
                FrozenUtc = now,
                Group = group.Id,
                Kind = group.Kind,
                Role = role,
                Resource = group.Resource,
                ResourceLabel = group.Label,
                Sha256 = identity?.Sha256 ?? "",
                Signer = identity?.Signature.Signer,
                SignatureState = identity?.Signature.State,
                SessionId = Fabx.Core.Native.NativeMethods.ProcessIdToSessionId((uint)pid, out var session) ? (int)session : -1,
            });
            _watchdog.EnsureWatchdogLocked();
        }

        private static FreezeKind KindOf(SecurityEvent e, Decision decision) =>
            decision.IncludeParent ? FreezeKind.BrowserDebug
            : e is DecoyOpened ? FreezeKind.Decoy
            : e is GuardedFileOpened ? FreezeKind.GuardedFile
            : FreezeKind.Other;

        private static string? LabelOf(SecurityEvent e) => e switch
        {
            DecoyOpened d => d.Label,
            GuardedFileOpened g => g.Spec.Label,
            _ => null,
        };

        private sealed record FreezeGroup(string Id, FreezeKind Kind, string? Resource, string? Label);
    }
}
