using System;
using System.IO;
using System.Threading;
using Fabx.Core.Freezing;
using Fabx.Core.Network;
using Fabx.Core.Tests;
using Xunit;
using static Fabx.Service.Tests.ServiceTestTools;

namespace Fabx.Service.Tests
{
    public class ConsoleModeTests
    {
        private readonly Xunit.Abstractions.ITestOutputHelper _output;

        public ConsoleModeTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

        [Fact, Trait("Category", "RequiresAdmin")]
        public void Console_mode_freezes_a_decoy_reader_and_stops_cleanly()
        {
            Elevation.RequireAdmin();
            // An absolute decoy path without tokens: PathPattern returns it as it is for every profile.
            var decoy = TempFiles.NewFile(@"José Núñez\wallet.dat");
            var config = WriteConfig(decoy);
            var state = TempFiles.NewDir("state");
            var group = NewFirewallGroup();
            Seed(state, decoy);   // FABX created this decoy
            using var service = StartServiceExe(ConsoleArgs(config, state, group));
            var lines = ReadLines(service);
            try
            {
                var seen = new System.Collections.Generic.List<string>();
                var running = WaitForLine(lines, "FABX en marcha", TimeSpan.FromSeconds(30), seen);
                Assert.True(running, "the service did not report it was running. Exited: " + service.HasExited
                    + (service.HasExited ? " (code " + service.ExitCode + ")" : "") + ". Output: " + string.Join(" | ", seen));
                // Review M3: as SYSTEM it must not follow a folder link a standard user made.
                Assert.True(RedirectionGuardEnforced(service), "Redirection Guard is not on");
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
                ResumeEverythingFrozen(state, _output.WriteLine);
                new WindowsFirewallQuarantine(group).RemoveAll();
            }
        }

        [Fact] // only a test group may replace FABX's: another group's rules are never touched
        public void Console_mode_refuses_a_firewall_group_that_is_not_fabx()
        {
            var (code, output) = RunServiceExe("--console", "--firewall-group", "Core Networking");
            Assert.NotEqual(0, code);
            Assert.Contains("--firewall-group", output);
        }

        [Theory] // limiting FABX to one process's children is for tests only: it comes with a test firewall group
        [InlineData(false, "1234")]
        [InlineData(true, "x")]
        [InlineData(true, "0")]
        public void Console_mode_refuses_a_scope_outside_tests_or_without_a_process(bool testGroup, string pid)
        {
            var args = testGroup
                ? new[] { "--console", "--firewall-group", NewFirewallGroup(), "--only-descendants-of", pid }
                : new[] { "--console", "--only-descendants-of", pid };
            var (code, output) = RunServiceExe(args);
            Assert.Equal(1, code);
            Assert.Contains("--only-descendants-of", output);
        }

        [Theory] // the tray's trusted folder is replaced only by tests: with their own firewall group and a folder that exists
        [InlineData(false, true)]
        [InlineData(true, false)]
        public void Console_mode_refuses_trusted_clients_outside_tests(bool testGroup, bool folderExists)
        {
            var folder = folderExists ? TempFiles.NewDir("trusted") : Path.Combine(Path.GetTempPath(), "fabx-no-such-" + Guid.NewGuid().ToString("N"));
            var args = testGroup
                ? new[] { "--console", "--firewall-group", NewFirewallGroup(), "--trusted-clients", folder }
                : new[] { "--console", "--trusted-clients", folder };
            var (code, output) = RunServiceExe(args);
            Assert.Equal(1, code);
            Assert.Contains("--trusted-clients", output);
        }

        [Fact] // two console FABX take each other's ETW sessions and freeze each other's programs
        public void Console_mode_refuses_to_start_while_another_console_fabx_runs()
        {
            using var other = new Mutex(true, Program.ConsoleMutexName, out var created);
            Assert.True(created, "another console FABX is running");
            var (code, output) = RunServiceExe("--console", "--firewall-group", NewFirewallGroup(), "--only-descendants-of", System.Diagnostics.Process.GetCurrentProcess().Id.ToString());
            Assert.Equal(2, code);
            // On a PC where FABX is installed and running, the service is the first reason it gives (it refuses for both).
            Assert.Contains(Program.ServiceIsRunning() ? "Para el servicio FABX" : "otro FABX", output);
        }
    }
}
