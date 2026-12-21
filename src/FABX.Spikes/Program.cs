using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Fabx.Core.Auditing;
using Fabx.Core.Freezing;
using Fabx.Core.Oplocks;
using Fabx.Core.Processes;

namespace Fabx.Spikes
{
    /// <summary>
    /// Feasibility measurements for docs/viabilidad.md. Run elevated. Uses only temporary files it
    /// creates, and restores the audit policy exactly, also on Ctrl+C.
    /// </summary>
    internal static class Program
    {
        private const int Iterations = 30;
        private static readonly string Helper = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FABX.TestHelper.exe");
        private static readonly string Root = Path.Combine(Path.GetTempPath(), "fabx-spikes-" + Guid.NewGuid().ToString("N"));
        private static AuditSetting? _originalAudit;

        private static int Main(string[] args)
        {
            var what = args.FirstOrDefault() ?? "all";
            Directory.CreateDirectory(Root);
            Console.CancelKeyPress += (_, _) => Cleanup();
            try
            {
                _originalAudit = AuditPolicy.GetFileSystem();
                Console.WriteLine($"Audit policy before: {_originalAudit}");
                AuditPolicy.SetFileSystem(_originalAudit.Value | AuditSetting.Success);

                if (what is "all" or "audit-latency") AuditLatency();
                if (what is "all" or "oplock-identify") OplockIdentify();
                if (what is "all" or "etw-latency") EtwLatency();
                if (what is "all" or "file-etw") FileEtw.Measure(Iterations, Root, Helper);
                return 0;
            }
            finally
            {
                Cleanup();
                Console.WriteLine($"Audit policy after: {AuditPolicy.GetFileSystem()}");
            }
        }

        // Time from the helper's open succeeding to FABX receiving the audit event.
        private static void AuditLatency()
        {
            var logged = new List<double>();
            var received = new List<double>();
            for (var i = 0; i < Iterations; i++)
            {
                var file = NewFile($"audit-{i}\\Login Data");
                FileAuditRule.AddReadAudit(file);
                var got = new BlockingCollection<FileAccessEvent>();
                using (var watcher = new FileAccessWatcher(new[] { file }))
                {
                    watcher.FileAccessed += got.Add;
                    watcher.Start();
                    var result = NewPath($"audit-{i}\\result.txt");
                    using var p = StartHelper("open", file, result);
                    p.WaitForExit();
                    var after = ReadTicks(result)[1];
                    if (TryTakeFor(got, p.Id, TimeSpan.FromSeconds(3), out var e))
                    {
                        logged.Add((e!.LoggedUtc - after).TotalMilliseconds);
                        received.Add((e.ReceivedUtc - after).TotalMilliseconds);
                    }
                }
                FileAuditRule.RemoveReadAudit(file);
            }
            Report("audit-latency: open → Windows logs it", logged, Iterations);
            Report("audit-latency: open → FABX receives it", received, Iterations);
        }

        // With the oplock held and auditing on: can we identify and freeze the reader before it reads?
        private static void OplockIdentify()
        {
            var identifiedBeforeRelease = 0;
            var frozenBeforeRead = 0;
            var breakToEvent = new List<double>();
            for (var i = 0; i < Iterations; i++)
            {
                var file = NewFile($"oplock-{i}\\wallet.dat");
                FileAuditRule.AddReadAudit(file);
                var events = new BlockingCollection<FileAccessEvent>();
                using var watcher = new FileAccessWatcher(new[] { file });
                watcher.FileAccessed += events.Add;
                watcher.Start();

                int frozenPid = 0;
                DateTime frozenAt = default;
                using var guard = new OplockGuard(file, TimeSpan.FromSeconds(2.5), (_, ct) =>
                {
                    var breakAt = DateTime.UtcNow;
                    if (events.TryTake(out var e, 2000, ct))
                    {
                        breakToEvent.Add((e.ReceivedUtc - breakAt).TotalMilliseconds);
                        if (ProcessFreezer.Suspend(e.Pid, Fabx.Core.Identity.ProcessIdentity.StartTimeOf(e.Pid) ?? default))
                        {
                            frozenPid = e.Pid;
                            frozenAt = DateTime.UtcNow;
                            Interlocked.Increment(ref identifiedBeforeRelease);
                        }
                    }
                    return Task.CompletedTask;
                });
                guard.Arm();

                var result = NewPath($"oplock-{i}\\result.txt");
                using var p = StartHelper("open", file, result);
                Thread.Sleep(3000); // break + decision (up to ~1 s for the audit event) + release
                if (frozenPid == p.Id)
                {
                    // Frozen inside the open: it cannot have read yet. Thaw it and confirm its open finished after the freeze.
                    ProcessFreezer.Resume(p.Id);
                    p.WaitForExit(3000);
                    var after = File.Exists(result) ? ReadTicks(result)[1] : DateTime.MaxValue;
                    if (after >= frozenAt) frozenBeforeRead++;
                }
                if (!p.HasExited) p.Kill();
                guard.Dispose();
                FileAuditRule.RemoveReadAudit(file);
            }
            Console.WriteLine($"oplock-identify: identified and frozen before release: {identifiedBeforeRelease}/{Iterations}");
            Console.WriteLine($"oplock-identify: frozen before reading a byte: {frozenBeforeRead}/{Iterations}");
            Report("oplock-identify: break → audit event received", breakToEvent, Iterations);
        }

