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
        public void Fake_stealer_loses_internet_and_is_frozen_at_the_decoy()
        {
            Elevation.RequireAdmin();
            var stealer = CopyToOwnFolder("FABX.FakeStealer.exe", "FABX.Core.dll");   // user-writable folder, unsigned
            var root = TempFiles.NewPath("Exodus");
            var decoy = Path.Combine(root, @"exodus.wallet\seed.seco");
            var config = WriteConfig(new DecoySpec { Path = decoy, Root = root, Content = "binary", Label = "cartera de prueba" });
            var state = TempFiles.NewDir("state");
            var group = NewFirewallGroup();
            Seed(state, adminRunFor: new[] { stealer }, internetFor: Array.Empty<string>());   // it runs elevated: allowed, but no internet
            using var service = StartServiceExe(ConsoleArgs(config, state, group));
            var lines = ReadLines(service);
            Process? p = null;
            try
            {
                var seen = new System.Collections.Generic.List<string>();
                Assert.True(WaitForLine(lines, "FABX en marcha", TimeSpan.FromSeconds(30), seen), string.Join(" | ", seen));
                // FABX planted it (read from its inventory: this test host touching the decoy would be a decoy open)
                Assert.Contains(new StateStore(state).Load().Inventory, i => string.Equals(i.Path, decoy, StringComparison.OrdinalIgnoreCase));
                p = StartWithOutput(stealer, $"--config \"{config}\" --test-file \"{TempFiles.NewPath("vigilado.txt")}\" --wait-ms 2000", out var output);
                Assert.True(SpinWait.SpinUntil(() => output.Any(l => l.StartsWith("Capa 1: abriendo")), 20000), string.Join(" | ", output));
                Thread.Sleep(2500);
                Assert.Contains(output, l => l.Contains("BLOQUEADO"));
                Assert.DoesNotContain(output, l => l.Contains("he podido abrir el cebo"));
                Assert.True(IsSuspended(p));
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

        [Fact] // without FABX the fake stealer says so, and it never reads or sends anything
        public void Fake_stealer_runs_harmlessly_without_fabx()
        {
            var stealer = CopyToOwnFolder("FABX.FakeStealer.exe", "FABX.Core.dll");
            var testFile = TempFiles.NewPath("vigilado.txt");
            using var p = StartWithOutput(stealer, $"--config \"{TempFiles.NewPath("no-existe.json")}\" --test-file \"{testFile}\" --wait-ms 0", out var output);
            Assert.True(p.WaitForExit(15000));
            p.WaitForExit();
            Assert.Equal(0, p.ExitCode);
            Assert.Contains(output, l => l.Contains("inofensivo"));
            Assert.Contains(output, l => l.StartsWith("Capa 3 (internet):"));
            Assert.Contains(output, l => l.Contains("sigo funcionando"));
            Assert.Contains(output, l => l.Contains("no encontré ningún cebo"));
            Assert.True(File.Exists(testFile));
        }
    }
}
