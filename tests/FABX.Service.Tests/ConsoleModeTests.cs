using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Fabx.Core.Freezing;
using Fabx.Core.Identity;
using Fabx.Core.State;
using Fabx.Core.Tests;
using Xunit;

namespace Fabx.Service.Tests
{
    public class ConsoleModeTests
    {
        [Fact, Trait("Category", "RequiresAdmin")]
        public void Console_mode_freezes_a_decoy_reader_and_stops_cleanly()
        {
            Elevation.RequireAdmin();
            // An absolute decoy path without tokens: PathPattern returns it as it is, no profile needed.
            var decoy = TempFiles.NewFile(@"José Núñez\wallet.dat");
            var config = WriteConfig(decoy);
            var state = TempFiles.NewDir("state");
            SeedInventory(state, decoy);   // FABX created this decoy (Plan 3 records it like this)
            using var service = StartServiceExe("--console", "--config", config, "--state", state);
            var lines = ReadLines(service);
            try
            {
                var seen = new System.Collections.Generic.List<string>();
                var running = WaitForLine(lines, "FABX en marcha", TimeSpan.FromSeconds(30), seen);
                Assert.True(running, "the service did not report it was running. Exited: " + service.HasExited
                    + (service.HasExited ? " (code " + service.ExitCode + ")" : "") + ". Output: " + string.Join(" | ", seen));
                var result = TempFiles.NewPath();
                using var p = Fabx.Core.Tests.TestHelper.Start("open", decoy, result);
                try
                {
                    Thread.Sleep(2500);
                    Assert.False(File.Exists(result));   // frozen before reading
                    var history = File.ReadAllText(Path.Combine(state, "history.jsonl"));
                    Assert.True(history.Contains("\"verdict\":\"Freeze\"") && history.Contains("wallet.dat"), history);
                    service.StandardInput.WriteLine();
                    Assert.True(service.WaitForExit(5000));
                    Assert.True(IsSuspended(p), "a frozen process stays frozen when FABX stops");
                }
                finally { ProcessFreezer.Resume(p.Id); if (!p.HasExited) p.Kill(); }
            }
            finally
            {
                if (!service.HasExited) service.Kill();
                ResumeEverythingFrozen(state);
            }
        }

        // The service also froze the helper's console host (its child), and would freeze any unsigned program
        // run as administrator meanwhile: undo every freeze it recorded, so the test leaves nothing frozen.
        private static void ResumeEverythingFrozen(string stateDir)
        {
            foreach (var pending in new StateStore(stateDir).Load().Pending)
                if (ProcessIdentity.StartTimeOf(pending.Pid) is { } start && (start - pending.StartTimeUtc).Duration() < TimeSpan.FromSeconds(1))
                    ProcessFreezer.Resume(pending.Pid);
        }

        private static string WriteConfig(string decoy)
        {
            var json = "{\"decoys\":[{\"path\":\"" + decoy.Replace("\\", "\\\\") + "\",\"label\":\"cartera de prueba\"}],\"learningDays\":0}";
            var path = TempFiles.NewPath("fabx.json");
            File.WriteAllText(path, json, new UTF8Encoding(false));
            return path;
        }

        private static void SeedInventory(string stateDir, string decoy)
        {
            var store = new StateStore(stateDir);
            var s = store.Load();
            s.Inventory.Add(new CreatedItem { Path = decoy, Sha256 = ProcessIdentity.Sha256Of(decoy), CreatedUtc = DateTime.UtcNow });
            // The test runs as administrator, so the unsigned helper starts elevated: approve that, or it is
            // frozen at start (by the "unsigned program run as administrator" rule) before it opens the decoy.
            s.Approvals.Add(new Approval { Kind = ApprovalKind.AdminRun, Sha256 = ProcessIdentity.Sha256Of(Fabx.Core.Tests.TestHelper.Path), CreatedUtc = DateTime.UtcNow });
            s.FreezingEnabled = true;   // the user turned freezing on after learning (spec 5.5)
            store.Save(s);
        }

        private static Process StartServiceExe(params string[] args)
        {
            var exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FABX.Service.exe");
            var psi = new ProcessStartInfo(exe, string.Join(" ", args.Select(a => "\"" + a + "\"")))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            return Process.Start(psi)!;
        }

        private static BlockingCollection<string> ReadLines(Process p)
        {
            var lines = new BlockingCollection<string>();
            p.OutputDataReceived += (_, e) => { if (e.Data is not null) lines.Add(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data is not null) lines.Add("ERR: " + e.Data); };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            return lines;
        }

        private static bool WaitForLine(BlockingCollection<string> lines, string expected, TimeSpan timeout, System.Collections.Generic.List<string> seen)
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

        // Every thread of a frozen process waits with reason "Suspended".
        private static bool IsSuspended(Process p)
        {
            p.Refresh();
            return p.Threads.Cast<ProcessThread>().All(t => t.ThreadState == System.Diagnostics.ThreadState.Wait && t.WaitReason == ThreadWaitReason.Suspended);
        }
    }
}
