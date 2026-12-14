using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Fabx.Core.Native;
using Fabx.Core.Rules;

namespace Fabx.Core.Ipc
{
    /// <summary>
    /// The elevated helper must run only code from places a standard user cannot write: a .NET profiler (COR_PROFILER set in the
    /// user's environment) or any injected DLL is a module of the process, and lives in a user folder, so it shows here.
    /// </summary>
    public static class ModuleCheck
    {
        public const string Refusal = "el ayudante tiene cargado código de fuera de Windows y de FABX";

        /// <summary>
        /// The module paths that are not acceptable: a path a standard user can write (<see cref="PathRules.IsUserWritable"/>) and that
        /// is not inside the trusted FABX folder, or one that cannot be read. Windows, Program Files and the trusted folder are fine.
        /// </summary>
        public static IReadOnlyList<string> ForeignModules(IEnumerable<string> modulePaths, string trustedFolder)
        {
            var foreign = new List<string>();
            foreach (var raw in modulePaths)
            {
                var path = Normalize(raw);
                if (path == null) { foreign.Add(raw ?? ""); continue; }
                if (PathRules.IsInsideFolder(path, trustedFolder)) continue;
                if (PathRules.IsUserWritable(path)) foreign.Add(path);
            }
            return foreign;
        }

        /// <summary>A normal "C:\..." path from a "\\?\C:\...", "\??\C:\..." or plain one; null for anything else (device paths, relative, empty).</summary>
        public static string? Normalize(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            var p = path!.Trim();
            if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return null;
            if (p.StartsWith(@"\\?\", StringComparison.Ordinal) || p.StartsWith(@"\??\", StringComparison.Ordinal)) p = p.Substring(4);
            return p.Length >= 3 && char.IsLetter(p[0]) && p[1] == ':' && p[2] == '\\' ? p : null;
        }

        /// <summary>
        /// Every module loaded in the process (all of them, including 32-bit ones), as the process reports them; null when they cannot be
        /// read, or when the process started after <paramref name="acceptedUtc"/> (its pid was reused by another program).
        /// </summary>
        public static IReadOnlyList<string>? ModulesOf(int pid, DateTime? acceptedUtc = null)
        {
            using var process = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_INFORMATION | NativeMethods.PROCESS_VM_READ, false, pid);
            if (process.IsInvalid) return null;
            if (acceptedUtc is { } accepted && PipePeers.StartedAfter(process, accepted)) return null;
            var handles = new IntPtr[1024];
            for (var attempt = 0; attempt < 8; attempt++)
            {
                if (!NativeMethods.EnumProcessModulesEx(process, handles, handles.Length * IntPtr.Size, out var needed, NativeMethods.LIST_MODULES_ALL))
                {
                    // The process is still starting or changing its module list: ask again in a moment.
                    if (System.Runtime.InteropServices.Marshal.GetLastWin32Error() != NativeMethods.ERROR_PARTIAL_COPY) return null;
                    Thread.Sleep(20);
                    continue;
                }
                var count = needed / IntPtr.Size;
                if (count > handles.Length) { handles = new IntPtr[count + 64]; continue; }
                var paths = new List<string>(count);
                var complete = true;
                for (var i = 0; i < count && complete; i++)
                {
                    var name = new StringBuilder(1024);
                    var length = NativeMethods.GetModuleFileNameEx(process, handles[i], name, name.Capacity);
                    if (length <= 0) complete = false;   // freed between the list and the lookup: list again
                    else paths.Add(name.ToString());
                }
                if (complete) return paths;
                Thread.Sleep(20);
            }
            return null;
        }

        /// <summary>
        /// What is wrong with the process's modules: empty when all are acceptable; otherwise the offending paths, or one line saying
        /// that the modules could not be read (including a pid that now belongs to a program that started after the connection).
        /// </summary>
        public static IReadOnlyList<string> Offenders(int pid, string trustedFolder, DateTime? acceptedUtc = null)
        {
            var modules = ModulesOf(pid, acceptedUtc);
            if (modules == null) return new[] { "(no se pueden leer los módulos del proceso)" };
            return ForeignModules(modules, trustedFolder);
        }

        /// <summary>Null when every module of the process is acceptable; otherwise the refusal text.</summary>
        public static string? RefusalFor(int pid, string trustedFolder, DateTime? acceptedUtc = null) =>
            Offenders(pid, trustedFolder, acceptedUtc).Count == 0 ? null : Refusal;
    }
}
