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

        IReadOnlyList<string> BlockedPaths();

        /// <summary>Removes the rules of programs that no longer exist; returns how many.</summary>
        int RemoveOrphans();

        /// <summary>Removes every rule of the group (uninstall, tests); returns how many.</summary>
        int RemoveAll();
    }
}