        // Time from a process being created to FABX receiving the ETW event.
        private static void EtwLatency()
        {
            var fromCreate = new List<double>();
            var fromStartCall = new List<double>();
            var got = new BlockingCollection<ProcessStartEvent>();
            using var watcher = new ProcessStartWatcher();
            watcher.ProcessStarted += got.Add;
            watcher.Start();
            Thread.Sleep(1000);
            for (var i = 0; i < Iterations; i++)
            {
                var before = DateTime.UtcNow;
                using var p = StartHelper("wait");
                var deadline = DateTime.UtcNow.AddSeconds(3);
                while (DateTime.UtcNow < deadline && got.TryTake(out var e, 100))
                {
                    if (e.Pid != p.Id) continue;
                    fromCreate.Add((e.ReceivedUtc - e.StartedUtc).TotalMilliseconds);
                    fromStartCall.Add((e.ReceivedUtc - before).TotalMilliseconds);
                    break;
                }
                p.Kill();
                Thread.Sleep(100);
            }
            Report("etw-latency: process created → FABX receives it", fromCreate, Iterations);
            Report("etw-latency: Process.Start called → FABX receives it", fromStartCall, Iterations);
        }

        private static bool TryTakeFor(BlockingCollection<FileAccessEvent> events, int pid, TimeSpan timeout, out FileAccessEvent? match)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                if (events.TryTake(out var e, 100) && e.Pid == pid) { match = e; return true; }
            }
            match = null;
            return false;
        }

        private static void Report(string name, List<double> ms, int attempts)
        {
            if (ms.Count == 0) { Console.WriteLine($"{name}: no samples (0/{attempts})"); return; }
            var sorted = ms.OrderBy(x => x).ToArray();
            double P(double q) => sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(q * sorted.Length) - 1)];
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "{0}: n={1}/{2} p50={3:F1} ms p95={4:F1} ms max={5:F1} ms", name, sorted.Length, attempts, P(0.5), P(0.95), sorted[sorted.Length - 1]));
        }

        private static Process StartHelper(params string[] args)
        {
            var psi = new ProcessStartInfo(Helper, string.Join(" ", args.Select(a => "\"" + a + "\""))) { UseShellExecute = false, CreateNoWindow = true };
            return Process.Start(psi)!;
        }

        private static string NewPath(string relative)
        {
            var path = Path.Combine(Root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            return path;
        }

        private static string NewFile(string relative)
        {
            var path = NewPath(relative);
            File.WriteAllText(path, "fake");
            return path;
        }

        private static DateTime[] ReadTicks(string resultFile) =>
            File.ReadAllLines(resultFile).Select(l => new DateTime(Math.Max(0, long.Parse(l, CultureInfo.InvariantCulture)), DateTimeKind.Utc)).ToArray();

        private static void Cleanup()
        {
            if (_originalAudit is { } original)
            {
                try { AuditPolicy.SetFileSystem(original); } catch (Exception e) { Console.Error.WriteLine("Could not restore audit policy: " + e.Message); }
            }
            try { Directory.Delete(Root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
