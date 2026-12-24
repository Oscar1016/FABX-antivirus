using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Fabx.Core.Freezing;
using Fabx.Core.Identity;
using Fabx.Core.Localization;
using Fabx.Core.Network;
using Fabx.Core.Quarantine;

namespace Fabx.Core.Engine
{
    /// <param name="Who">The process; null for FABX's own problems (broken configuration, damaged state...).</param>
    /// <param name="Resource">The decoy or guarded file involved, if any.</param>
    public sealed record EngineAlert(Verdict Verdict, string Reason, ProcessIdentity? Who, string? Resource, DateTime TimeUtc)
    {
        /// <summary>An alert from the message catalog: <see cref="Reason"/> is its Spanish text; the code and arguments let the tray translate it.</summary>
        public EngineAlert(Verdict verdict, ReasonText reason, ProcessIdentity? who, string? resource, DateTime timeUtc)
            : this(verdict, reason.Es, who, resource, timeUtc)
        {
            Code = reason.Code;
            Args = reason.Args;
        }

        public string? Code { get; init; }
        public string[]? Args { get; init; }
    }

    /// <summary>What became of a network quarantine.</summary>
    public enum NetworkQuarantineResult
    {
        /// <summary>The program has no internet.</summary>
        Blocked,
        /// <summary>The rule exists, but the firewall is off or a policy ignores it: the program still has internet.</summary>
        NotEnforcing,
        /// <summary>The rule could not be created.</summary>
        Failed,
        /// <summary>This FABX has no network quarantine.</summary>
        Unavailable,
    }

    /// <summary>What the engine does to the outside world. Tests replace it; implementations must not throw.</summary>
    public interface IEngineActions
    {
        /// <summary>
        /// Freezes the processes, each only if it is still the process that started at its start time; true when the first one (the culprit)
        /// was frozen. If it was not, nothing else is frozen.
        /// </summary>
        bool Freeze(IReadOnlyList<ProcessKey> processes);

        /// <summary>
        /// Of the processes FABX froze, the ones that something woke: the same live process (start time) with a thread that runs. Any other
        /// program of the same user can undo a suspension. One that is gone or cannot be told is not in the answer.
        /// </summary>
        IReadOnlyCollection<ProcessKey> RunningAgain(IReadOnlyList<ProcessKey> frozen);

        /// <summary>Thaws a process frozen while it was being identified, when the decision says it may go on.</summary>
        bool Resume(int pid);

        /// <summary>Thaws a process whatever its suspend counts (a decision to let it go on), only if it started at <paramref name="startUtc"/>.</summary>
        bool ResumeFully(int pid, DateTime startUtc);

        /// <summary>Ends a process (a decision to close it), only if it started at <paramref name="startUtc"/>. Never a protected process.</summary>
        bool Kill(int pid, DateTime startUtc);

        /// <summary>Moves a program file (the SHA-256 noted when it was seen) to the file quarantine.</summary>
        FileQuarantineOutcome QuarantineFile(string path, string sha256);

        /// <summary>Cuts the open TCP connections of one process (IPv4) and says how many; no rule, so other copies of the program keep their internet.</summary>
        int CutConnections(int pid);

        /// <summary>Takes the program off the internet and says whether it worked; the engine words the alert from that.</summary>
        NetworkQuarantineResult QuarantineNetwork(ProcessIdentity who);

        /// <summary>Gives the program its internet back (removes its firewall rule); false when there was no rule or it could not be removed.</summary>
        bool Unblock(string imagePath);

        /// <summary>The program paths that have a firewall rule of FABX (empty without a network quarantine); null when the firewall could not be asked.</summary>
        IReadOnlyList<string>? BlockedPaths();

        /// <summary>Every decision except Ignore, and FABX's own problems.</summary>
        void Alert(EngineAlert alert);

        /// <summary>The actions' part of the periodic self-check (orphan firewall rules, firewall state). It returns what to say; the engine
        /// writes it, so it reaches the tray too.</summary>
        /// <param name="runningQuarantined">Image paths of quarantined programs still running: their rules stay.</param>
        IReadOnlyList<EngineAlert> SelfCheck(IReadOnlyCollection<string> runningQuarantined);
    }

    /// <summary>Freezes with <see cref="ProcessFreezer"/>, quarantines with the firewall, and writes everything to the history.</summary>
    public sealed class DefaultEngineActions : IEngineActions
    {
        private readonly History _history;
        private readonly INetworkQuarantine? _network;
        private readonly string? _quarantineDirectory;
        private readonly FrozenWatch _frozenWatch = new();
        private bool? _lastEnforcing;

