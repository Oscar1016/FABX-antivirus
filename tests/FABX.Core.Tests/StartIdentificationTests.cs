using System;
using System.Diagnostics;
using System.Threading;
using Fabx.Core.Config;
using Fabx.Core.Engine;
using Xunit;

namespace Fabx.Core.Tests
{
    // 0.3.0: starting a program has no consequence, so an ordinary start is not even hashed.
    public partial class FabxEngineTests
    {
        private static void HandleStart(FabxEngine engine, Process p, int? parentPid = null) =>
            engine.Handle(new ProcessStarted(p.Id, DateTime.UtcNow, parentPid ?? Process.GetCurrentProcess().Id), who: null);

        [Fact]
        public void An_ordinary_program_start_is_not_identified()
        {
            var (engine, fake) = NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(200);
                HandleStart(engine, p);
                Assert.Equal(0, engine.IdentifyCount);
                Assert.Empty(fake.Frozen);
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void A_browser_start_is_identified()
        {
            var config = FabxConfig.SafeDefault();
            config.Browsers.Add("FABX.TestHelper.exe");
            var (engine, _) = NewEngine(config: config);
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(200);
                HandleStart(engine, p);
                Assert.True(engine.IdentifyCount > 0);
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void A_start_with_the_exe_name_of_a_guarded_files_owner_is_identified()
        {
            var real = TempFiles.NewFile("Login Data");
            var (engine, _) = NewEngine(config: FabxEngineIntegrationTests.GuardedConfig(real, ownerExe: "FABX.TestHelper.exe"), profile: Profiles.NewProfile("ana"));
            engine.SelfCheck();   // resolves the guarded files
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(200);
                HandleStart(engine, p);
                Assert.True(engine.IdentifyCount > 0);
            }
            finally { p.Kill(); }
        }
    }
}
