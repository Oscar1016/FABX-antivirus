using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;

namespace Fabx.Service
{
    public static class ServiceDirectories
    {
        // What FABX keeps in its folder: anything else means the folder is someone's, not ours.
        private static readonly Regex FabxFile = new Regex(@"^(state\.json(\.tmp)?|state\.corrupt-[0-9-]+\.json|history(\.[0-9])?\.jsonl|quarantine)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>The program-file quarantine inside the state folder.</summary>
        public const string QuarantineFolderName = "quarantine";

        private static readonly SecurityIdentifier SystemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        private static readonly SecurityIdentifier AdministratorsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);

        public static string DefaultStateDirectory =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FABX");

        /// <summary>
        /// Creates the folder (default %ProgramData%\FABX), owned by Administrators, with only SYSTEM and
        /// Administrators allowed in and nothing inherited.
        /// <list type="bullet">
        /// <item>A folder holding other files is refused, so a mistaken path can never lock a person out of their own files.</item>
        /// <item>A junction or link is never followed: it is renamed aside and a real folder created.</item>
        /// <item>Any user can create folders in ProgramData: a folder (or a file in it) not owned by SYSTEM or
        /// Administrators may have been planted with a crafted state, so it is renamed aside too.</item>
        /// </list>
        /// </summary>
        public static string EnsureStateDirectory(string path) => EnsureStateDirectory(path, IsDefaultPath(path, DefaultStateDirectory));

        /// <param name="isDefault">True for the default folder (%ProgramData%\FABX): whatever a user planted there is renamed aside;
        /// a path a person pointed at (console mode, tests) is never moved for holding files, and a file there is refused.</param>
        internal static string EnsureStateDirectory(string path, bool isDefault)
        {
            var full = Path.GetFullPath(path).TrimEnd('\\');
            var isFile = File.Exists(full);
            var isDirectory = !isFile && Directory.Exists(full);
            var reparse = isDirectory && new DirectoryInfo(full).Attributes.HasFlag(FileAttributes.ReparsePoint);
            var foreign = isDirectory && !reparse ? ForeignEntry(full) : null;
            var trusted = isDirectory && !reparse && IsTrusted(full);
            switch (Decide(isDefault, isFile, isDirectory, reparse, foreign is not null, trusted))
            {
                case StateFolderAction.Refuse when isFile:
                    throw new InvalidOperationException($"{full} es un archivo, no una carpeta; FABX no lo mueve.");
                case StateFolderAction.Refuse:
                    throw new InvalidOperationException($"La carpeta de estado {full} contiene archivos que no son de FABX ({foreign}); no se cambian sus permisos.");
                case StateFolderAction.MoveAside:
                    MoveAside(full);
                    break;
            }
            Directory.CreateDirectory(full);

            var security = new DirectorySecurity();
            security.SetOwner(AdministratorsSid);
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            foreach (var sid in new[] { SystemSid, AdministratorsSid })
                security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            Directory.SetAccessControl(full, security);

            // Files already there go back to the folder's permissions (no explicit rules of their own).
            foreach (var file in Directory.GetFiles(full))
            {
                var fileSecurity = new FileSecurity();
                fileSecurity.SetOwner(AdministratorsSid);
                fileSecurity.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
                File.SetAccessControl(file, fileSecurity);
            }
            EnsureQuarantineDirectory(full);   // only now: never before the state folder itself is protected
            return full;
        }

