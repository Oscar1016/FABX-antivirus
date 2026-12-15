using System;
using System.IO;
using System.Linq;
using System.Text;
using Fabx.Installer.Actions;
using Xunit;

namespace Fabx.Installer.Tests
{
    public class ServiceRecoveryTests
    {
        [Fact]
        public void Recovery_RestartsAfter5s_30s_ThenEvery60s_ResetsAfterADay()
        {
            Assert.Equal("FABX", ServiceRecovery.ServiceName);
            Assert.Equal(new[] { 5000, 30000, 60000 }, ServiceRecovery.RestartDelaysMs);
            Assert.Equal(86400, ServiceRecovery.ResetPeriodSeconds);
            // SC_ACTION pairs: (SC_ACTION_RESTART = 1, delay), the last one repeats for every later failure
            Assert.Equal(new[] { 1, 5000, 1, 30000, 1, 60000 }, ServiceRecovery.ActionPairs(ServiceRecovery.RestartDelaysMs));
        }

        [Theory]
        [InlineData("es")]
        [InlineData("en")]
        public void TheCustomActionPackage_HoldsTheEntryPoints_TheRuntimeConfig_AndTheLibrary(string language)
        {
            using var db = new MsiDatabase(Built.Msi(language));
            Assert.NotEmpty(db.Query("SELECT `Name` FROM `Binary` WHERE `Name`='FabxActionsBinary'"));
            var entries = db.Query("SELECT `Target` FROM `CustomAction` WHERE `Source`='FabxActionsBinary'").Select(r => r[0]!).ToList();
            Assert.Equal(new[] { "FabxEndFabxProcesses", "FabxEndHelpersOnRemove", "FabxPrepareUninstall", "FabxServiceRecovery", "FabxSmartAppControlWarning", "FabxUninstallCleanup" }, entries.OrderBy(e => e, StringComparer.Ordinal).ToArray());

            // The packaged DLL (the one the .msi embeds) must carry the entry points, the .NET 4 runtime request and the managed library.
            var ca = Built.ActionsPackage();
            var bytes = File.ReadAllBytes(ca);
            var ascii = Encoding.ASCII.GetString(bytes);
            foreach (var entry in entries) Assert.Contains(entry, ascii);
            Assert.Contains("CustomAction.config", ascii);
            Assert.Contains("FabxActions.dll", ascii);
            Assert.Contains("WixToolset.Dtf.WindowsInstaller.dll", ascii);
        }
    }
}

namespace Fabx.Installer.Tests
{
    public class ServiceRecoveryAccessTests
    {
        [Fact]
        public void TheServiceIsOpenedWithChangeConfigAndStart_BecauseRestartActionsNeedBoth()
        {
            // ChangeServiceConfig2 with SC_ACTION_RESTART needs SERVICE_CHANGE_CONFIG (0x2) and SERVICE_START (0x10)
            Assert.Equal(0x0012u, ServiceRecovery.ServiceAccess);
        }

        [Fact]
        public void AlsoRestartsAServiceThatStopsWithAnErrorAtStart_FlagLevel4_True()
        {
            // SERVICE_CONFIG_FAILURE_ACTIONS_FLAG = 4, fFailureActionsOnNonCrashFailures = TRUE
            Assert.Equal(4u, ServiceRecovery.ServiceConfigFailureActionsFlag);
            Assert.Equal(1, ServiceRecovery.FailureActionsOnNonCrashFailures);
        }
    }
}
