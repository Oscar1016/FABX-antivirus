using System;
using System.IO;
using System.Linq;
using Fabx.Core.Config;
using Fabx.Core.Decoys;
using Fabx.Core.Engine;
using Fabx.Core.Identity;
using Fabx.Core.State;
using Xunit;
using static Fabx.Core.Tests.TestDecoys;

namespace Fabx.Core.Tests
{
    // Decoys made by an older FABX carry the old fixed templates and the installation date: the first start of a newer FABX renews them.
    public partial class FabxEngineTests
    {
        /// <summary>A state dir holding decoys planted "by an older version" (no decoyGeneration saved).</summary>
        private static (string StateDir, UserProfile Profile, Fabx.Core.Config.FabxConfig Config, string File) OldInstall()
        {
            var profile = Profile("ana");
            var config = TestDecoys.Config(Exodus);
            var dir = TempFiles.NewDir("state");
            var store = new StateStore(dir);
            var state = store.Load();
            var file = DecoyPlanter.Plant(config, new[] { profile }, state, DateTime.UtcNow).Created.Single();
            store.Save(state);
            Assert.Equal(1, new StateStore(dir).Load().DecoyGeneration);   // a state without the field is generation 1
            return (dir, profile, config, file);
        }

        [Fact]
        public void The_first_start_of_a_newer_fabx_retires_the_old_decoys_and_plants_them_again_once()
        {
            var (dir, profile, config, file) = OldInstall();
            var oldHash = ProcessIdentity.Sha256Of(file);
            var (engine, fake) = NewEngine(config: config, profile: profile, stateDir: dir);

            engine.RenewAndPrepareDecoys();

            Assert.True(File.Exists(file));
            Assert.NotEqual(oldHash, ProcessIdentity.Sha256Of(file));   // a new decoy, from the current templates
            Assert.Equal(FabxState.CurrentDecoyGeneration, engine.CurrentState.DecoyGeneration);
            Assert.Equal(FabxState.CurrentDecoyGeneration, new StateStore(dir).Load().DecoyGeneration);   // saved
            Assert.Contains(fake.Alerts, a => a.Verdict == Verdict.LogOnly && a.Reason == "cebos renovados: 1");
            Assert.Equal(new[] { file }, engine.DecoyPaths);   // and intact
        }

        [Fact]
        public void Renewing_the_decoys_is_idempotent()
        {
            var (dir, profile, config, file) = OldInstall();
            var (engine, _) = NewEngine(config: config, profile: profile, stateDir: dir);
            engine.RenewAndPrepareDecoys();
            var hash = ProcessIdentity.Sha256Of(file);

            var (again, fake) = NewEngine(config: config, profile: profile, stateDir: dir);   // the next start
            again.RenewAndPrepareDecoys();

            Assert.Equal(hash, ProcessIdentity.Sha256Of(file));
            Assert.DoesNotContain(fake.Alerts, a => a.Reason.StartsWith("cebos renovados"));
        }

        [Fact]
        public void A_decoy_that_cannot_be_retired_stays_and_the_renewal_is_tried_again_at_the_next_start()
        {
            var (dir, profile, config, file) = OldInstall();
            var oldHash = ProcessIdentity.Sha256Of(file);
            var (engine, _) = NewEngine(config: config, profile: profile, stateDir: dir);
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))   // in use: it cannot be deleted now
                engine.RenewAndPrepareDecoys();
            Assert.Equal(oldHash, ProcessIdentity.Sha256Of(file));
            Assert.Equal(1, engine.CurrentState.DecoyGeneration);

            var (next, _) = NewEngine(config: config, profile: profile, stateDir: dir);
            next.RenewAndPrepareDecoys();
            Assert.NotEqual(oldHash, ProcessIdentity.Sha256Of(file));
            Assert.Equal(FabxState.CurrentDecoyGeneration, next.CurrentState.DecoyGeneration);
        }

        [Fact]
        public void A_new_install_has_nothing_to_renew_and_says_nothing()
        {
            var profile = Profile("ana");
            var (engine, fake) = NewEngine(config: TestDecoys.Config(Exodus), profile: profile);
            engine.RenewAndPrepareDecoys();
            Assert.Equal(FabxState.CurrentDecoyGeneration, engine.CurrentState.DecoyGeneration);
            Assert.Single(engine.DecoyPaths);
            Assert.DoesNotContain(fake.Alerts, a => a.Reason.StartsWith("cebos renovados"));
        }
    }
}
