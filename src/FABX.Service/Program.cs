using System;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Threading;
using Fabx.Core.Decoys;
using Fabx.Core.Engine;
using Fabx.Core.Network;
using Fabx.Core.State;

namespace Fabx.Service
{
    internal static class Program
    {
        // Console mode has its own ETW sessions, so trying it never takes over a running service's sessions.
        private const string ConsoleFileSession = "FABX-Console-FileOpen";
        private const string ConsoleProcessSession = "FABX-Console-ProcessStart";

        /// <summary>
        /// No arguments: run as the Windows service. <c>--console [--config &lt;file&gt;] [--state &lt;folder&gt;]
        /// [--firewall-group FABX-Test-…]</c>: run in this window (as administrator) until Enter or Ctrl+C; tests give
        /// their own firewall group so they never touch FABX's rules. <c>--retire-decoys [--state &lt;folder&gt;]</c>:
        /// remove every decoy FABX created (as administrator, with the service stopped).
        /// </summary>
        private static int Main(string[] args)
        {
            if (args.Contains("--retire-decoys", StringComparer.OrdinalIgnoreCase)) return RetireDecoys(args);
            if (!args.Contains("--console", StringComparer.OrdinalIgnoreCase))
            {
                ServiceBase.Run(new FabxService());
                return 0;
            }
            return RunConsole(args);
        }

        private static int RunConsole(string[] args)
        {
            var config = ArgValue(args, "--config") ?? EngineHost.DefaultConfigPath;
            var state = ArgValue(args, "--state") ?? ServiceDirectories.DefaultStateDirectory;
            var group = ArgValue(args, "--firewall-group") ?? WindowsFirewallQuarantine.DefaultGroup;
            if (!WindowsFirewallQuarantine.IsOwnGroup(group))
            {
                Console.Error.WriteLine($"--firewall-group solo admite {WindowsFirewallQuarantine.DefaultGroup} o un nombre que empiece por {WindowsFirewallQuarantine.TestGroupPrefix}");
                return 1;
            }
            FabxEngine engine;
            try { engine = EngineHost.Start(config, state, ConsoleFileSession, ConsoleProcessSession, group); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Console.Error.WriteLine($"FABX no pudo arrancar: {e.Message}");
                return 1;
            }

            using (engine)
            using (var stop = new ManualResetEventSlim())
            {
                Console.WriteLine("FABX en marcha");   // tests wait for this exact line
                Console.WriteLine("Pulsa Enter o Ctrl+C para parar. Los procesos congelados seguirán congelados.");
                Console.Out.Flush();
                try { Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Set(); }; }
                catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception) { /* started without a console: Enter still works */ }
                var input = new Thread(() =>
                {
                    try { Console.ReadLine(); }
                    catch (IOException) { }
                    stop.Set();
                }) { IsBackground = true };
                input.Start();
                stop.Wait();
            }
            Console.WriteLine("FABX parado");
            return 0;
        }

        /// <summary>Exit codes: 0 done, 1 the state folder cannot be used, 2 the service is running.</summary>
        private static int RetireDecoys(string[] args)
        {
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

        /// <summary>Not installed counts as stopped.</summary>
        private static bool ServiceIsRunning()
        {
            try
            {
                using var service = new ServiceController(FabxService.Name);
                return service.Status != ServiceControllerStatus.Stopped;
            }
            catch (InvalidOperationException) { return false; }
        }

        private static string? ArgValue(string[] args, string name)
        {
            var i = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
    }
}
