using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using Fabx.Core.Config;
using Fabx.Core.Freezing;
using Fabx.Core.Identity;
using Fabx.Core.State;
using Fabx.Core.Tests;

namespace Fabx.Service.Tests
{
    /// <summary>Runs FABX.Service.exe (and other programs) from the test output folder.</summary>
    public static class ServiceTestTools
    {
        public static string ServiceExe => OutputFile("FABX.Service.exe");

        public static string OutputFile(string name) => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name);

        /// <summary>A firewall group of the test's own, so it never touches FABX's real rules.</summary>
        public static string NewFirewallGroup() => "FABX-Test-" + Guid.NewGuid().ToString("N");

        /// <summary>Runs the service exe to the end and returns its exit code and everything it printed.</summary>
        public static (int Code, string Output) RunServiceExe(params string[] args)
        {
            using var p = Process.Start(StartInfo(ServiceExe, args, input: false))!;
            var error = p.StandardError.ReadToEndAsync();
            var output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(60000)) { p.Kill(); throw new TimeoutException("FABX.Service.exe did not finish"); }
            return (p.ExitCode, output + error.Result);
        }

        /// <summary>Starts the service exe with stdin, stdout and stderr redirected.</summary>
        public static Process StartServiceExe(params string[] args) => Process.Start(StartInfo(ServiceExe, args, input: true))!;

        /// <summary>Starts a program and collects its output lines as they come.</summary>
        public static Process StartWithOutput(string exe, string arguments, out ConcurrentQueue<string> output)
        {
            var psi = new ProcessStartInfo(exe, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            var lines = output = new ConcurrentQueue<string>();
            var p = Process.Start(psi)!;
            p.OutputDataReceived += (_, e) => { if (e.Data is not null) lines.Enqueue(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data is not null) lines.Enqueue("ERR: " + e.Data); };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            return p;
        }

        private static ProcessStartInfo StartInfo(string exe, string[] args, bool input) =>
            new(exe, string.Join(" ", args.Select(a => "\"" + a + "\"")))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = input,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };

        public static BlockingCollection<string> ReadLines(Process p)
        {
            var lines = new BlockingCollection<string>();
            p.OutputDataReceived += (_, e) => { if (e.Data is not null) lines.Add(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data is not null) lines.Add("ERR: " + e.Data); };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            return lines;
        }

        public static bool WaitForLine(BlockingCollection<string> lines, string expected, TimeSpan timeout, List<string> seen)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                if (!lines.TryTake(out var line, 100)) continue;
                seen.Add(line);
                if (line.Contains(expected)) return true;
            }
            return false;
        }

        public static bool IsSuspended(Process p) => Suspension.IsFrozen(p);

        /// <summary>Whether the process does not follow junctions made by standard users (ProcessRedirectionTrustPolicy).</summary>
        public static bool RedirectionGuardEnforced(Process p)
        {
            using var handle = OpenProcess(ProcessQueryInformation, false, p.Id);
            return !handle.IsInvalid && GetProcessMitigationPolicy(handle, ProcessRedirectionTrustPolicy, out var flags, sizeof(int)) && (flags & 1) != 0;
        }

        private const int ProcessQueryInformation = 0x0400;
        private const int ProcessRedirectionTrustPolicy = 16;

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern Microsoft.Win32.SafeHandles.SafeProcessHandle OpenProcess(int access, bool inherit, int pid);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessMitigationPolicy(Microsoft.Win32.SafeHandles.SafeProcessHandle process, int policy, out int flags, int size);

        /// <summary>
        /// Arguments for FABX in console mode in a test: its own firewall group, and only the programs this test host
        /// starts (FABX watches the whole machine, and must not touch the user's own programs).
        /// </summary>
        public static string[] ConsoleArgs(string config, string state, string firewallGroup) => new[]
        {
            "--console", "--config", config, "--state", state, "--firewall-group", firewallGroup,
            "--only-descendants-of", Process.GetCurrentProcess().Id.ToString(),
        };

        /// <summary>
        /// The service also froze the helpers' console hosts (their children): undo every freeze it recorded, so the
        /// test leaves nothing frozen.
        /// </summary>
        /// <param name="log">Where a problem is said (the xUnit output of the test when it has one); the error output by default.</param>
        public static void ResumeEverythingFrozen(string stateDir, Action<string>? log = null)
        {
            log ??= Console.Error.WriteLine;
            // Cleanup never throws, whatever goes wrong: a state that cannot be read is reported, not turned into a second failure.
            try
            {
                var store = new StateStore(stateDir);
                var state = store.Load();
                if (store.LastLoadError != null) log("ResumeEverythingFrozen: the state could not be read: " + store.LastLoadError);
                foreach (var pending in state.Pending)
                    if (ProcessIdentity.StartTimeOf(pending.Pid) is { } start && (start - pending.StartTimeUtc).Duration() < TimeSpan.FromSeconds(1))
                        ProcessFreezer.Resume(pending.Pid);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                try { log("ResumeEverythingFrozen: " + e.GetType().Name + ": " + e.Message); }
                catch (Exception) { /* the log itself failed (a test output that is already closed): still never throws */ }
            }
        }

        /// <summary>A configuration with one decoy at an absolute path (no tokens: no profile needed), learning over.</summary>
        public static string WriteConfig(string decoy) =>
            WriteConfig(new DecoySpec { Path = decoy, Label = "cartera de prueba" });

        /// <summary>A configuration with these decoys and no learning period.</summary>
        public static string WriteConfig(params DecoySpec[] decoys)
        {
            var config = new FabxConfig { LearningDays = 0 };
            config.Decoys.AddRange(decoys);
            var path = TempFiles.NewPath("fabx.json");
            using (var stream = File.Create(path))
                new DataContractJsonSerializer(typeof(FabxConfig)).WriteObject(stream, config);
            return path;
        }

        /// <summary>
        /// The tests run as administrator, so the unsigned helpers start elevated: <paramref name="adminRunFor"/>
        /// may run elevated (or they are frozen at start), and <paramref name="internetFor"/> keeps its internet
        /// (or it is frozen a moment and quarantined at start). Freezing is on, as the user turns it on after learning.
        /// </summary>
        public static void Seed(string stateDir, string[] adminRunFor, string[] internetFor, params string[] decoysCreated)
        {
            var store = new StateStore(stateDir);
            var s = store.Load();
            foreach (var decoy in decoysCreated)
                s.Inventory.Add(new CreatedItem { Path = decoy, Sha256 = ProcessIdentity.Sha256Of(decoy), CreatedUtc = DateTime.UtcNow });
            foreach (var exe in adminRunFor)
                s.Approvals.Add(new Approval { Kind = ApprovalKind.AdminRun, Sha256 = ProcessIdentity.Sha256Of(exe), CreatedUtc = DateTime.UtcNow });
            foreach (var exe in internetFor)
                s.Approvals.Add(new Approval { Kind = ApprovalKind.Network, Sha256 = ProcessIdentity.Sha256Of(exe), CreatedUtc = DateTime.UtcNow });
            s.FreezingEnabled = true;
            store.Save(s);
        }

        /// <summary>Copies these output files to a new folder of their own (user-writable, like a download).</summary>
        public static string CopyToOwnFolder(string exe, params string[] alongside)
        {
            var dir = TempFiles.NewDir("descargas");
            foreach (var name in new[] { exe }.Concat(alongside))
            {
                File.Copy(OutputFile(name), Path.Combine(dir, name));
                FileOwner.SetToCurrentUser(Path.Combine(dir, name));   // an elevated run would leave it owned by Administrators, which is never moved
            }
            return Path.Combine(dir, exe);
        }
    }
}
