using System;
using System.Collections.Generic;

namespace Fabx.Core.Network
{
    /// <summary>
    /// Layer 3: programs without internet. One rule per program path, all in FABX's own group.
    /// No method throws: a failure is false or 0.
    /// </summary>
    public interface INetworkQuarantine
    {
        /// <summary>True when the rules really apply: the firewall is on in every active profile and no policy overrides it.</summary>
        bool IsEnforcing();

        /// <summary>Blocks every outgoing connection of the program. Idempotent.</summary>
        bool Block(string imagePath, string sha256);

        bool Unblock(string imagePath);

        /// <summary>The paths with a rule; null when the firewall could not be asked (unknown: not the same as no rules).</summary>
        IReadOnlyList<string>? BlockedPaths();

        /// <summary>
        /// Removes the rules of programs that no longer exist: missing at this call and at the one before (an
        /// update replaces a file for a moment), and not still running (a program can rename or delete its own
        /// exe to lose its rule). Returns how many.
        /// </summary>
        /// <param name="stillInUse">True for a path that a quarantined program still running was started from.</param>
        int RemoveOrphans(Func<string, bool>? stillInUse = null);

        /// <summary>Removes every rule of the group (uninstall, tests); returns how many.</summary>
        int RemoveAll();
    }
}
