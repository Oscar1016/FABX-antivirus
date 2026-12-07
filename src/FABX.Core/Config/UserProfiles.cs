using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;

namespace Fabx.Core.Config
{
    /// <param name="Sid">The account's SID (S-1-5-21-...).</param>
    /// <param name="ProfileDir">The profile folder, e.g. C:\Users\José Núñez.</param>
    public sealed record UserProfile(string Sid, string ProfileDir);

    /// <summary>
    /// The real user profiles on this PC. The service runs as SYSTEM, whose %APPDATA% is not any
    /// person's, so paths are resolved once per profile listed here.
    /// </summary>
    public static class UserProfiles
    {
        private const string ProfileListKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList";

        /// <summary>Local and domain user accounts (S-1-5-21-*) whose profile folder exists. Never throws.</summary>
        public static IReadOnlyList<UserProfile> Enumerate()
        {
            var result = new List<UserProfile>();
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var list = hklm.OpenSubKey(ProfileListKey);
                if (list is null) return result;
                foreach (var sid in list.GetSubKeyNames())
                {
                    // "S-1-5-21-...bak" keys are Windows' backups of a damaged profile entry.
                    if (!sid.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase) || sid.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        using var key = list.OpenSubKey(sid);
                        if (key?.GetValue("ProfileImagePath") is not string dir || dir.Length == 0) continue;
                        dir = Path.GetFullPath(Environment.ExpandEnvironmentVariables(dir));
                        if (Directory.Exists(dir)) result.Add(new UserProfile(sid, dir));
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException) { }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
            return result;
        }
    }
}
