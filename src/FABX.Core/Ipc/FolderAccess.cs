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
        /// True when nobody but SYSTEM, Administrators and TrustedInstaller can write, add, delete or change permissions or
        /// owner in the folder and in each <c>FABX.*.exe</c> inside it. An ACL that cannot be read counts as false.
        /// </summary>
        public static bool OnlyAdminsCanWrite(string folder)
        {
            try
            {
                var dir = new DirectoryInfo(folder);
                if (!dir.Exists) return false;
                if (!Safe(dir.GetAccessControl(AccessControlSections.Access))) return false;
                foreach (var file in dir.GetFiles("FABX.*.exe", SearchOption.TopDirectoryOnly))
                    if (!Safe(file.GetAccessControl(AccessControlSections.Access))) return false;
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidOperationException || e is ArgumentException || e is PlatformNotSupportedException)
            {
                return false;
            }
        }

        private static bool Safe(FileSystemSecurity security)
        {
            foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType != AccessControlType.Allow) continue;
                if ((rule.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;
                if ((rule.FileSystemRights & WriteRights) == 0) continue;
                if (!Trusted.Contains(rule.IdentityReference.Value)) return false;
            }
            return true;
        }
    }
}
