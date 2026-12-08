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
        [Fact, Trait("Category", "RequiresAdmin")]
        public void Console_mode_freezes_a_decoy_reader_and_stops_cleanly()
        {
            Elevation.RequireAdmin();
            // An absolute decoy path without tokens: PathPattern returns it as it is for every profile.
            var decoy = TempFiles.NewFile(@"José Núñez\wallet.dat");
            var config = WriteConfig(decoy);
            var state = TempFiles.NewDir("state");
            var group = NewFirewallGroup();
            Seed(state, new[] { Fabx.Core.Tests.TestHelper.Path }, new[] { Fabx.Core.Tests.TestHelper.Path }, decoy);   // FABX created this decoy
            using var service = StartServiceExe("--console", "--config", config, "--state", state, "--firewall-group", group);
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
    }
}
