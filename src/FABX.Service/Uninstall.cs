using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Fabx.Core.Decoys;
using Fabx.Core.Freezing;
using Fabx.Core.Identity;
using Fabx.Core.Network;
using Fabx.Core.Processes;
using Fabx.Core.State;
using Fabx.Core.Watching;
using Microsoft.Diagnostics.Tracing.Session;

namespace Fabx.Service
{
    /// <summary>What <c>--uninstall-cleanup</c> does with the programs FABX froze that still wait for a decision.</summary>
    internal enum PendingAction { None, Resume, Close }

    /// <summary>
    /// What the cleanup needs from the machine. The defaults are the real thing; tests replace what they must not touch
    /// (the service check, the firewall group, the ETW sessions).
    /// </summary>
    internal sealed class CleanupOptions
    {
        public string StateFolder { get; set; } = ServiceDirectories.DefaultStateDirectory;
        public PendingAction Action { get; set; }
        public string FirewallGroup { get; set; } = WindowsFirewallQuarantine.DefaultGroup;
        public Func<bool> ServiceRunning { get; set; } = Program.ServiceIsRunning;
        public Func<bool> ConsoleRunning { get; set; } = Uninstall.ConsoleIsRunning;
        public Func<string, bool> IsTrustedFolder { get; set; } = ServiceDirectories.IsTrusted;
        public Func<int, DateTime, bool> Resume { get; set; } = ProcessFreezer.ResumeFully;
        public Func<int, DateTime, bool> Close { get; set; } = ProcessFreezer.Kill;
        /// <summary>Removes the group's rules, returns how many; throws when rules may be left.</summary>
        public Func<string, int> RemoveFirewallGroup { get; set; } = Uninstall.RemoveFirewallRules;
        /// <summary>The ETW sessions to stop. Null: FABX's own (see <see cref="Uninstall.SessionsToStop"/>).</summary>
        public Func<IReadOnlyList<string>>? ActiveSessions { get; set; }
        public Func<string, bool> StopSession { get; set; } = Uninstall.StopEtwSession;
    }

    /// <summary>The service's commands for the installer: <c>--pending</c> and <c>--uninstall-cleanup</c>.</summary>
    internal static class Uninstall
    {
        private static readonly TimeSpan SameStart = TimeSpan.FromSeconds(1);

        // ---- --pending ----

        /// <summary><c>--pending [--state &lt;folder&gt;]</c>: exit 0, a JSON array on the output.</summary>
        internal static int PendingCommand(string[] args) =>
            Pending(Program.ArgValue(args, "--state") ?? ServiceDirectories.DefaultStateDirectory, Console.Out, Console.Error);

        /// <summary>
        /// Writes a JSON array of the frozen programs that wait for a decision and are still the same process (pid, start time ±1 s):
        /// <c>[{"pid":…,"startTimeUtc":"…","imagePath":"…","name":"…","kind":"…"}]</c>. Only reads (what <see cref="StateStore.Load"/> does
        /// with a damaged file aside).
        /// </summary>
        internal static int Pending(string stateFolder, TextWriter output, TextWriter error)
        {
            var store = new StateStore(stateFolder);
            var state = store.Load();
            if (store.LastLoadError is { } problem) error.WriteLine(problem);
            var json = new StringBuilder("[");
            var first = true;
            foreach (var pending in LivePending(state))
            {
                if (!first) json.Append(',');
                first = false;
                var start = pending.StartTimeUtc.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(pending.StartTimeUtc, DateTimeKind.Utc) : pending.StartTimeUtc.ToUniversalTime();
                json.Append("{\"pid\":").Append(pending.Pid.ToString(CultureInfo.InvariantCulture))
                    .Append(",\"startTimeUtc\":").Append(Quote(start.ToString("o", CultureInfo.InvariantCulture)))
                    .Append(",\"imagePath\":").Append(Quote(pending.ImagePath))
                    .Append(",\"name\":").Append(Quote(SafeFileName(pending.ImagePath)))
                    .Append(",\"kind\":").Append(Quote(pending.Kind.ToString()))
                    .Append('}');
            }
            output.WriteLine(json.Append(']').ToString());
            return 0;
        }

