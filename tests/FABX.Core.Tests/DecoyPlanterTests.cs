using System;
using System.IO;
using System.Linq;
using Fabx.Core.Decoys;
using Fabx.Core.Identity;
using Fabx.Core.State;
using Xunit;
using static Fabx.Core.Tests.TestDecoys;

namespace Fabx.Core.Tests
{
    public class DecoyPlanterTests
    {
        private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void Plants_a_decoy_and_records_the_file_and_its_folders()
        {
            var p = Profile("José Núñez");
            var state = new FabxState();
            var r = DecoyPlanter.Plant(TestDecoys.Config(Exodus), new[] { p }, state, Now);
            var file = Path.Combine(p.ProfileDir, @"AppData\Roaming\Exodus\exodus.wallet\seed.seco");
            Assert.Equal(new[] { file }, r.Created);
            Assert.Empty(r.Skipped);
            Assert.Equal(ProcessIdentity.Sha256Of(file), state.Inventory.Single(i => i.Kind == CreatedKind.File).Sha256);
            Assert.Equal(2, state.Inventory.Count(i => i.Kind == CreatedKind.Folder));   // Exodus, exodus.wallet
            Assert.All(state.Inventory, i => Assert.Equal(Now, i.CreatedUtc));
        }

        [Fact]
        public void Planting_twice_creates_nothing_new()
        {
            var p = Profile("ana");
            var state = new FabxState();
            DecoyPlanter.Plant(TestDecoys.Config(Exodus, Electrum), new[] { p }, state, Now);
            var again = DecoyPlanter.Plant(TestDecoys.Config(Exodus, Electrum), new[] { p }, state, Now);
            Assert.Empty(again.Created);
            Assert.Empty(again.Skipped);
            Assert.Equal(2, state.Inventory.Count(i => i.Kind == CreatedKind.File));
        }

        [Fact]
        public void Never_touches_an_existing_file()
        {
            var p = Profile("ana", @"Desktop\contraseñas.txt");
            var file = Path.Combine(p.ProfileDir, @"Desktop\contraseñas.txt");
            var before = File.ReadAllBytes(file);
            var r = DecoyPlanter.Plant(TestDecoys.Config(DesktopText), new[] { p }, new FabxState(), Now);
            Assert.Empty(r.Created);
            Assert.Contains(r.Skipped, s => s.Reason.Contains("no es de FABX"));
            Assert.Equal(before, File.ReadAllBytes(file));
        }

        [Fact] // golden rule
        public void Skips_when_the_real_app_folder_exists()
        {
            var p = Profile("ana", @"AppData\Roaming\Exodus\exodus.conf.json");
            var r = DecoyPlanter.Plant(TestDecoys.Config(Exodus), new[] { p }, new FabxState(), Now);
            Assert.Empty(r.Created);
            Assert.Contains(r.Skipped, s => s.Reason.Contains("aplicación real"));
            Assert.False(Directory.Exists(Path.Combine(p.ProfileDir, @"AppData\Roaming\Exodus\exodus.wallet")));
        }

        [Fact]
        public void Skips_when_a_real_app_marker_exists()
        {
            var p = Profile("ana", @"AppData\Local\exodus\Update.exe");
            var r = DecoyPlanter.Plant(TestDecoys.Config(Exodus), new[] { p }, new FabxState(), Now);
            Assert.Empty(r.Created);
            Assert.Contains(r.Skipped, s => s.Reason.Contains("aplicación real"));
            Assert.False(Directory.Exists(Path.Combine(p.ProfileDir, @"AppData\Roaming\Exodus")));
        }

        [Fact]
        public void Never_creates_the_profile_folders_themselves()
        {
            var p = Profiles.NewProfile("sin appdata");
            var r = DecoyPlanter.Plant(TestDecoys.Config(Exodus), new[] { p }, new FabxState(), Now);
            Assert.Empty(r.Created);
            Assert.Contains(r.Skipped, s => s.Reason.Contains("no existe la carpeta"));
            Assert.False(Directory.Exists(Path.Combine(p.ProfileDir, "AppData")));
        }

