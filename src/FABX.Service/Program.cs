using System;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Threading;
using Fabx.Core.Engine;

namespace Fabx.Service
{
    internal static class Program
    {
        // Console mode has its own ETW sessions, so trying it never takes over a running service's sessions.
        private const string ConsoleFileSession = "FABX-Console-FileOpen";
        private const string ConsoleProcessSession = "FABX-Console-ProcessStart";

        /// <summary>
        /// No arguments: run as the Windows service. <c>--console [--config &lt;file&gt;] [--state &lt;folder&gt;]</c>:
        /// run in this window (as administrator) until Enter or Ctrl+C.
        /// </summary>
        private static int Main(string[] args)
        {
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
            FabxEngine engine;
            try { engine = EngineHost.Start(config, state, ConsoleFileSession, ConsoleProcessSession); }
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

        private static string? ArgValue(string[] args, string name)
        {
            var i = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
    }
}
