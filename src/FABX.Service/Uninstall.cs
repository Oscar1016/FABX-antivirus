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
        /// <summary>Takes <c>Global\FABX-Console</c> for the whole cleanup, so no console FABX starts meanwhile; null when one runs (or holds it).</summary>
        public Func<IDisposable?> TakeConsoleLock { get; set; } = Program.TakeConsoleMutex;
        /// <summary>Whether a FABX.Service.exe other than this process is running (a console FABX).</summary>
        public Func<bool> OtherFabxRunning { get; set; } = Uninstall.OtherFabxProcessRuns;
        public Func<bool> IsElevated { get; set; } = Uninstall.IsAdministrator;
        public Func<string, bool> IsTrustedFolder { get; set; } = ServiceDirectories.IsTrusted;
        public Func<int, DateTime, bool> Resume { get; set; } = ProcessFreezer.ResumeFully;
        public Func<int, DateTime, bool> Close { get; set; } = ProcessFreezer.Kill;
        /// <summary>Removes the group's rules, returns how many; throws when rules may be left.</summary>
        public Func<string, int> RemoveFirewallGroup { get; set; } = Uninstall.RemoveFirewallRules;
        /// <summary>The ETW sessions to stop. Null: FABX's own (see <see cref="Uninstall.SessionsToStop"/>).</summary>
        public Func<IReadOnlyList<string>>? ActiveSessions { get; set; }
        public Func<string, bool> StopSession { get; set; } = Uninstall.StopEtwSession;
    }

    /// <summary>What a process is, for "is this another real FABX": only an elevated or SYSTEM process can be one.</summary>
    public enum ProcessTrust { Standard, Elevated, System, CannotOpen }

    /// <summary>The service's commands for the installer: <c>--pending</c> and <c>--uninstall-cleanup</c>.</summary>
    internal static class Uninstall
    {
        private static readonly TimeSpan SameStart = TimeSpan.FromSeconds(1);

        // ---- --pending ----

        /// <summary><c>--pending [--state &lt;folder&gt;]</c>: exit 0 with a JSON array, 3 when it cannot know.</summary>
        internal static int PendingCommand(string[] args)
        {
            if (MissingValue(args, "--state") is { } missing) { Console.Error.WriteLine(missing); return 1; }
            return Pending(Program.ArgValue(args, "--state") ?? ServiceDirectories.DefaultStateDirectory, Console.Out, Console.Error, IsAdministrator());
        }

        /// <summary>
        /// Writes a JSON array of the frozen programs that wait for a decision and are still the same process (pid, start time ±1 s):
        /// <c>[{"pid":…,"startTimeUtc":"…","imagePath":"…","name":"…","kind":"…"}]</c>, plain ASCII. Only reads: nothing is moved or written, not
        /// even a damaged state file. Exit 0 only when the state was read: 3 (and a Spanish line on the
        /// error output, nothing on the output) when it cannot know: not an administrator, a folder that cannot be read, a damaged state file.
        /// An empty array is never a guess.
        /// </summary>
        internal static int Pending(string stateFolder, TextWriter output, TextWriter error, bool elevated)
        {
            if (!elevated)
            {
                error.WriteLine("No se puede saber qué programas esperan sin ser administrador: ejecuta esta orden como administrador");
                return 3;
            }
            FabxState state;
            try
            {
                var folder = Path.GetFullPath(stateFolder);
                if (!ReadState(folder, out var read, out var problem))
                {
                    error.WriteLine($"No se puede saber qué programas esperan: {problem}");
                    return 3;
                }
                state = read ?? new FabxState();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                error.WriteLine($"No se puede saber qué programas esperan: la carpeta de estado no se puede leer ({e.Message})");
                return 3;
            }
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

        /// <summary>
        /// Reads the state folder without changing anything (see <see cref="StateStore.TryReadOnly"/>). False, with a Spanish reason,
        /// when FABX cannot know what it froze or created: the folder cannot be listed, state.json cannot be read or parsed, or
        /// there is no state.json but a damaged copy (<c>state.corrupt-*.json</c>) from an earlier run. A folder that does not exist, or
        /// holds no state at all, gives a null state (nothing tracked).
        /// </summary>
        internal static bool ReadState(string folder, out FabxState? state, out string? problem)
        {
            state = null;
            problem = null;
            if (!Directory.Exists(folder)) return true;
            var corrupt = Directory.EnumerateFiles(folder, "state.corrupt-*.json").FirstOrDefault();
            if (!File.Exists(Path.Combine(folder, "state.json")))
            {
                if (corrupt is null) return true;
                problem = $"no hay estado válido, solo una copia dañada ({Path.GetFileName(corrupt)}): no se sabe qué creó o congeló FABX";
                return false;
            }
            if (new StateStore(folder).TryReadOnly(out state, out var reason)) return true;
            problem = reason + (corrupt is null ? "" : $"; además hay una copia dañada ({Path.GetFileName(corrupt)})");
            return false;
        }

        private static List<PendingFreeze> LivePending(FabxState state) =>
            state.Pending.Where(p => p is not null && p.Pid > 4 && ProcessIdentity.StartTimeOf(p.Pid) is { } start && (start - p.StartTimeUtc).Duration() <= SameStart)
                .GroupBy(p => (p.Pid, p.StartTimeUtc)).Select(g => g.First()).ToList();

        private static string SafeFileName(string path)
        {
            try { return Path.GetFileName(path) ?? ""; }
            catch (ArgumentException) { return path; }
        }

        /// <summary>A JSON string in plain ASCII: control characters and everything above 0x7E as \uXXXX.</summary>
        internal static string Quote(string? text)
        {
            var sb = new StringBuilder("\"");
            foreach (var c in text ?? "")
            {
                if (c == '"') sb.Append("\\\"");
                else if (c == '\\') sb.Append("\\\\");
                else if (c < ' ' || c > '~') sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                else sb.Append(c);
            }
            return sb.Append('"').ToString();
        }

        /// <summary>A Spanish error when the option is there without a value (it must never fall back to the default folder), else null.</summary>
        internal static string? MissingValue(string[] args, string name)
        {
            var i = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal)) ? $"{name} necesita un valor" : null;
        }

        internal static bool OtherFabxProcessRuns()
        {
            var own = System.Diagnostics.Process.GetCurrentProcess().Id;
            var others = System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(FabxExeName));
            try { return AnotherRealFabxRuns(others.Select(p => p.Id).Where(id => id != own).ToList(), ClassifyProcess); }
            finally { foreach (var p in others) p.Dispose(); }
        }

        /// <summary>
        /// Runs a command with UTF-8 output (no byte order mark) and puts the console's previous encoding back afterwards, so an
        /// administrator's cmd window keeps its code page. The installer reads what these commands print as UTF-8: the Spanish
        /// messages have accents, and the console code page would give it bytes it cannot decode.
        /// </summary>
        internal static int RunWithUtf8Output(Func<int> command) =>
            RunWithUtf8Output(command, () => Console.OutputEncoding, encoding => Console.OutputEncoding = encoding);

        /// <summary>The same, with the console's encoding read and set through <paramref name="get"/> and <paramref name="set"/> (an <see cref="IOException"/> means no console).</summary>
        internal static int RunWithUtf8Output(Func<int> command, Func<Encoding> get, Action<Encoding> set)
        {
            Encoding? previous = null;
            try { previous = get(); }
            catch (IOException) { /* no console */ }
            try { set(new UTF8Encoding(false)); }
            catch (IOException) { /* no console: the default encoding is fine */ }
            try { return command(); }
            finally
            {
                if (previous is not null)
                    try { set(previous); }
                    catch (IOException) { }
            }
        }

        /// <summary>
        /// Whether another FABX.Service.exe that could be a real FABX is running: only an elevated or SYSTEM process can be (the real
        /// service and a console FABX both are), so a standard user's program of the same name, which anyone can run, never makes
        /// the cleanup refuse. A process that cannot be inspected counts as running: better not to clean beside a real FABX.
        /// </summary>
        internal static bool AnotherRealFabxRuns(IEnumerable<int> otherPids, Func<int, ProcessTrust> classify) =>
            otherPids.Any(pid => classify(pid) != ProcessTrust.Standard);

        private const uint ProcessQueryLimitedInformation = 0x1000;
        private const uint TokenQuery = 0x0008;
        private const int TokenElevation = 20;

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);
        [System.Runtime.InteropServices.DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [System.Runtime.InteropServices.DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int size, out int returned);

        /// <summary>Elevated (or SYSTEM, which is always elevated), standard, or not inspectable.</summary>
        internal static ProcessTrust ClassifyProcess(int pid)
        {
            var process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (process == IntPtr.Zero) return ProcessTrust.CannotOpen;
            try
            {
                if (!OpenProcessToken(process, TokenQuery, out var token)) return Classify(true, false, null, false);
                try
                {
                    if (!GetTokenInformation(token, TokenElevation, out var elevated, sizeof(int), out _)) return Classify(true, true, null, false);
                    if (elevated == 0) return Classify(true, true, false, false);
                    using var identity = new WindowsIdentity(token);
                    return Classify(true, true, true, identity.User?.IsWellKnown(WellKnownSidType.LocalSystemSid) == true);
                }
                finally { CloseHandle(token); }
            }
            finally { CloseHandle(process); }
        }

        /// <summary>
        /// The decision alone. A process that cannot be opened counts as running. One that opens but whose token cannot be opened or
        /// queried is standard: a real FABX (SYSTEM or elevated administrator) always lets SYSTEM and Administrators query its token,
        /// so only a standard user, who can deny that on their own process, looks like this.
        /// </summary>
        internal static ProcessTrust Classify(bool processOpened, bool tokenOpened, bool? elevated, bool isSystem)
        {
            if (!processOpened) return ProcessTrust.CannotOpen;
            if (!tokenOpened || elevated is not true) return ProcessTrust.Standard;
            return isSystem ? ProcessTrust.System : ProcessTrust.Elevated;
        }

        private const string FabxExeName = "FABX.Service.exe";

        internal static bool IsAdministrator()
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }

        // ---- --uninstall-cleanup ----

        /// <summary>
        /// <c>--uninstall-cleanup (--resume|--close) [--state &lt;folder&gt;] [--firewall-group FABX-Test-…]</c>. Exit codes:
        /// 0 done, 1 something was left (or bad options, or not an administrator), 2 the service or a console FABX is running.
        /// </summary>
        internal static int CleanupCommand(string[] args)
        {
            foreach (var name in new[] { "--state", "--firewall-group" })
                if (MissingValue(args, name) is { } missing) { Console.Error.WriteLine(missing); return 1; }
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
                Console.Error.WriteLine($"--firewall-group solo admite {WindowsFirewallQuarantine.DefaultGroup} o un nombre que empiece por {WindowsFirewallQuarantine.TestGroupPrefix} (para pruebas)");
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
        /// what was left is listed at the end. The state folder is deleted only when nothing FABX tracks remains: otherwise the reduced
        /// state is saved and the folder kept, so a later run can finish the job.
        /// </summary>
        internal static int Cleanup(CleanupOptions o, TextWriter output, TextWriter error)
        {
            if (o.ServiceRunning())
            {
                error.WriteLine("Para el servicio FABX antes de limpiar: sigue vigilando y volvería a congelar programas");
                return 2;
            }
            using var consoleLock = o.TakeConsoleLock();   // held to the end: no console FABX can start meanwhile
            if (consoleLock is null)
            {
                // Held by a console FABX, or by some other program that took the name: only a running FABX.Service.exe is a reason to stop.
                if (o.OtherFabxRunning())
                {
                    error.WriteLine("Hay otro FABX en modo consola en marcha: ciérralo antes de limpiar, para no quitarle sus sesiones de vigilancia");
                    return 2;
                }
                output.WriteLine("El candado del modo consola lo tenía otro programa (no hay ningún FABX en marcha): se sigue sin él");
            }
            if (!o.IsElevated())
            {
                error.WriteLine("Ejecuta la limpieza como administrador");
                return 1;
            }

            var left = new List<string>();
            var folder = Path.GetFullPath(o.StateFolder).TrimEnd('\\');
            var isLink = false;
            string? refused = null;
            var damaged = false;   // state unreadable, or a state.corrupt-*.json copy that may list decoys still on disk
            FabxState? state = null;
            StateStore? store = null;
            try
            {
                if (folder.Length <= 3) refused = $"{folder} no es una carpeta de estado de FABX";
                else if (Directory.Exists(folder))
                {
                    if (new DirectoryInfo(folder).Attributes.HasFlag(FileAttributes.ReparsePoint)) isLink = true;   // never read through a link
                    else if (ServiceDirectories.ForeignEntry(folder) is { } foreign) refused = $"La carpeta {folder} contiene archivos que no son de FABX ({foreign}): no se toca";
                    else if (!o.IsTrustedFolder(folder)) refused = $"La carpeta {folder} no es de confianza (no es de SYSTEM o Administradores): no se lee ni se borra";
                    else if (!ReadState(folder, out state, out var problem))
                    {
                        // Without a valid state there is no record of the decoys and frozen programs: the folder stays as it is.
                        error.WriteLine(problem);
                        damaged = true;
                        refused = $"El estado de {folder} no se puede leer ({problem}); la carpeta se conserva tal cual, es el único registro de lo que FABX creó y congeló";
                        state = null;
                    }
                    else if (state is not null) store = new StateStore(folder);
                    if (refused is null && !damaged && Directory.EnumerateFiles(folder, "state.corrupt-*.json").Any())
                    {
                        // A damaged copy may hold an older inventory: the folder stays even when state.json is valid.
                        damaged = true;
                        left.Add($"Hay una copia dañada del estado en {folder}: puede nombrar cebos que siguen en su sitio; la carpeta se conserva");
                    }
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                refused = $"No se puede comprobar la carpeta {folder}: {e.Message}";
                state = null;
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
            var failed = new List<PendingFreeze>();
            if (live.Count > 0)
            {
                var done = 0;
                var resumedInstead = 0;
                foreach (var pending in live)
                {
                    var label = $"{SafeFileName(pending.ImagePath)} (PID {pending.Pid})";
                    try
                    {
                        var ok = o.Action == PendingAction.Resume ? o.Resume(pending.Pid, pending.StartTimeUtc) : o.Close(pending.Pid, pending.StartTimeUtc);
                        if (ok) { done++; continue; }
                        if (o.Action == PendingAction.Close && o.Resume(pending.Pid, pending.StartTimeUtc))
                        {
                            resumedInstead++;   // it could not be closed: at least it does not stay frozen
                            output.WriteLine($"No se pudo cerrar {label}: se ha dejado seguir para que no quede congelado");
                            left.Add($"{label}: no se pudo cerrar; sigue en marcha");
                            continue;
                        }
                        failed.Add(pending);
                        left.Add(o.Action == PendingAction.Resume ? $"No se pudo reanudar {label}: sigue congelado" : $"No se pudo cerrar ni reanudar {label}: sigue congelado");
                    }
                    catch (Exception e) when (e is not OutOfMemoryException)
                    {
                        failed.Add(pending);
                        left.Add($"{label}: {e.Message}");
                    }
                }
                output.WriteLine(o.Action == PendingAction.Resume ? $"Reanudados: {done}" : $"Cerrados: {done}");
                if (resumedInstead > 0) output.WriteLine($"Reanudados en lugar de cerrados: {resumedInstead}");
            }

            // 2. Decoys FABX made and that are still intact.
            var tracked = failed.Count > 0;
            if (state is not null)
            {
                try
                {
                    var report = DecoyPlanter.RetireAll(state);
                    output.WriteLine($"Cebos retirados: {report.Removed.Count}");
                    foreach (var path in report.LeftAlone)
                    {
                        if (state.Inventory.Any(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase)))
                        {
                            output.WriteLine($"En uso, se reintentará: {path}");
                            left.Add($"Cebo en uso, se reintentará al volver a ejecutar la limpieza: {path}");
                        }
                        else
                        {
                            output.WriteLine($"Se deja (cambió o no es de FABX): {path}");
                            left.Add($"Cebo que cambió o no es de FABX, se deja: {path}");
                        }
                    }
                    tracked |= state.Inventory.Count > 0;
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    tracked = true;
                    left.Add($"No se pudieron retirar los cebos: {e.Message}");
                }
            }
            var keepFolder = false;
            if (state is not null && tracked)
            {
                // What FABX still tracks stays on record, so a later run (or the service) can finish it.
                keepFolder = true;
                state.Pending.Clear();
                state.Pending.AddRange(failed);
                try { store!.Save(state); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { left.Add($"No se pudo guardar el estado reducido: {e.Message}"); }
                output.WriteLine($"Se conserva la carpeta de estado {folder}: aún apunta a lo que no se pudo retirar");
                left.Add($"Carpeta de estado conservada ({folder}): vuelve a ejecutar la limpieza cuando se pueda");
            }

            // 3. Firewall rules of the group.
            try { output.WriteLine($"Reglas del firewall quitadas: {o.RemoveFirewallGroup(o.FirewallGroup)}"); }
            catch (Exception e) when (e is not OutOfMemoryException) { left.Add($"Reglas del firewall (grupo {o.FirewallGroup}): {e.Message}"); }

            // 4. FABX's own ETW sessions (no console FABX can run: this process holds its mutex).
            try
            {
                var names = o.ActiveSessions is { } custom ? custom() : SessionsToStop(TraceEventSession.GetActiveSessionNames(), consoleRunning: false);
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
            if (refused is null && !keepFolder && !damaged && (isLink || Directory.Exists(folder)))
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

            // One machine-readable line for the installer: what happened to the state folder.
            var stateKept = folder.Length <= 3 || Directory.Exists(folder);
            output.WriteLine(damaged ? "Carpeta de estado: conservada (estado dañado)" : stateKept ? "Carpeta de estado: conservada" : "Carpeta de estado: borrada");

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
