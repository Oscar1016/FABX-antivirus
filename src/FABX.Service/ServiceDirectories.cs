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
        public static string EnsureStateDirectory(string path)
        {
            var full = Path.GetFullPath(path).TrimEnd('\\');
            if (Directory.Exists(full))
            {
                if (new DirectoryInfo(full).Attributes.HasFlag(FileAttributes.ReparsePoint))
                    MoveAside(full);
                else
                {
                    var foreign = Directory.EnumerateFileSystemEntries(full).Select(Path.GetFileName).FirstOrDefault(n => !FabxFile.IsMatch(n));
                    if (foreign is not null)
                        throw new InvalidOperationException($"La carpeta de estado {full} contiene archivos que no son de FABX ({foreign}); no se cambian sus permisos.");
                    if (!IsTrusted(full)) MoveAside(full);
                }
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
            return full;
        }

        private static bool IsTrusted(string folder)
        {
            try
            {
                if (!IsTrustedOwner(Directory.GetAccessControl(folder, AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)))) return false;
                foreach (var file in Directory.GetFiles(folder))
                {
                    if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)) return false;
                    if (!IsTrustedOwner(File.GetAccessControl(file, AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)))) return false;
                }
                return true;
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException or InvalidOperationException or IdentityNotMappedException)
            {
                return false;   // cannot even read who owns it: not ours
            }
        }

        private static bool IsTrustedOwner(IdentityReference? owner) => owner is not null && (owner.Equals(SystemSid) || owner.Equals(AdministratorsSid));

        private static void MoveAside(string folder)
        {
            var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
            var target = $"{folder}.untrusted-{stamp}";
            for (var i = 1; Directory.Exists(target) || File.Exists(target); i++) target = $"{folder}.untrusted-{stamp}-{i}";
            Directory.Move(folder, target);   // on a junction this renames the link itself, never its target
        }
    }
}
