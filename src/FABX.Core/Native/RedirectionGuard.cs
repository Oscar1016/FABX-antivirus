using static Fabx.Core.Native.NativeMethods;

namespace Fabx.Core.Native
{
    /// <summary>
    /// Windows' Redirection Guard: the process stops following folder junctions made by standard users. FABX
    /// runs as SYSTEM and reads files in the users' folders (attributes, hashes, oplocks); without it a user could
    /// point one of those folders at a file only administrators may reach. Junctions made by administrators
    /// (Windows' own, such as "Application Data") still work.
    /// </summary>
    public static class RedirectionGuard
    {
        /// <summary>Turns it on for this process, for good. False if this Windows does not offer it.</summary>
        public static bool Enable()
        {
            var policy = new PROCESS_MITIGATION_REDIRECTION_TRUST_POLICY { Flags = RedirectionTrustEnforce };
            return SetProcessMitigationPolicy(ProcessRedirectionTrustPolicy, ref policy, sizeof(uint));
        }
    }
}
