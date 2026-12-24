using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Fabx.Core.Config;
using Fabx.Core.Network;
using Fabx.Core.State;
using Fabx.Core.Tests;
using Xunit;
using static Fabx.Service.Tests.ServiceTestTools;

namespace Fabx.Service.Tests
{
    public class EndToEndTests
    {
        private readonly Xunit.Abstractions.ITestOutputHelper _output;

        public EndToEndTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

        [Fact, Trait("Category", "RequiresAdmin")]
        public void Fake_stealer_is_frozen_at_the_decoy_and_loses_its_internet_while_frozen()
        {
            Elevation.RequireAdmin();
            var stealer = CopyToOwnFolder("FABX.FakeStealer.exe", "FABX.Core.dll");   // user-writable folder, unsigned
            var root = TempFiles.NewPath("Exodus");
            var decoy = Path.Combine(root, @"exodus.wallet\seed.seco");
            var config = WriteConfig(new DecoySpec { Path = decoy, Root = root, Content = "binary", Label = "cartera de prueba" });
            var state = TempFiles.NewDir("state");
            var group = NewFirewallGroup();
            Seed(state);
            using var service = StartServiceExe(ConsoleArgs(config, state, group));
            var lines = ReadLines(service);
            Process? p = null;
            try
            {
                var seen = new System.Collections.Generic.List<string>();
                Assert.True(WaitForLine(lines, "FABX en marcha", TimeSpan.FromSeconds(30), seen), string.Join(" | ", seen));
                // FABX planted it (read from its inventory: this test host touching the decoy would be a decoy open)
                Assert.Contains(new StateStore(state).Load().Inventory, i => string.Equals(i.Path, decoy, StringComparison.OrdinalIgnoreCase));
                p = StartWithOutput(stealer, $"--config \"{config}\" --test-file \"{TempFiles.NewPath("vigilado.txt")}\" --wait-ms 2000 --lang es", out var output);
                Assert.True(SpinWait.SpinUntil(() => output.Any(l => l.StartsWith("Capa 1: abriendo")), 20000), string.Join(" | ", output));
                Thread.Sleep(2500);
                Assert.DoesNotContain(output, l => l.Contains("he podido abrir el cebo"));
                Assert.True(IsSuspended(p));
                // Caught touching a secret: frozen, and cut off from the internet too (not by precaution: a thief somebody wakes cannot send).
                Assert.Contains(stealer, new WindowsFirewallQuarantine(group).BlockedPaths()!, StringComparer.OrdinalIgnoreCase);
            }
            finally
            {
                if (!service.HasExited)
                {
                    service.StandardInput.WriteLine();
                    if (!service.WaitForExit(5000)) service.Kill();
                }
                ResumeEverythingFrozen(state, _output.WriteLine);
                if (p is { HasExited: false }) p.Kill();
                new WindowsFirewallQuarantine(group).RemoveAll();
            }
        }

        [Fact, Trait("Category", "RequiresAdmin")]
        public void A_frozen_thief_that_another_program_wakes_is_closed_within_two_seconds()
        {
            Elevation.RequireAdmin();
            // The thief: a copy of the test helper in a folder of its own (unsigned, like a download; FABX moves the culprit's file to the
            // quarantine) that opens the decoy and goes on running, as a real thief would once woken.
            var thiefExe = CopyToOwnFolder("FABX.TestHelper.exe", "FABX.TestHelper.exe.config", "FABX.Core.dll", "FABX.Ui.dll");
            var root = TempFiles.NewPath("Exodus");
            var decoy = Path.Combine(root, @"exodus.wallet\seed.seco");
            var config = WriteConfig(new DecoySpec { Path = decoy, Root = root, Content = "binary", Label = "cartera de prueba" });
            var state = TempFiles.NewDir("state");
            var group = NewFirewallGroup();
            Seed(state);
            using var service = StartServiceExe(ConsoleArgs(config, state, group));
            var lines = ReadLines(service);
            Process? thief = null;
            try
            {
                var seen = new System.Collections.Generic.List<string>();
                Assert.True(WaitForLine(lines, "FABX en marcha", TimeSpan.FromSeconds(30), seen), string.Join(" | ", seen));
                // FABX planted it (read from its inventory: this test host touching the decoy would be a decoy open).
                Assert.Contains(new StateStore(state).Load().Inventory, i => string.Equals(i.Path, decoy, StringComparison.OrdinalIgnoreCase));
                thief = Process.Start(new ProcessStartInfo(thiefExe, $"open-wait \"{decoy}\"") { UseShellExecute = false, CreateNoWindow = true })!;
                Assert.True(SpinWait.SpinUntil(() => IsSuspended(thief), 20000), "FABX did not freeze the thief");

                // A second program of the same user wakes it (NtResumeProcess): FABX must notice at once and close it.
                using (var waker = Fabx.Core.Tests.TestHelper.Start("resume", thief.Id.ToString()))
                    Assert.True(waker.WaitForExit(10000));
                var woken = DateTime.UtcNow;
                Assert.True(thief.WaitForExit(2000), "the woken thief was not closed within 2 s");
                Assert.True(DateTime.UtcNow - woken < TimeSpan.FromSeconds(2.5));
                Assert.Equal(1, thief.ExitCode);   // ended by FABX, not by itself

                service.StandardInput.WriteLine();
                Assert.True(service.WaitForExit(5000));
                var history = File.ReadAllText(Path.Combine(state, "history.jsonl"));
                Assert.Contains("Otro programa intentó descongelar a FABX.TestHelper.exe", history);
                Assert.Empty(new StateStore(state).Load().Pending);
                Assert.False(File.Exists(thiefExe), "its file should be in the quarantine");
            }
            finally
            {
                if (!service.HasExited)
                {
                    service.StandardInput.WriteLine();
                    if (!service.WaitForExit(5000)) service.Kill();
                }
                ResumeEverythingFrozen(state, _output.WriteLine);
                if (thief is { HasExited: false }) thief.Kill();
                new WindowsFirewallQuarantine(group).RemoveAll();
            }
        }