        /// <summary>
        /// The quarantine folder's permissions (design 5.6: only administrators, nothing can be run from it): protected,
        /// SYSTEM and Administrators with everything except running files, inherited by what is stored in it. Nobody else.
        /// </summary>
        internal static DirectorySecurity QuarantineSecurity()
        {
            var security = new DirectorySecurity();
            security.SetOwner(AdministratorsSid);   // a folder planted by a user never keeps that user as its owner
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            foreach (var sid in new[] { SystemSid, AdministratorsSid })
                security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl & ~FileSystemRights.ExecuteFile, inherit, PropagationFlags.None, AccessControlType.Allow));
            return security;
        }

        /// <summary>Creates <c>quarantine</c> inside the (already protected) state folder with <see cref="QuarantineSecurity"/>, or puts those permissions on the one that is there.</summary>
        internal static string EnsureQuarantineDirectory(string stateDirectory)
        {
            var path = Path.Combine(stateDirectory, QuarantineFolderName);
            if (File.Exists(path) || (Directory.Exists(path) && new DirectoryInfo(path).Attributes.HasFlag(FileAttributes.ReparsePoint)))
                throw new InvalidOperationException($"{path} no es una carpeta normal; FABX no la usa.");
            if (Directory.Exists(path)) Directory.SetAccessControl(path, QuarantineSecurity());
            else Directory.CreateDirectory(path, QuarantineSecurity());
            return path;
        }

        public enum StateFolderAction { UseAsIs, MoveAside, Refuse }

        /// <summary>
        /// What to do with what is at the state path. Default folder: a file, a link, or a folder not owned by SYSTEM/Administrators is
        /// renamed aside whatever it holds (renaming changes nobody's permissions); only a trusted (admin-owned) folder with foreign files
        /// is refused. Explicit path: foreign files or a file are refused; a link or an untrusted folder holding only FABX's names moves aside.
        /// </summary>
        internal static StateFolderAction Decide(bool isDefault, bool isFile, bool isDirectory, bool reparse, bool hasForeign, bool trusted)
        {
            if (isFile) return isDefault ? StateFolderAction.MoveAside : StateFolderAction.Refuse;
            if (!isDirectory) return StateFolderAction.UseAsIs;
            if (reparse) return StateFolderAction.MoveAside;
            if (isDefault) return !trusted ? StateFolderAction.MoveAside : hasForeign ? StateFolderAction.Refuse : StateFolderAction.UseAsIs;
            if (hasForeign) return StateFolderAction.Refuse;
            return trusted ? StateFolderAction.UseAsIs : StateFolderAction.MoveAside;
        }

        internal static bool IsDefaultPath(string path, string defaultPath) =>
            string.Equals(Path.GetFullPath(path).TrimEnd('\\'), Path.GetFullPath(defaultPath).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

        /// <summary>The name of the first thing in the folder that FABX does not keep there, or null when it holds only FABX's files.</summary>
        internal static string? ForeignEntry(string folder) =>
            Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName).FirstOrDefault(n => !FabxFile.IsMatch(n));

        /// <summary>Whether the folder, its files and its quarantine belong to SYSTEM or Administrators (a user could have planted a crafted one).</summary>
        internal static bool IsTrusted(string folder)
        {
            try
            {
                if (!IsTrustedOwner(Directory.GetAccessControl(folder, AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)))) return false;
                foreach (var file in Directory.GetFiles(folder))
                {
                    if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)) return false;
                    if (!IsTrustedOwner(File.GetAccessControl(file, AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)))) return false;
                }
                return IsTrustedQuarantine(Path.Combine(folder, QuarantineFolderName));
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException or InvalidOperationException or IdentityNotMappedException)
            {
                return false;   // cannot even read who owns it: not ours
            }
        }

        // The quarantine, if there is one, must be a real folder owned by SYSTEM or Administrators with files owned by them:
        // FABX writes into it as SYSTEM, so a planted link or folder would redirect what it writes.
        private static bool IsTrustedQuarantine(string path)
        {
            if (File.Exists(path)) return false;
            if (!Directory.Exists(path)) return true;
            if (new DirectoryInfo(path).Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            if (!IsTrustedOwner(Directory.GetAccessControl(path, AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)))) return false;
            foreach (var file in Directory.GetFileSystemEntries(path))
            {
                if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)) return false;
                var owner = Directory.Exists(file)
                    ? Directory.GetAccessControl(file, AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier))
                    : File.GetAccessControl(file, AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier));
                if (!IsTrustedOwner(owner)) return false;
            }
            return true;
        }

        private static bool IsTrustedOwner(IdentityReference? owner) => owner is not null && (owner.Equals(SystemSid) || owner.Equals(AdministratorsSid));

        private static void MoveAside(string folder)
        {
            var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
            var target = $"{folder}.untrusted-{stamp}";
            for (var i = 1; Directory.Exists(target) || File.Exists(target); i++) target = $"{folder}.untrusted-{stamp}-{i}";
            if (File.Exists(folder)) { File.Move(folder, target); return; }
            Directory.Move(folder, target);   // on a junction this renames the link itself, never its target
        }
    }
}
