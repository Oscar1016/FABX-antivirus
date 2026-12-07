using System;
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
        private static readonly Regex FabxFile = new Regex(@"^(state\.json(\.tmp)?|state\.corrupt-[0-9-]+\.json|history(\.[0-9])?\.jsonl)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static string DefaultStateDirectory =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FABX");

        /// <summary>
        /// Creates the folder (default %ProgramData%\FABX) and leaves only SYSTEM and Administrators with
        /// access, without inheriting anything. Refuses a folder that holds other files, so a mistaken
        /// path can never lock a person out of their own files.
        /// </summary>
        public static string EnsureStateDirectory(string path)
        {
            var full = Path.GetFullPath(path);
            if (Directory.Exists(full))
            {
                var foreign = Directory.EnumerateFileSystemEntries(full).Select(Path.GetFileName).FirstOrDefault(n => !FabxFile.IsMatch(n));
                if (foreign is not null)
                    throw new InvalidOperationException($"La carpeta de estado {full} contiene archivos que no son de FABX ({foreign}); no se cambian sus permisos.");
            }
            Directory.CreateDirectory(full);

            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
                security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            Directory.SetAccessControl(full, security);
            return full;
        }
    }
}