        [Fact, Trait("Category", "RequiresAdmin")]
        public void A_second_thief_is_frozen_while_a_padded_first_one_is_still_being_identified()
        {
            Elevation.RequireAdmin();
            var alongside = new[] { "FABX.TestHelper.exe.config", "FABX.Core.dll", "FABX.Ui.dll" };
            var padded = CopyToOwnFolder("FABX.TestHelper.exe", alongside);
            var small = CopyToOwnFolder("FABX.TestHelper.exe", alongside);
            var rootA = TempFiles.NewPath("Exodus");
            var rootB = TempFiles.NewPath("Exodus");
            var decoyA = Path.Combine(rootA, @"exodus.wallet\seed.seco");
            var decoyB = Path.Combine(rootB, @"exodus.wallet\seed.seco");
            var config = WriteConfig(
                new DecoySpec { Path = decoyA, Root = rootA, Content = "binary", Label = "cartera de prueba A" },
                new DecoySpec { Path = decoyB, Root = rootB, Content = "binary", Label = "cartera de prueba B" });
            var state = TempFiles.NewDir("state");
            var group = NewFirewallGroup();
            Process? service = null, first = null, second = null;
            try
            {
                // Zeros after the end of an exe change nothing it does, and make it slow to hash (nothing is written: they read as zeros).
                using (var stream = new FileStream(padded, FileMode.Open, FileAccess.Write))
                    stream.SetLength(2L << 30);
                Seed(state);
                service = StartServiceExe(ConsoleArgs(config, state, group));
                var lines = ReadLines(service);
                var seen = new System.Collections.Generic.List<string>();
                Assert.True(WaitForLine(lines, "FABX en marcha", TimeSpan.FromSeconds(30), seen), string.Join(" | ", seen));
                var planted = new StateStore(state).Load().Inventory;
                foreach (var decoy in new[] { decoyA, decoyB })
                    Assert.Contains(planted, i => string.Equals(i.Path, decoy, StringComparison.OrdinalIgnoreCase));

                first = Process.Start(new ProcessStartInfo(padded, $"open-wait \"{decoyA}\"") { UseShellExecute = false, CreateNoWindow = true })!;
                Assert.True(SpinWait.SpinUntil(() => IsSuspended(first), 60000), "FABX did not freeze the padded thief");
                var started = Stopwatch.StartNew();
                second = Process.Start(new ProcessStartInfo(small, $"open-wait \"{decoyB}\"") { UseShellExecute = false, CreateNoWindow = true })!;
                Assert.True(SpinWait.SpinUntil(() => IsSuspended(second), 60000), "FABX did not freeze the second thief");
                _output.WriteLine($"second thief frozen {started.ElapsedMilliseconds} ms after its start");
                // The property itself, whatever the runner's speed: it did not wait for the padded one to be identified.
                Assert.True(new StateStore(state).TryReadOnly(out var early, out var readError), readError?.Es);
                Assert.DoesNotContain(early!.Pending, m => m.Pid == first.Id);

                var pids = new[] { first.Id, second.Id };
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Thread.Sleep(200);
                    return new StateStore(state).TryReadOnly(out var now, out _) && pids.All(pid => now!.Pending.Any(m => m.Pid == pid));
                }, 120000), "both thieves should end up frozen in the state");
                _output.WriteLine($"both thieves in the state {started.ElapsedMilliseconds} ms after the second one's start");
                Assert.True(IsSuspended(first));
                Assert.True(IsSuspended(second));
            }
            finally
            {
                if (service is { HasExited: false })
                {
                    service.StandardInput.WriteLine();
                    if (!service.WaitForExit(5000)) service.Kill();
                }
                ResumeEverythingFrozen(state, _output.WriteLine);
                foreach (var thief in new[] { first, second })
                    if (thief is { HasExited: false }) { thief.Kill(); thief.WaitForExit(5000); }
                new WindowsFirewallQuarantine(group).RemoveAll();
                service?.Dispose();
                File.Delete(padded);
            }
        }

        [Fact, Trait("Category", "RequiresAdmin")] // its application is open, so FABX does not hold the file and nothing but the freeze stops the reader
        public void With_the_application_open_a_padded_thief_is_frozen_before_it_is_identified()
        {
            Elevation.RequireAdmin();
            var padded = CopyToOwnFolder("FABX.TestHelper.exe", "FABX.TestHelper.exe.config", "FABX.Core.dll", "FABX.Ui.dll");
            var secret = TempFiles.NewPath("Login Data");
            File.WriteAllText(secret, "prueba");
            var config = new FabxConfig();
            // The "application": a program signed by Microsoft that does nothing with the file.
            config.GuardedFiles.Add(new GuardedFileSpec { Path = secret, Label = "contrase\u00f1as de prueba", Owners = { new OwnerSpec { ExeName = "PING.EXE", Signer = "Microsoft Windows" } } });
            var state = TempFiles.NewDir("state");
            var group = NewFirewallGroup();
            Process? application = null, service = null, thief = null;
            try
            {
                using (var stream = new FileStream(padded, FileMode.Open, FileAccess.Write))
                    stream.SetLength(2L << 30);   // zeros after the end of an exe: slow to hash, and nothing it does changes
                Seed(state);
                application = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "PING.EXE"), "-n 600 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true })!;
                service = StartServiceExe(ConsoleArgs(WriteConfig(config), state, group));
                var lines = ReadLines(service);
                var seen = new System.Collections.Generic.List<string>();
                Assert.True(WaitForLine(lines, "FABX en marcha", TimeSpan.FromSeconds(30), seen), string.Join(" | ", seen));

                bool InTheState() => new StateStore(state).TryReadOnly(out var now, out _) && now!.Pending.Any(m => m.Pid == thief!.Id);
                var started = Stopwatch.StartNew();
                thief = Process.Start(new ProcessStartInfo(padded, $"open-wait \"{secret}\"") { UseShellExecute = false, CreateNoWindow = true })!;
                Assert.True(SpinWait.SpinUntil(() => IsSuspended(thief), 60000), "FABX did not freeze the thief");
                _output.WriteLine($"thief frozen {started.ElapsedMilliseconds} ms after its start");
                Thread.Sleep(200);
                Assert.False(InTheState(), "it was only frozen once it was identified");
                Assert.True(IsSuspended(thief));
                Assert.True(SpinWait.SpinUntil(() => { Thread.Sleep(200); return InTheState(); }, 120000), "the thief should end up frozen in the state");
                _output.WriteLine($"thief identified {started.ElapsedMilliseconds} ms after its start");
                Assert.True(IsSuspended(thief));
                Assert.False(IsSuspended(application));
            }
            finally
            {
                if (service is { HasExited: false })
                {
                    service.StandardInput.WriteLine();
                    if (!service.WaitForExit(5000)) service.Kill();
                }
                ResumeEverythingFrozen(state, _output.WriteLine);
                foreach (var p in new[] { thief, application })
                    if (p is { HasExited: false }) { p.Kill(); p.WaitForExit(5000); }
                new WindowsFirewallQuarantine(group).RemoveAll();
                service?.Dispose();
                File.Delete(padded);
            }
        }

        [Theory] // without FABX the fake stealer says so, and it never reads or sends anything
        [InlineData("es", "inofensivo", "Internet:", "sigo funcionando", "no encontré ningún cebo")]
        [InlineData("en", "harmless", "Internet:", "I am still running", "I found no decoy")]
        public void Fake_stealer_runs_harmlessly_without_fabx(string language, string harmless, string internet, string running, string noDecoy)
        {
            var stealer = CopyToOwnFolder("FABX.FakeStealer.exe", "FABX.Core.dll");
            var testFile = TempFiles.NewPath("vigilado.txt");
            using var p = StartWithOutput(stealer, $"--config \"{TempFiles.NewPath("no-existe.json")}\" --test-file \"{testFile}\" --wait-ms 0 --lang {language}", out var output);
            Assert.True(p.WaitForExit(15000));
            p.WaitForExit();
            Assert.Equal(0, p.ExitCode);
            Assert.Contains(output, l => l.Contains(harmless));
            Assert.Contains(output, l => l.StartsWith(internet));
            Assert.Contains(output, l => l.Contains(running));
            Assert.Contains(output, l => l.Contains(noDecoy));
            Assert.True(File.Exists(testFile));
        }
    }
}