        [Fact] // Review Focus 2
        public void Refuses_a_junction_in_the_path()
        {
            var p = Profiles.NewProfile("ana", @"AppData\keep.txt");   // no Roaming: the junction takes its place
            var target = TempFiles.NewDir("elsewhere");
            Junction.Create(Path.Combine(p.ProfileDir, @"AppData\Roaming"), target);
            var r = DecoyPlanter.Plant(TestDecoys.Config(Exodus), new[] { p }, new FabxState(), Now);
            Assert.Empty(r.Created);
            Assert.Contains(r.Skipped, s => s.Reason.Contains("enlace"));
            Assert.Empty(Directory.GetFileSystemEntries(target));
        }

        [Fact]
        public void Hidden_decoys_are_hidden()
        {
            var p = Profile("ana", @"Desktop\keep.txt");
            var file = DecoyPlanter.Plant(TestDecoys.Config(DesktopText), new[] { p }, new FabxState(), Now).Created.Single();
            Assert.True(File.GetAttributes(file).HasFlag(FileAttributes.Hidden));
            Assert.StartsWith("correo: ", File.ReadAllText(file));
        }

        [Fact] // Review Focus 5
        public void A_profile_it_cannot_write_is_skipped_and_others_still_get_decoys()
        {
            var locked = Profile("bloqueado", @"AppData\Roaming\keep.txt");
            var ok = Profile("ana");
            using (Acl.DenyWrite(Path.Combine(locked.ProfileDir, @"AppData\Roaming")))
            {
                var r = DecoyPlanter.Plant(TestDecoys.Config(Exodus), new[] { locked, ok }, new FabxState(), Now);
                Assert.Single(r.Created);
                Assert.StartsWith(ok.ProfileDir, r.Created.Single());
                Assert.Contains(r.Skipped, s => s.Path.StartsWith(locked.ProfileDir));
            }
        }

        [Fact]
        public void A_deleted_decoy_is_planted_again_in_fabx_own_folder()
        {
            var p = Profile("ana");
            var state = new FabxState();
            var cfg = TestDecoys.Config(Exodus);
            var first = DecoyPlanter.Plant(cfg, new[] { p }, state, Now).Created.Single();
            File.Delete(first);
            Assert.Equal(new[] { first }, DecoyPlanter.Plant(cfg, new[] { p }, state, Now).Created);
            Assert.Single(state.Inventory, i => i.Kind == CreatedKind.File);
        }

        [Fact]
        public void A_foreign_file_in_fabx_own_folder_stops_planting_there()
        {
            var p = Profile("ana");
            var state = new FabxState();
            var cfg = TestDecoys.Config(Exodus);
            var first = DecoyPlanter.Plant(cfg, new[] { p }, state, Now).Created.Single();
            File.Delete(first);
            File.WriteAllText(Path.Combine(p.ProfileDir, @"AppData\Roaming\Exodus\exodus.conf.json"), "{}");   // the real app arrived
            var r = DecoyPlanter.Plant(cfg, new[] { p }, state, Now);
            Assert.Empty(r.Created);
            Assert.Contains(r.Skipped, s => s.Reason.Contains("no son de FABX"));
        }

        [Fact]
        public void Wildcards_and_roots_outside_the_decoy_path_are_refused()
        {
            var p = Profile("ana");
            var star = Exodus; star.Path = @"{AppData}\Exodus\*\seed.seco";
            var badRoot = Exodus; badRoot.Root = @"{LocalAppData}\Exodus";
            var r = DecoyPlanter.Plant(TestDecoys.Config(star, badRoot), new[] { p }, new FabxState(), Now);
            Assert.Empty(r.Created);
            Assert.Equal(2, r.Skipped.Count(s => s.Reason.Contains("patrón no válido")));
        }

        [Fact]
        public void A_machine_wide_decoy_is_planted_once_for_all_profiles()
        {
            var machine = TempFiles.NewDir("maquina");
            var spec = DesktopText; spec.Path = Path.Combine(machine, "cebo.txt"); spec.Hidden = false;
            var state = new FabxState();
            var r = DecoyPlanter.Plant(TestDecoys.Config(spec), new[] { Profile("ana"), Profile("bea") }, state, Now);
            Assert.Single(r.Created);
            Assert.Empty(r.Skipped);
        }
    }
}
