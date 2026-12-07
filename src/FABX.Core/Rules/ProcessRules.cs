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

        /// <summary>By exe name only: what matters is how it was launched, not whose copy it is.</summary>
        public static bool IsBrowser(FabxConfig config, ProcessIdentity who)
        {
            var exe = ExeName(who);
            return exe.Length > 0 && config.Browsers.Any(b => string.Equals(b, exe, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// The browser was opened to be driven by another program (remote debugging, headless, marionette):
        /// the way stealers get cookies past Chrome's app-bound encryption. Each flag counts only as a whole
        /// word: after the start, a space or a quote, and before the end, '=', a space or a quote. The
        /// browser's own child processes (<c>--type=</c>) never count.
        /// </summary>
        public static bool IsBrowserDebugLaunch(FabxConfig config, string? commandLine)
        {
            if (string.IsNullOrEmpty(commandLine) || commandLine!.IndexOf("--type=", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            foreach (var flag in config.BrowserDebugFlags)
            {
                for (var at = commandLine.IndexOf(flag, StringComparison.OrdinalIgnoreCase); at >= 0;
                     at = commandLine.IndexOf(flag, at + 1, StringComparison.OrdinalIgnoreCase))
                {
                    var end = at + flag.Length;
                    var startsWord = at == 0 || commandLine[at - 1] is ' ' or '"';
                    var endsWord = end == commandLine.Length || commandLine[end] is '=' or ' ' or '"';
                    if (startsWord && endsWord) return true;
                }
            }
            return false;
        }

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
