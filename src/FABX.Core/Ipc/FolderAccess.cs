using System;
using System.Collections.Generic;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Fabx.Core.Ipc
{
    public static class FolderAccess
    {
        private static readonly HashSet<string> Trusted = new(StringComparer.OrdinalIgnoreCase)
        {
            "S-1-5-18",                                                              // SYSTEM
            "S-1-5-32-544",                                                          // Administrators
            "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464",        // TrustedInstaller
        };

        private const FileSystemRights WriteRights =
            FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteExtendedAttributes |
            FileSystemRights.WriteAttributes | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles |
            FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership |
            (FileSystemRights)0x40000000 /* GenericWrite */ | (FileSystemRights)0x10000000 /* GenericAll */;

        /// <summary>
        /// The path with its 8.3 short names expanded, so it compares equal to the image paths Windows reports; the path itself when it
        /// does not exist or cannot be expanded.
        /// </summary>
        public static string LongPath(string path) => Native.NativeMethods.LongPath(path) ?? path;

        internal static bool IsTrustedSid(string sid) => Trusted.Contains(sid);

        /// <summary>
        /// True when nobody but SYSTEM, Administrators and TrustedInstaller can write, add, delete, change permissions or take
        /// ownership of the folder, of its parent (so it cannot be renamed and replaced), and of every folder and file inside it
        /// (dlls, configuration files, satellite folders), and when each of them is owned by one of those three. A link inside
        /// the folder, or an ACL that cannot be read, counts as false.
        /// </summary>
        public static bool OnlyAdminsCanWrite(string folder)
        {
            try
            {
                var dir = new DirectoryInfo(folder);
                if (!dir.Exists) return false;
                var parent = dir.Parent;
                if (parent != null && !ParentIsSafe(parent)) return false;
                return SafeTree(dir);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidOperationException || e is ArgumentException || e is NotSupportedException)
            {
                return false;
            }
        }

        /// <summary>The parent folder is not a link and is itself safe (so the trusted folder cannot be renamed and replaced).</summary>
        internal static bool ParentIsSafe(DirectoryInfo parent) => !IsLink(parent) && Safe(parent);

        private static bool SafeTree(DirectoryInfo dir)
        {
            if (IsLink(dir)) return false;
            if (!Safe(dir)) return false;
            foreach (var entry in dir.EnumerateFileSystemInfos())
            {
                if (IsLink(entry)) return false;
                if (entry is DirectoryInfo sub) { if (!SafeTree(sub)) return false; }
                else if (!Safe(entry)) return false;
            }
            return true;
        }

        private static bool Safe(FileSystemInfo entry)
        {
            FileSystemSecurity security = entry is DirectoryInfo d
                ? d.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner)
                : ((FileInfo)entry).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
            return SecurityIsSafe(security);
        }

        /// <summary>The owner is one of the three trusted SIDs and no rule gives a write right to anyone else.</summary>
        internal static bool SecurityIsSafe(FileSystemSecurity security)
        {
            var owner = security.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            if (owner == null || !IsTrustedSid(owner.Value)) return false;
            var rules = new List<FileSystemAccessRule>();
            foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier))) rules.Add(rule);
            return RulesAreSafe(rules);
        }

        /// <summary>
        /// A link: a symbolic link, junction or mount point (a reparse point whose tag is a name surrogate). Files that are only
        /// reparse points for compression or deduplication (WOF, dedup, CompactOS) are ordinary files. If the tag cannot be read,
        /// it counts as a link.
        /// </summary>
        internal static bool IsLink(FileSystemInfo entry)
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) == 0) return false;
            using var handle = Native.NativeMethods.CreateFile(entry.FullName, Native.NativeMethods.FILE_READ_ATTRIBUTES, Native.NativeMethods.FILE_SHARE_ALL,
                IntPtr.Zero, Native.NativeMethods.OPEN_EXISTING,
                Native.NativeMethods.FILE_FLAG_OPEN_REPARSE_POINT | Native.NativeMethods.FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
            if (handle.IsInvalid) return true;
            if (!Native.NativeMethods.GetFileInformationByHandleEx(handle, (int)Native.NativeMethods.FILE_ATTRIBUTE_TAG_INFO_CLASS, out var info,
                    System.Runtime.InteropServices.Marshal.SizeOf<Native.NativeMethods.FILE_ATTRIBUTE_TAG_INFO>())) return true;
            return (info.ReparseTag & Native.NativeMethods.IO_REPARSE_TAG_NAME_SURROGATE) != 0;
        }
        /// <summary>No allow rule that applies here gives a write right to a SID other than the three. Deny and inherit-only rules are ignored.</summary>
        internal static bool RulesAreSafe(IEnumerable<FileSystemAccessRule> rules)
        {
            foreach (var rule in rules)
            {
                if (rule.AccessControlType != AccessControlType.Allow) continue;
                if ((rule.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;
                if ((rule.FileSystemRights & WriteRights) == 0) continue;
                if (!IsTrustedSid(rule.IdentityReference.Value)) return false;
            }
            return true;
        }
    }
}
