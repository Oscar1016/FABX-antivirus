using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Fabx.Core.Freezing;
using Fabx.Core.Identity;
using Fabx.Core.Network;

namespace Fabx.Core.Engine
{
    /// <param name="Who">The process; null for FABX's own problems (broken configuration, damaged state...).</param>
    /// <param name="Resource">The decoy or guarded file involved, if any.</param>
    public sealed record EngineAlert(Verdict Verdict, string Reason, ProcessIdentity? Who, string? Resource, DateTime TimeUtc);

    /// <summary>What the engine does to the outside world. Tests replace it; implementations must not throw.</summary>
    public interface IEngineActions
    {
        /// <summary>Freezes the processes; true when the first one (the culprit) was frozen. If it was not, nothing else is frozen.</summary>
        bool Freeze(IReadOnlyList<int> pids);

        /// <summary>Thaws a process frozen while it was being identified, when the decision says it may go on.</summary>
        bool Resume(int pid);

        /// <summary>Takes the program off the internet. The engine records the decision itself; this records only problems and extras.</summary>
        void QuarantineNetwork(ProcessIdentity who);

        /// <summary>Every decision except Ignore, and FABX's own problems.</summary>
        void Alert(EngineAlert alert);

        /// <summary>The actions' part of the periodic self-check (orphan firewall rules).</summary>
        void SelfCheck();
    }

    /// <summary>Freezes with <see cref="ProcessFreezer"/>, quarantines with the firewall, and writes everything to the history.</summary>
    public sealed class DefaultEngineActions : IEngineActions
    {
        private readonly History _history;
        private readonly INetworkQuarantine? _network;

        /// <param name="network">Null: the network quarantine is not available (it is only recorded).</param>
        public DefaultEngineActions(History history, INetworkQuarantine? network = null)
        {
            _history = history;
            _network = network;
        }

        public bool Freeze(IReadOnlyList<int> pids)
        {
            // If the culprit itself is refused (explorer, a critical process) its children are left alone:
            // freezing everything the user launched from the desktop would be worse than the threat.
            if (pids.Count == 0 || !ProcessFreezer.Suspend(pids[0])) return false;
            foreach (var pid in pids.Skip(1)) ProcessFreezer.Suspend(pid);
            return true;
        }

        public bool Resume(int pid) => ProcessFreezer.Resume(pid);

        public void QuarantineNetwork(ProcessIdentity who)
        {
            if (_network is null)
            {
                Alert(new EngineAlert(Verdict.LogOnly, "cuarentena de red no disponible", who, null, DateTime.UtcNow));
                return;
            }
            var exe = Path.GetFileName(who.ImagePath);
            if (!_network.Block(who.ImagePath, who.Sha256))
                Alert(new EngineAlert(Verdict.AlertOnly, $"no se pudo crear la regla del firewall para {exe}", who, null, DateTime.UtcNow));
            else if (!_network.IsEnforcing())
                // The rule exists and will apply when the firewall is back; FABX never turns the firewall on itself.
                Alert(new EngineAlert(Verdict.AlertOnly, $"el firewall de Windows está apagado o lo controla otro programa: {exe} no queda sin internet", who, null, DateTime.UtcNow));
            var cut = TcpConnections.CutIPv4(who.Pid);
            if (cut > 0)
                Alert(new EngineAlert(Verdict.LogOnly, $"cortadas {cut} conexiones de {exe}", who, null, DateTime.UtcNow));
        }

        public void SelfCheck()
        {
            if (_network is null) return;
            var removed = _network.RemoveOrphans();
            if (removed > 0)
                Alert(new EngineAlert(Verdict.LogOnly, $"quitadas {removed} reglas del firewall de programas que ya no existen", null, null, DateTime.UtcNow));
        }

        public void Alert(EngineAlert alert)
        {
            try { _history.Append(alert); }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { /* a full disk must not stop the protection */ }
        }
    }
}
