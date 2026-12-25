using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Fabx.Core.Identity;
using Fabx.Core.Localization;
using Fabx.Core.State;

namespace Fabx.Core.Engine
{
    /// <summary>Small questions about processes and paths that every part of the engine asks.</summary>
    internal static class EngineText
    {
        public const int FreezeRank = EngineCore.FreezeRank;
        public static readonly int OwnPid = Process.GetCurrentProcess().Id;
        public static readonly TimeSpan SameStartTolerance = Fabx.Core.Freezing.ProcessFreezer.SameStartTolerance;
        public static bool SamePath(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        public static string ExeNameOf(string imagePath)
        {
            try { return Path.GetFileName(imagePath); }
            catch (ArgumentException) { return ""; }
        }

        public static object NameOf(PendingFreeze p) => NameOf(p.ImagePath, p.Pid);

        public static object NameOf(string imagePath, int pid) =>
            Path.GetFileName(imagePath) is { Length: > 0 } name ? name : Reasons.ProcessNumber.With(pid);

        public static ProcessIdentity IdentityOf(PendingFreeze p) =>
            new(p.Pid, 0, p.ImagePath, p.Sha256,
                new SignatureInfo(p.SignatureState ?? SignatureState.Unsigned, p.Signer),
                p.StartTimeUtc);

        /// <summary>Whether the pending's PID is still the process FABX froze (same start time, within a second).</summary>
        public static bool IsSameProcess(PendingFreeze p) =>
            ProcessIdentity.StartTimeOf(p.Pid) is { } live && (live - p.StartTimeUtc).Duration() <= SameStartTolerance;

        public static int SessionOf(int pid) => Fabx.Core.Native.NativeMethods.ProcessIdToSessionId((uint)pid, out var session) ? (int)session : -1;

        public static string? ResourceOf(SecurityEvent e) => e switch
        {
            DecoyOpened d => d.Path,
            GuardedFileOpened g => g.Path,
            _ => null,
        };

        /// <summary>With more entries than <paramref name="most"/>, the oldest go (a quarter of them, so it is not done every time).</summary>
        public static void DropOldest<TKey>(Dictionary<TKey, DateTime> seen, int most) where TKey : notnull
        {
            if (seen.Count <= most) return;
            foreach (var key in seen.OrderBy(entry => entry.Value).Take(seen.Count - most * 3 / 4).Select(entry => entry.Key).ToList()) seen.Remove(key);
        }
    }
}
