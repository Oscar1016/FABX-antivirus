using System;
using System.IO;
using System.Linq;
using Fabx.Core.Decoys;
using Fabx.Core.State;
using Fabx.Core.Tests;
using Xunit;
using static Fabx.Service.Tests.ServiceTestTools;

namespace Fabx.Service.Tests
{
    public class RetireCommandTests
    {
        [Fact, Trait("Category", "RequiresAdmin")] // --state gets permissions for administrators only
        public void Retire_decoys_command_removes_planted_decoys()
        {
            Elevation.RequireAdmin();
            var p = TestDecoys.Profile("ana");
            var stateDir = TempFiles.NewDir("state");
            var store = new StateStore(stateDir);
            var s = store.Load();
            var file = DecoyPlanter.Plant(TestDecoys.Config(TestDecoys.Exodus), new[] { p }, s, DateTime.UtcNow).Created.Single();
            store.Save(s);
            var (code, output) = RunServiceExe("--retire-decoys", "--state", stateDir);
            Assert.True(code == 0, output);
            Assert.Contains("Retirados: 1", output);
            Assert.False(File.Exists(file));
            Assert.Empty(new StateStore(stateDir).Load().Inventory);
        }
    }
}