        /// <param name="network">Null: the network quarantine is not available (it is only recorded).</param>
        /// <param name="quarantineDirectory">Where program files are moved; null: the file quarantine is not available.</param>
        public DefaultEngineActions(History history, INetworkQuarantine? network = null, string? quarantineDirectory = null)
        {
            _history = history;
            _network = network;
            _quarantineDirectory = quarantineDirectory;
        }

        public bool Freeze(IReadOnlyList<ProcessKey> processes)
        {
            // If the culprit itself is refused (explorer, a critical process) its children are left alone:
            // freezing everything the user launched from the desktop would be worse than the threat.
            if (processes.Count == 0 || !ProcessFreezer.Suspend(processes[0].Pid, processes[0].StartUtc)) return false;
            foreach (var process in processes.Skip(1)) ProcessFreezer.Suspend(process.Pid, process.StartUtc);
            return true;
        }

        public IReadOnlyCollection<ProcessKey> RunningAgain(IReadOnlyList<ProcessKey> frozen) => _frozenWatch.RunningAgain(frozen);

        public bool Resume(int pid) => ProcessFreezer.Resume(pid);

        public bool ResumeFully(int pid, DateTime startUtc) => ProcessFreezer.ResumeFully(pid, startUtc);

        public bool Kill(int pid, DateTime startUtc) => ProcessFreezer.Kill(pid, startUtc);

        public FileQuarantineOutcome QuarantineFile(string path, string sha256) =>
            _quarantineDirectory is null ? new FileQuarantineOutcome(QuarantineFileResult.Failed) : FileQuarantine.Move(path, sha256, _quarantineDirectory);

        public bool Unblock(string imagePath) => _network is not null && _network.Unblock(imagePath);

        public IReadOnlyList<string>? BlockedPaths() => _network is null ? Array.Empty<string>() : _network.BlockedPaths();

        public int CutConnections(int pid) => TcpConnections.CutIPv4(pid);

        public NetworkQuarantineResult QuarantineNetwork(ProcessIdentity who)
        {
            if (_network is null) return NetworkQuarantineResult.Unavailable;
            // The rule stays even when the firewall is off: it applies as soon as it is back. FABX never turns it on itself.
            var result = !_network.Block(who.ImagePath, who.Sha256) ? NetworkQuarantineResult.Failed
                : _network.IsEnforcing() ? NetworkQuarantineResult.Blocked
                : NetworkQuarantineResult.NotEnforcing;
            var cut = TcpConnections.CutIPv4(who.Pid);
            if (cut > 0)
                Alert(new EngineAlert(Verdict.LogOnly, Reasons.ConnectionsCut.With(cut, Path.GetFileName(who.ImagePath)), who, null, DateTime.UtcNow));
            return result;
        }

        public IReadOnlyList<EngineAlert> SelfCheck(IReadOnlyCollection<string> runningQuarantined)
        {
            if (_network is null) return Array.Empty<EngineAlert>();
            var alerts = new List<EngineAlert>();
            var inUse = new HashSet<string>(runningQuarantined, StringComparer.OrdinalIgnoreCase);
            var removed = _network.RemoveOrphans(inUse.Contains);
            if (removed > 0)
                alerts.Add(new EngineAlert(Verdict.LogOnly, Reasons.OrphanRules.With(removed), null, null, DateTime.UtcNow));
            ReportEnforcementChange(_network.IsEnforcing(), alerts);
            return alerts;
        }

        // A firewall turned off (or taken over) after the rules were made is said once, and so is its return.
        private void ReportEnforcementChange(bool enforcing, List<EngineAlert> alerts)
        {
            var quarantined = _network!.BlockedPaths()?.Count ?? 0;   // unknown: nothing to say now
            if (quarantined == 0) return;
            if (_lastEnforcing == enforcing) return;
            if (!enforcing)
                alerts.Add(new EngineAlert(Verdict.AlertOnly, Reasons.FirewallOff.With(quarantined), null, null, DateTime.UtcNow));
            else if (_lastEnforcing == false)
                alerts.Add(new EngineAlert(Verdict.LogOnly, Reasons.FirewallBack.With(), null, null, DateTime.UtcNow));
            _lastEnforcing = enforcing;
        }

        public void Alert(EngineAlert alert)
        {
            try { _history.Append(alert); }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { /* a full disk must not stop the protection */ }
        }
    }
}
