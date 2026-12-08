using System;
using System.Collections.Generic;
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
        /// the way stealers get cookies past Chrome's app-bound encryption. The command line is split the way
        /// Windows and the browsers do (<c>CommandLineToArgvW</c>), and a switch counts whatever its prefix
        /// (<c>--</c>, <c>-</c> or <c>/</c>, which Chromium all accepts) and with or without <c>=value</c>.
        /// The browser's own child processes carry a real <c>type</c> switch and never count; text inside an
        /// argument (a URL with "--type=" in it) is not a switch.
        /// </summary>
        public static bool IsBrowserDebugLaunch(FabxConfig config, string? commandLine)
        {
            if (string.IsNullOrWhiteSpace(commandLine)) return false;
            var flags = new HashSet<string>(config.BrowserDebugFlags.Select(SwitchName).Where(n => n.Length > 0), StringComparer.OrdinalIgnoreCase);
            var switches = SplitCommandLine(commandLine!).Skip(1).Select(SwitchName).Where(n => n.Length > 0).ToList();
            if (switches.Contains("type", StringComparer.OrdinalIgnoreCase)) return false;
            return switches.Any(flags.Contains);
        }

        // "--name=value", "-name" or "/name" → "name"; anything else (a URL, a path) → "".
        private static string SwitchName(string token)
        {
            var start = token.StartsWith("--", StringComparison.Ordinal) ? 2 : token.StartsWith("-", StringComparison.Ordinal) || token.StartsWith("/", StringComparison.Ordinal) ? 1 : 0;
            if (start == 0) return "";
            var end = token.IndexOf('=');
            return (end < 0 ? token.Substring(start) : token.Substring(start, end - start)).Trim();
        }

        private static IReadOnlyList<string> SplitCommandLine(string commandLine)
        {
            var argv = Native.NativeMethods.CommandLineToArgvW(commandLine, out var count);
            if (argv == IntPtr.Zero) return Array.Empty<string>();
            try
            {
                var result = new List<string>(count);
                for (var i = 0; i < count; i++)
                    result.Add(System.Runtime.InteropServices.Marshal.PtrToStringUni(System.Runtime.InteropServices.Marshal.ReadIntPtr(argv, i * IntPtr.Size)) ?? "");
                return result;
            }
            finally { Native.NativeMethods.LocalFree(argv); }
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
