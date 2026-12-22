using System;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Threading;
using Fabx.Core.Decoys;
using Fabx.Core.Engine;
using Fabx.Core.Ipc;
using Fabx.Core.Native;
using Fabx.Core.Network;
using Fabx.Core.State;

namespace Fabx.Service
{
    internal static class Program
    {
        // Console mode has its own ETW sessions, so trying it never takes over a running service's sessions.
        private const string ConsoleFileSession = "FABX-Console-FileOpen";
        private const string ConsoleProcessSession = "FABX-Console-ProcessStart";

        /// <summary>Held by the FABX running in console mode: a second one would take its ETW sessions.</summary>
        internal const string ConsoleMutexName = @"Global\FABX-Console";

        /// <summary>
        /// No arguments: run as the Windows service. <c>--console [--config &lt;file&gt;] [--state &lt;folder&gt;]
        /// [--firewall-group FABX-Test-… [--only-descendants-of &lt;pid&gt;] [--trusted-clients &lt;folder&gt;]]</c>: run in this window (as administrator,
        /// one at a time, never with the service running) until Enter or Ctrl+C; tests give their own firewall group so
        /// they never touch FABX's rules, and their own process so FABX acts only on the programs the test starts.
        /// <c>--retire-decoys [--state &lt;folder&gt;]</c>: remove every decoy FABX created (as administrator, with the
        /// service stopped); exit 1 for a <c>--state</c> without a value (every command that takes <c>--state</c>, never the default folder).
        /// <c>--pending [--state &lt;folder&gt;] [--lang es|en]</c>: as administrator, the frozen programs that wait, as plain-ASCII JSON; exit 0 only when
        /// the state was read (nothing is moved or written), 3 when it cannot know (see <see cref="Uninstall"/>).
        /// <c>--uninstall-cleanup (--resume|--close) [--state &lt;folder&gt;] [--firewall-group FABX-Test-…] [--lang es|en]</c>: as administrator, leave
        /// Windows as it was (frozen programs, decoys, firewall group, ETW sessions, state folder); exit 0 done, 1 something left,
        /// 2 the service or a console FABX is running. <c>--firewall-group</c> is for tests only: it admits only <c>FABX-Test-…</c> names
        /// (the default is <c>FABX</c>).
        /// </summary>
        private static int Main(string[] args)
        {
            // Run as SYSTEM or as an administrator: never follow a folder link a standard user made.
            var guarded = RedirectionGuard.Enable();
            if (args.Contains("--retire-decoys", StringComparer.OrdinalIgnoreCase)) return RetireDecoys(args);
            if (args.Contains("--pending", StringComparer.OrdinalIgnoreCase)) return Uninstall.RunWithUtf8Output(() => Uninstall.PendingCommand(args));
            if (args.Contains("--uninstall-cleanup", StringComparer.OrdinalIgnoreCase)) return Uninstall.RunWithUtf8Output(() => Uninstall.CleanupCommand(args));
            if (!args.Contains("--console", StringComparer.OrdinalIgnoreCase))
            {
                ServiceBase.Run(new FabxService());
                return 0;
            }
            return RunConsole(args, guarded);
        }

