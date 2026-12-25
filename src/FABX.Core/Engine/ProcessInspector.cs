using System;
using System.Linq;
using System.Threading;
using Fabx.Core.Identity;
using Fabx.Core.State;
using static Fabx.Core.Engine.EngineText;

namespace Fabx.Core.Engine
{
    /// <summary>
    /// Who a process is: identified (its file hashed, its signature checked) at most once, never under the gate; and whether it is FABX's business at all.
    /// </summary>
    internal sealed class ProcessInspector : EnginePart
    {
        private int _identifyCount;

        public ProcessInspector(EngineCore core) : base(core) { }

        /// <summary>Tests only: how a live process is identified (hashed and its signature checked).</summary>
        internal Func<int, DateTime, ProcessIdentity?> Capture { get; set; } = (pid, eventTimeUtc) => ProcessIdentity.Capture(pid, notStartedAfterUtc: eventTimeUtc);

        /// <summary>Tests only: how many times the engine has asked for a process to be identified (hashed and its signature checked, or found in its cache).</summary>
        internal int IdentifyCount => Volatile.Read(ref _identifyCount);

        internal ProcessIdentity? Identify(ProcessSnapshot live, DateTime eventTimeUtc)
        {
            Interlocked.Increment(ref _identifyCount);
            lock (_gate)
                if (_known.IdentityOf((live.Pid, live.StartTimeUtc)) is { } known) return known;
            var identity = Capture(live.Pid, eventTimeUtc);
            if (identity is null) return null;
            Remember(identity);
            return identity;
        }

        internal ProcessIdentity IdentifyFromImage(ProcessSnapshot snapshot)
        {
            Interlocked.Increment(ref _identifyCount);
            lock (_gate)
                if (_known.IdentityOf((snapshot.Pid, snapshot.StartTimeUtc)) is { } known) return known;
            var identity = ProcessIdentity.FromImage(snapshot);
            Remember(identity);
            return identity;
        }

        private void Remember(ProcessIdentity identity)
        {
            lock (_gate) _known.Remember(identity);
        }

        internal void Forget(int pid)
        {
            lock (_gate) _known.Forget(pid);
        }

        /// <summary>The live parent that started before <paramref name="who"/> (not a newer process with a reused PID), identified.</summary>
        internal ProcessIdentity? IdentifyParent(ProcessIdentity who)
        {
            var parent = ProcessIdentity.Peek(who.ParentPid);
            return parent is null || parent.StartTimeUtc > who.StartTimeUtc ? null : Identify(parent, who.StartTimeUtc);
        }

        /// <summary>The pending of the live process with this PID (the same process, not a reused PID), if FABX froze it.</summary>
        internal PendingFreeze? PendingOf(int pid)
        {
            if (ProcessIdentity.StartTimeOf(pid) is not { } start) return null;
            return _state.Pending.LastOrDefault(p => p.Pid == pid && (p.StartTimeUtc - start).Duration() <= SameStartTolerance);
        }

        internal bool IsParentFrozen(ProcessIdentity who) => IsParentFrozen(who.ParentPid, who.StartTimeUtc);

        internal bool IsParentFrozen(int parentPid, DateTime childStartUtc)
        {
            var parent = ProcessIdentity.Peek(parentPid);
            if (parent is null || parent.StartTimeUtc > childStartUtc) return false;
            lock (_gate) return _known.IsFrozen((parent.Pid, parent.StartTimeUtc));
        }

        internal bool InScope(int pid) => _options.OnlyDescendantsOf is not { } root || IsDescendantOf(pid, root);

        /// <summary>
        /// Whether <paramref name="root"/> started <paramref name="pid"/>, directly or through others (the root
        /// itself does not count). Each link comes from the process watcher's tree or, for a start it has not
        /// reported yet, from the live process; every ancestor must have started before its child (PIDs get reused).
        /// </summary>
        private bool IsDescendantOf(int pid, int root)
        {
            var current = pid;
            DateTime? childStart = null;
            for (var depth = 0; depth < 64 && current > 4; depth++)
            {
                int parent;
                DateTime start;
                if (_core.Tree.TryGetParent(current, out var treeParent) && _core.Tree.TryGetStart(current, out var treeStart)) (parent, start) = (treeParent, treeStart);
                else if (ProcessIdentity.ParentOf(current) is { } live) (parent, start) = live;
                else return false;
                if (childStart is { } below && start > below + SameStartTolerance) return false;
                if (parent == root) return ProcessIdentity.StartTimeOf(root) is { } rootStart && rootStart <= start + SameStartTolerance;
                (current, childStart) = (parent, start);
            }
            return false;
        }
    }
}
