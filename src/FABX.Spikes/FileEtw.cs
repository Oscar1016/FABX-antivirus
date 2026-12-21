using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Fabx.Core.Freezing;
using Fabx.Core.Oplocks;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Kernel;
using Microsoft.Diagnostics.Tracing.Session;

namespace Fabx.Spikes
{
    /// <summary>
    /// Spike: kernel FileIO "create" events over ETW as a faster alternative to Security-log auditing.
    /// Measures latency (open → event, with pid), CPU cost of watching every open, and whether the
    /// event arrives while an oplock holds the opener (so it can be frozen before reading).
    /// </summary>
    internal static class FileEtw
    {
        private sealed class Hit
        {
            public Hit(int pid, DateTime received) { Pid = pid; Received = received; }
            public int Pid { get; }
            public DateTime Received { get; }
        }

        public static void Measure(int iterations, string root, string helper)
        {
            var hits = new ConcurrentDictionary<string, BlockingCollection<Hit>>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            TraceEventSession session;
            try { session = new TraceEventSession("FABX-FileSpike") { StopOnDispose = true }; }
            catch (Exception e) { Console.WriteLine("file-etw: could not create session: " + e.Message); return; }
            using (session)
            {
                // The kernel provider must be enabled before touching session.Source.
                try { session.EnableKernelProvider(KernelTraceEventParser.Keywords.FileIOInit); }
                catch (Exception e) { Console.WriteLine("file-etw: kernel provider refused: " + e.Message); return; }
                session.Source.Kernel.FileIOCreate += (FileIOCreateTraceData d) =>
                {
                    Interlocked.Increment(ref total);
                    if (hits.TryGetValue(d.FileName, out var queue)) queue.Add(new Hit(d.ProcessID, DateTime.UtcNow));
                };
                var thread = new Thread(() => session.Source.Process()) { IsBackground = true };
                thread.Start();
                using var flusher = new Timer(_ => { try { session.Flush(); } catch (InvalidOperationException) { } }, null, 20, 20);
                Thread.Sleep(1000);

                MeasureCpu(() => Interlocked.Read(ref total));
                MeasureLatency(iterations, root, helper, hits);
                MeasureOplockHold(iterations, root, helper, hits);
            }
        }

        private static void MeasureCpu(Func<long> total)
        {
            var me = Process.GetCurrentProcess();
            var cpu0 = me.TotalProcessorTime; var t0 = DateTime.UtcNow; var n0 = total();
            Thread.Sleep(10_000);
            me.Refresh();
            var seconds = (DateTime.UtcNow - t0).TotalSeconds;
            var cpuPct = (me.TotalProcessorTime - cpu0).TotalSeconds / seconds / Environment.ProcessorCount * 100;
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "file-etw: CPU while watching all opens: {0:F2} % of the machine ({1} cores), {2:F0} opens/s system-wide",
                cpuPct, Environment.ProcessorCount, (total() - n0) / seconds));
        }

        private static void MeasureLatency(int iterations, string root, string helper, ConcurrentDictionary<string, BlockingCollection<Hit>> hits)
        {
            var latencies = new List<double>();
            var pidOk = 0;
            for (var i = 0; i < iterations; i++)
            {
                var file = NewFile(root, $"file-etw-{i}");
                var queue = hits[file] = new BlockingCollection<Hit>();
                var result = file + ".result";
                using var p = Start(helper, file, result);
                p.WaitForExit();
                var before = new DateTime(long.Parse(File.ReadAllLines(result)[0], CultureInfo.InvariantCulture), DateTimeKind.Utc);
                var deadline = DateTime.UtcNow.AddSeconds(2);
                while (DateTime.UtcNow < deadline)
                {
                    if (!queue.TryTake(out var hit, 50)) continue;
                    if (hit.Pid != p.Id) continue;
                    latencies.Add((hit.Received - before).TotalMilliseconds);
                    pidOk++;
                    break;
                }
                hits.TryRemove(file, out _);
            }
            Report("file-etw: open → FABX receives it (right pid)", latencies, iterations);
        }

        private static void MeasureOplockHold(int iterations, string root, string helper, ConcurrentDictionary<string, BlockingCollection<Hit>> hits)
        {
            var frozenDuringHold = 0;
            var frozenBeforeRead = 0;
            var breakToEvent = new List<double>();
            for (var i = 0; i < iterations; i++)
            {
                var file = NewFile(root, $"oplock-etw-{i}");
                var queue = hits[file] = new BlockingCollection<Hit>();
                var self = Process.GetCurrentProcess().Id;
                int frozenPid = 0;
                DateTime frozenAt = default;
                using var guard = new OplockGuard(file, TimeSpan.FromSeconds(1.5), (_, ct) =>
                {
                    var breakAt = DateTime.UtcNow;
                    var deadline = breakAt.AddSeconds(1);
                    while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
                    {
                        if (!queue.TryTake(out var hit, 10)) continue;
                        if (hit.Pid == self) continue; // our own guard handle
                        breakToEvent.Add((hit.Received - breakAt).TotalMilliseconds);
                        if (ProcessFreezer.Suspend(hit.Pid, Fabx.Core.Identity.ProcessIdentity.StartTimeOf(hit.Pid) ?? default)) { frozenPid = hit.Pid; frozenAt = DateTime.UtcNow; Interlocked.Increment(ref frozenDuringHold); }
                        break;
                    }
                    return Task.CompletedTask;
                });
                guard.Arm();
                while (queue.TryTake(out _)) { } // drop the guard's own open

                var result = file + ".result";
                using var p = Start(helper, file, result);
                Thread.Sleep(2000);
                if (frozenPid == p.Id)
                {
                    ProcessFreezer.Resume(p.Id);
                    p.WaitForExit(3000);
                    var after = File.Exists(result)
                        ? new DateTime(long.Parse(File.ReadAllLines(result)[1], CultureInfo.InvariantCulture), DateTimeKind.Utc)
                        : DateTime.MaxValue;
                    if (after >= frozenAt) frozenBeforeRead++;
                }
                if (!p.HasExited) p.Kill();
                guard.Dispose();
                hits.TryRemove(file, out _);
            }
            Console.WriteLine($"oplock-etw: reader identified and frozen while held: {frozenDuringHold}/{iterations}");
            Console.WriteLine($"oplock-etw: frozen before reading a byte: {frozenBeforeRead}/{iterations}");
            Report("oplock-etw: break → file event received", breakToEvent, iterations);
        }

        private static string NewFile(string root, string name)
        {
            var file = Path.Combine(root, name, "Login Data");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "fake");
            return file;
        }

        private static Process Start(string helper, string file, string result) =>
            Process.Start(new ProcessStartInfo(helper, $"open \"{file}\" \"{result}\"") { UseShellExecute = false, CreateNoWindow = true })!;

        private static void Report(string name, List<double> ms, int attempts)
        {
            if (ms.Count == 0) { Console.WriteLine($"{name}: no samples (0/{attempts})"); return; }
            var sorted = ms.OrderBy(x => x).ToArray();
            double P(double q) => sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(q * sorted.Length) - 1)];
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "{0}: n={1}/{2} p50={3:F1} ms p95={4:F1} ms max={5:F1} ms", name, sorted.Length, attempts, P(0.5), P(0.95), sorted[sorted.Length - 1]));
        }
    }
}