        private static int RunConsole(string[] args, bool guarded)
        {
            var config = ArgValue(args, "--config") ?? EngineHost.DefaultConfigPath;
            var state = ArgValue(args, "--state") ?? ServiceDirectories.DefaultStateDirectory;
            var group = ArgValue(args, "--firewall-group") ?? WindowsFirewallQuarantine.DefaultGroup;
            if (!WindowsFirewallQuarantine.IsOwnGroup(group))
            {
                Console.Error.WriteLine($"--firewall-group solo admite {WindowsFirewallQuarantine.DefaultGroup} o un nombre que empiece por {WindowsFirewallQuarantine.TestGroupPrefix}");
                return 1;
            }
            int? scope = null;
            if (ArgValue(args, "--only-descendants-of") is { } root)
            {
                // Tests only: their FABX must not touch the user's own programs.
                if (!group.StartsWith(WindowsFirewallQuarantine.TestGroupPrefix, StringComparison.Ordinal) || !int.TryParse(root, out var pid) || pid <= 4)
                {
                    Console.Error.WriteLine($"--only-descendants-of es solo para pruebas: necesita el número de un proceso y --firewall-group {WindowsFirewallQuarantine.TestGroupPrefix}…");
                    return 1;
                }
                scope = pid;
            }
            string? trusted = null;
            if (ArgValue(args, "--trusted-clients") is { } trustedFolder)
            {
                // Tests only: the tray's trusted folder is the service's own, never one a user chose.
                if (!group.StartsWith(WindowsFirewallQuarantine.TestGroupPrefix, StringComparison.Ordinal) || !Directory.Exists(trustedFolder))
                {
                    Console.Error.WriteLine($"--trusted-clients es solo para pruebas: necesita una carpeta que exista y --firewall-group {WindowsFirewallQuarantine.TestGroupPrefix}…");
                    return 1;
                }
                trusted = FolderAccess.LongPath(Path.GetFullPath(trustedFolder));
            }
            if (ServiceIsRunning())
            {
                Console.Error.WriteLine("Para el servicio FABX antes de usar el modo consola: cada uno vería los cebos del otro");
                return 2;
            }
            using var single = TakeConsoleMutex();
            if (single is null)
            {
                Console.Error.WriteLine("Ya hay otro FABX en modo consola: se quitarían las sesiones de vigilancia");
                return 2;
            }

            RunningFabx running;
            try { running = EngineHost.Start(config, state, ConsoleFileSession, ConsoleProcessSession, group, scope, trusted); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Console.Error.WriteLine($"FABX no pudo arrancar: {e.Message}");
                return 1;
            }

            using (running)
            using (var stop = new ManualResetEventSlim())
            {
                // Ctrl+C is registered first, so it also works while the pipe is being awaited.
                try { Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Set(); }; }
                catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception) { /* started without a console: Enter still works */ }
                Console.WriteLine("FABX en marcha");   // tests wait for this exact line
                var waited = System.Diagnostics.Stopwatch.StartNew();
                var listening = false;
                while (!stop.IsSet && !(listening = running.Server.WaitUntilListening(TimeSpan.FromMilliseconds(100))) && waited.Elapsed < TimeSpan.FromSeconds(10)) { }
                if (listening) Console.WriteLine("Canal de la bandeja listo");   // the tray's tests wait for this line
                else if (!stop.IsSet) Console.WriteLine("Aviso: el canal de la bandeja no está listo");
                if (!guarded) Console.WriteLine("Aviso: este Windows no ofrece la protección contra enlaces de carpeta (Redirection Guard)");
                Console.WriteLine("Pulsa Enter o Ctrl+C para parar. Los procesos congelados seguirán congelados.");
                Console.Out.Flush();
                var input = new Thread(() =>
                {
                    try { Console.ReadLine(); }
                    catch (IOException) { }
                    stop.Set();
                })
                { IsBackground = true };
                input.Start();
                stop.Wait();
            }
            Console.WriteLine("FABX parado");
            return 0;
        }

        /// <summary>Exit codes: 0 done, 1 the state folder cannot be used or <c>--state</c> has no value, 2 the service is running.</summary>
        private static int RetireDecoys(string[] args)
        {
            if (Uninstall.MissingValue(args, "--state") is { } missing)
            {
                Console.Error.WriteLine(missing);   // never fall back to the default folder
                return 1;
            }
            if (ServiceIsRunning())
            {
                Console.Error.WriteLine("Para el servicio FABX antes de retirar los cebos");
                return 2;
            }
            StateStore store;
            try { store = new StateStore(ServiceDirectories.EnsureStateDirectory(ArgValue(args, "--state") ?? ServiceDirectories.DefaultStateDirectory)); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Console.Error.WriteLine($"No se puede usar la carpeta de estado: {e.Message}");
                return 1;
            }
            var state = store.Load();
            if (store.LastLoadError is { } problem) Console.Error.WriteLine(problem);
            var report = DecoyPlanter.RetireAll(state);
            store.Save(state);
            Console.WriteLine($"Retirados: {report.Removed.Count}");
            foreach (var path in report.LeftAlone) Console.WriteLine($"Se deja (no es de FABX o cambió): {path}");
            return 0;
        }

        /// <summary>The console-mode mutex, owned; null if another FABX holds it (or made it with rights this one lacks).</summary>
        internal static Mutex? TakeConsoleMutex()
        {
            Mutex mutex;
            try { mutex = new Mutex(false, ConsoleMutexName); }
            catch (UnauthorizedAccessException) { return null; }
            try
            {
                if (mutex.WaitOne(0)) return mutex;
            }
            catch (AbandonedMutexException) { return mutex; }   // the last one ended without letting go: it is ours now
            mutex.Dispose();
            return null;
        }

        /// <summary>Not installed counts as stopped.</summary>
        internal static bool ServiceIsRunning()
        {
            try
            {
                using var service = new ServiceController(FabxService.Name);
                return service.Status != ServiceControllerStatus.Stopped;
            }
            catch (InvalidOperationException) { return false; }
        }

        internal static string? ArgValue(string[] args, string name)
        {
            var i = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
    }
}
