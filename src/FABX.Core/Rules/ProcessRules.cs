using System;
using System.IO;
using System.Linq;
using Fabx.Core.Config;
using Fabx.Core.Identity;

namespace Fabx.Core.Rules
{
    public static class ProcessRules
    {
        /// <summary>
        /// Same exe name, a valid signature, and that signer. An invalid signature counts as none, and an
        /// empty signer in the configuration never matches (it must not mean "anyone who signs").
        /// </summary>
        public static bool Matches(ProcessMatch m, ProcessIdentity who) => Matches(m.ExeName, m.Signer, who);

        /// <summary>Whether the process is one of the programs allowed to read this guarded file.</summary>
        public static bool IsOwner(GuardedFileSpec spec, ProcessIdentity who) => spec.Owners.Any(o => Matches(o.ExeName, o.Signer, who));

        /// <summary>The real application of a decoy (same check as <see cref="IsOwner"/>): it gets the decoy retired, not frozen.</summary>
        public static bool IsDecoyOwner(DecoySpec spec, ProcessIdentity who) => spec.Owners.Any(o => Matches(o.ExeName, o.Signer, who));

        /// <summary>By exe name only: a renamed or unsigned copy of a script host is just as suspect.</summary>
        public static bool IsScriptHost(FabxConfig config, ProcessIdentity who)
        {
            var exe = ExeName(who);
            return exe.Length > 0 && config.ScriptHosts.Any(s => string.Equals(s, exe, StringComparison.OrdinalIgnoreCase));
        }

        internal static string ExeName(ProcessIdentity who)
        {
            try { return Path.GetFileName(who.ImagePath) ?? ""; }
            catch (ArgumentException) { return ""; }
        }

        private static bool Matches(string exeName, string signer, ProcessIdentity who) =>
            who.Signature.State == SignatureState.Valid
            && !string.IsNullOrEmpty(signer)
            && string.Equals(who.Signature.Signer, signer, StringComparison.OrdinalIgnoreCase)
            && string.Equals(ExeName(who), exeName, StringComparison.OrdinalIgnoreCase);
    }
}