        private static List<PendingFreeze> LivePending(FabxState state) =>
            state.Pending.Where(p => p is not null && p.Pid > 4 && ProcessIdentity.StartTimeOf(p.Pid) is { } start && (start - p.StartTimeUtc).Duration() <= SameStart)
                .GroupBy(p => (p.Pid, p.StartTimeUtc)).Select(g => g.First()).ToList();

        private static string SafeFileName(string path)
        {
            try { return Path.GetFileName(path) ?? ""; }
            catch (ArgumentException) { return path; }
        }

        private static string Quote(string? text)
        {
            var sb = new StringBuilder("\"");
            foreach (var c in text ?? "")
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case < ' ': sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture)); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.Append('"').ToString();
        }

        // ---- --uninstall-cleanup ----

        /// <summary>
        /// <c>--uninstall-cleanup (--resume|--close) [--state &lt;folder&gt;] [--firewall-group FABX-Test-…]</c>. Exit codes:
        /// 0 done, 1 something was left (or bad options), 2 the service or a console FABX is running.
        /// </summary>
        internal static int CleanupCommand(string[] args)
        {
            var resume = args.Contains("--resume", StringComparer.OrdinalIgnoreCase);
            var close = args.Contains("--close", StringComparer.OrdinalIgnoreCase);
            if (resume && close)
            {
                Console.Error.WriteLine("Elige una sola cosa: --resume (dejar seguir los programas congelados) o --close (cerrarlos)");
                return 1;
            }
            var group = Program.ArgValue(args, "--firewall-group") ?? WindowsFirewallQuarantine.DefaultGroup;
            if (!WindowsFirewallQuarantine.IsOwnGroup(group))
            {
                Console.Error.WriteLine($"--firewall-group solo admite {WindowsFirewallQuarantine.DefaultGroup} o un nombre que empiece por {WindowsFirewallQuarantine.TestGroupPrefix}");
                return 1;
            }
            using (var identity = WindowsIdentity.GetCurrent())
                if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                {
                    Console.Error.WriteLine("Ejecuta la limpieza como administrador");
                    return 1;
                }
            return Cleanup(new CleanupOptions
            {
                StateFolder = Program.ArgValue(args, "--state") ?? ServiceDirectories.DefaultStateDirectory,
                Action = resume ? PendingAction.Resume : close ? PendingAction.Close : PendingAction.None,
                FirewallGroup = group,
            }, Console.Out, Console.Error);
        }

        /// <summary>
        /// Leaves Windows as it was: the frozen programs (thawed or closed, always as the very process FABX froze), the intact decoys,
        /// the firewall group, FABX's own ETW sessions, the state folder. Every step runs even if an earlier one failed;
        /// what was left is listed at the end.
        /// </summary>
        internal static int Cleanup(CleanupOptions o, TextWriter output, TextWriter error)
        {
            if (o.ServiceRunning())
            {
                error.WriteLine("Para el servicio FABX antes de limpiar: sigue vigilando y volvería a congelar programas");
                return 2;
            }
            if (o.ConsoleRunning())
            {
                error.WriteLine("Hay otro FABX en modo consola en marcha: ciérralo antes de limpiar, para no quitarle sus sesiones de vigilancia");
                return 2;
            }

            var left = new List<string>();
            var folder = Path.GetFullPath(o.StateFolder).TrimEnd('\\');
            var isLink = false;
            string? refused = null;
            FabxState? state = null;
            try
            {
                if (folder.Length <= 3) refused = $"{folder} no es una carpeta de estado de FABX";
                else if (Directory.Exists(folder))
                {
                    if (new DirectoryInfo(folder).Attributes.HasFlag(FileAttributes.ReparsePoint)) isLink = true;   // never read through a link
                    else if (ServiceDirectories.ForeignEntry(folder) is { } foreign) refused = $"La carpeta {folder} contiene archivos que no son de FABX ({foreign}): no se toca";
                    else if (!o.IsTrustedFolder(folder)) refused = $"La carpeta {folder} no es de confianza (no es de SYSTEM o Administradores): no se lee ni se borra";
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                refused = $"No se puede comprobar la carpeta {folder}: {e.Message}";
            }
            if (refused is null && !isLink && Directory.Exists(folder))
            {
                var store = new StateStore(folder);
                state = store.Load();
                if (store.LastLoadError is { } problem) error.WriteLine(problem);
            }

            var live = state is null ? new List<PendingFreeze>() : LivePending(state);
            if (live.Count > 0 && o.Action == PendingAction.None)
            {
                error.WriteLine($"Hay {live.Count} programa(s) congelado(s) esperando. Elige --resume (dejarlos seguir) o --close (cerrarlos); no se ha hecho nada");
                return 1;
            }
            if (refused is not null) left.Add(refused);
            if (isLink) output.WriteLine($"La carpeta de estado {folder} es un enlace: solo se quita el enlace, nunca lo que hay detrás");

            // 1. Programs waiting for a decision.
            if (live.Count > 0)
            {
                var done = 0;
                foreach (var pending in live)
                {
                    var label = $"{SafeFileName(pending.ImagePath)} (PID {pending.Pid})";
                    try
                    {
                        if (o.Action == PendingAction.Resume ? o.Resume(pending.Pid, pending.StartTimeUtc) : o.Close(pending.Pid, pending.StartTimeUtc)) done++;
                        else left.Add(o.Action == PendingAction.Resume ? $"No se pudo reanudar {label}" : $"No se pudo cerrar {label}");
                    }
                    catch (Exception e) when (e is not OutOfMemoryException) { left.Add($"{label}: {e.Message}"); }
                }
                output.WriteLine(o.Action == PendingAction.Resume ? $"Reanudados: {done}" : $"Cerrados: {done}");
            }

            // 2. Decoys FABX made and that are still intact.
            if (state is not null)
            {
                try
                {
                    var report = DecoyPlanter.RetireAll(state);
                    output.WriteLine($"Cebos retirados: {report.Removed.Count}");
                    foreach (var path in report.LeftAlone)
                    {
                        output.WriteLine($"Se deja (no es de FABX o cambió): {path}");
                        left.Add($"Cebo que se deja: {path}");
                    }
                }
                catch (Exception e) when (e is not OutOfMemoryException) { left.Add($"No se pudieron retirar los cebos: {e.Message}"); }
            }

            // 3. Firewall rules of the group.
            try { output.WriteLine($"Reglas del firewall quitadas: {o.RemoveFirewallGroup(o.FirewallGroup)}"); }
            catch (Exception e) when (e is not OutOfMemoryException) { left.Add($"Reglas del firewall (grupo {o.FirewallGroup}): {e.Message}"); }

            // 4. FABX's own ETW sessions.
            try
            {
                var names = o.ActiveSessions is { } custom ? custom() : SessionsToStop(TraceEventSession.GetActiveSessionNames(), o.ConsoleRunning());
                var stopped = 0;
                foreach (var name in names)
                {
                    try
                    {
                        if (o.StopSession(name)) stopped++;
                        else left.Add($"Sesión de vigilancia que no se pudo parar: {name}");
                    }
                    catch (Exception e) when (e is not OutOfMemoryException) { left.Add($"Sesión de vigilancia {name}: {e.Message}"); }
                }
                output.WriteLine($"Sesiones de vigilancia paradas: {stopped}");
            }
            catch (Exception e) when (e is not OutOfMemoryException) { left.Add($"No se pudieron listar las sesiones de vigilancia: {e.Message}"); }

            // 5. The state folder, quarantine included (a link is removed itself, never followed).
            if (refused is null && (isLink || Directory.Exists(folder)))
            {
                var failures = new List<string>();
                try
                {
                    if (isLink) Directory.Delete(folder, false);
                    else DeleteTree(folder, failures);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failures.Add($"{folder}: {e.Message}"); }
                if (failures.Count == 0) output.WriteLine("Carpeta de estado borrada");
                else left.AddRange(failures.Select(f => $"Carpeta de estado, no se pudo borrar: {f}"));
            }

            if (left.Count == 0)
            {
                output.WriteLine("Listo: no queda nada de FABX");
                return 0;
            }
            output.WriteLine("Se ha dejado:");
            foreach (var item in left) output.WriteLine($"  {item}");
            return 1;
        }

        /// <summary>
        /// FABX's ETW sessions among the active ones: the service's own two, and the console mode's (<c>FABX-Console-*</c>)
        /// only when no console FABX runs (they would be its sessions). Anything else, such as a test's, is never ours to stop.
        /// </summary>
        internal static IReadOnlyList<string> SessionsToStop(IEnumerable<string> active, bool consoleRunning) =>
            active.Where(n => n == FileOpenWatcher.DefaultSessionName || n == ProcessStartWatcher.DefaultSessionName
                              || (!consoleRunning && n.StartsWith("FABX-Console-", StringComparison.Ordinal))).ToList();

        /// <summary>A console FABX holds <see cref="Program.ConsoleMutexName"/> while it runs (it exists only while somebody holds it).</summary>
        internal static bool ConsoleIsRunning()
        {
            try
            {
                if (!Mutex.TryOpenExisting(Program.ConsoleMutexName, out var mutex)) return false;
                mutex.Dispose();
                return true;
            }
            catch (UnauthorizedAccessException) { return true; }   // it exists, with rights this process lacks
        }

        internal static int RemoveFirewallRules(string group)
        {
            var firewall = new WindowsFirewallQuarantine(group);
            var removed = firewall.RemoveAll();
            // RemoveAll answers 0 both when nothing was there and when the firewall could not be read: look again.
            if (firewall.BlockedPaths() is not { Count: 0 }) throw new InvalidOperationException("quedan reglas del grupo o no se pudo leer el firewall (¿sin administrador?)");
            return removed;
        }

        internal static bool StopEtwSession(string name)
        {
            using var session = TraceEventSession.GetActiveSession(name);
            if (session is null) return true;
            session.Stop();
            return true;
        }

        /// <summary>
        /// Deletes the folder and everything in it. A link (junction or symbolic link) is deleted itself and never entered, so
        /// nothing outside the folder can be deleted through it. What could not be deleted goes into <paramref name="failures"/>.
        /// </summary>
        internal static void DeleteTree(string directory, List<string> failures)
        {
            List<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(directory).EnumerateFileSystemInfos().ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failures.Add($"{directory}: {e.Message}"); return; }
            foreach (var entry in entries)
            {
                try
                {
                    var attributes = entry.Attributes;
                    var isDirectory = attributes.HasFlag(FileAttributes.Directory);
                    if (isDirectory && !attributes.HasFlag(FileAttributes.ReparsePoint)) { DeleteTree(entry.FullName, failures); continue; }
                    if (attributes.HasFlag(FileAttributes.ReadOnly)) entry.Attributes = attributes & ~FileAttributes.ReadOnly;
                    if (isDirectory) Directory.Delete(entry.FullName, false);   // a link to a folder: removes the link only
                    else File.Delete(entry.FullName);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failures.Add($"{entry.FullName}: {e.Message}"); }
            }
            try { Directory.Delete(directory, false); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failures.Add($"{directory}: {e.Message}"); }
        }
    }
}
