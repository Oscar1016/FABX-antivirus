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

        // A decoy made on installation day is the first thing a thief learns to skip: every one looks like it has been there for months.
        private static void AssertOld(DateTime time, string what)
        {
            Assert.True(time >= Now.AddDays(-900) && time <= Now.AddDays(-60), $"{what}: {time:o}");
        }

        [Fact]
        public void A_planted_decoy_and_the_folders_made_for_it_carry_old_times()
        {
            var p = Profile("José Núñez");
            var state = new FabxState();
            var file = DecoyPlanter.Plant(TestDecoys.Config(Exodus), new[] { p }, state, Now).Created.Single();
            var info = new FileInfo(file);
            AssertOld(info.CreationTimeUtc, "creation");
            AssertOld(info.LastWriteTimeUtc, "last write");
            AssertOld(info.LastAccessTimeUtc, "last access");
            Assert.Equal(info.CreationTimeUtc, info.LastWriteTimeUtc);
            Assert.Equal(info.CreationTimeUtc, info.LastAccessTimeUtc);
            foreach (var folder in state.Inventory.Where(i => i.Kind == CreatedKind.Folder).Select(i => new DirectoryInfo(i.Path)))
            {
                AssertOld(folder.CreationTimeUtc, folder.Name + " creation");
                AssertOld(folder.LastWriteTimeUtc, folder.Name + " last write");
                Assert.True(folder.CreationTimeUtc < info.CreationTimeUtc, "a folder is a little older than the file in it: " + folder.Name);
            }
        }

        [Fact] // the hash and the remembered size + write time still say "intact" with the new times
        public void A_decoy_with_old_times_is_intact_right_after_planting()
        {
            var p = Profile("ana");
            var state = new FabxState();
            var cfg = TestDecoys.Config(Exodus, Electrum);
            var created = DecoyPlanter.Plant(cfg, new[] { p }, state, Now).Created;
            Assert.Equal(2, created.Count);
            Assert.All(created, path => Assert.True(DecoyPlanter.IsIntactDecoy(state, path), path));
            var (decoys, realFiles) = Fabx.Core.Engine.DecoyKeeper.ResolveDecoys(cfg, new[] { p }, state);
            Assert.Equal(2, decoys.Count);
            Assert.Empty(realFiles);
        }

        [Fact]
        public void Every_decoy_gets_its_own_moment_and_a_hidden_one_stays_hidden()
        {
            var p = Profile("ana");
            var state = new FabxState();
            var created = DecoyPlanter.Plant(TestDecoys.Config(Exodus, Electrum, DesktopText), new[] { p }, state, Now).Created;
            Assert.Equal(3, created.Count);
            Assert.Equal(3, created.Select(f => new FileInfo(f).CreationTimeUtc).Distinct().Count());
            var hidden = created.Single(f => f.EndsWith("contraseñas.txt"));
            var attributes = File.GetAttributes(hidden);
            Assert.True((attributes & FileAttributes.Hidden) != 0 && (attributes & FileAttributes.System) != 0);
            AssertOld(new FileInfo(hidden).LastWriteTimeUtc, "hidden decoy");
        }

        [Fact] // review C1: FABX's own oplock on a decoy must not make the self-check wait on itself
        public void Checking_a_decoy_held_by_fabx_never_breaks_fabx_own_oplock()
        {
            var p = Profile("ana");
            var state = new FabxState();
            var cfg = TestDecoys.Config(Exodus);
            var decoy = DecoyPlanter.Plant(cfg, new[] { p }, state, Now).Created.Single();
            var breaks = 0;
            using var guard = new Fabx.Core.Oplocks.OplockGuard(decoy, TimeSpan.FromMilliseconds(1500), async (_, cancel) =>
            {
                System.Threading.Interlocked.Increment(ref breaks);
                try { await System.Threading.Tasks.Task.Delay(1400, cancel); } catch (OperationCanceledException) { }
            });
            guard.Arm();
            Assert.True(System.Threading.SpinWait.SpinUntil(() => guard.IsArmed, 3000));

            var sw = System.Diagnostics.Stopwatch.StartNew();
            Assert.Empty(DecoyPlanter.Plant(cfg, new[] { p }, state, Now).Skipped);
            var (decoys, _) = Fabx.Core.Engine.DecoyKeeper.ResolveDecoys(cfg, new[] { p }, state);
            sw.Stop();
            Assert.Equal(new[] { decoy }, decoys.Keys);
            Assert.Equal(0, breaks);
            Assert.True(sw.ElapsedMilliseconds < 500, $"{sw.ElapsedMilliseconds} ms");
        }

        [Fact] // a decoy changed since FABX checked it is hashed again (and is then no longer FABX's)
        public void A_decoy_changed_later_is_noticed()
        {
            var p = Profile("ana");
            var state = new FabxState();
            var cfg = TestDecoys.Config(Exodus);
            var decoy = DecoyPlanter.Plant(cfg, new[] { p }, state, Now).Created.Single();
            Assert.True(DecoyPlanter.IsIntactDecoy(state, decoy));
            File.AppendAllText(decoy, "x");
            File.SetLastWriteTimeUtc(decoy, DateTime.UtcNow.AddMinutes(1));
            Assert.False(DecoyPlanter.IsIntactDecoy(state, decoy));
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
            Assert.Contains(r.Skipped, s => s.Reason.Es.Contains("no es de FABX"));
            Assert.Equal(before, File.ReadAllBytes(file));
        }

        [Fact] // golden rule
        public void Skips_when_the_real_app_folder_exists()
        {
            var p = Profile("ana", @"AppData\Roaming\Exodus\exodus.conf.json");
            var r = DecoyPlanter.Plant(TestDecoys.Config(Exodus), new[] { p }, new FabxState(), Now);
            Assert.Empty(r.Created);
            Assert.Contains(r.Skipped, s => s.Reason.Es.Contains("aplicación real"));
            Assert.False(Directory.Exists(Path.Combine(p.ProfileDir, @"AppData\Roaming\Exodus\exodus.wallet")));
        }

        [Fact]
        public void Skips_when_a_real_app_marker_exists()
        {
            var p = Profile("ana", @"AppData\Local\exodus\Update.exe");
            var r = DecoyPlanter.Plant(TestDecoys.Config(Exodus), new[] { p }, new FabxState(), Now);
            Assert.Empty(r.Created);
            Assert.Contains(r.Skipped, s => s.Reason.Es.Contains("aplicación real"));
            Assert.False(Directory.Exists(Path.Combine(p.ProfileDir, @"AppData\Roaming\Exodus")));
        }

        [Fact]
        public void Never_creates_the_profile_folders_themselves()
        {
            var p = Profiles.NewProfile("sin appdata");
            var r = DecoyPlanter.Plant(TestDecoys.Config(Exodus), new[] { p }, new FabxState(), Now);
            Assert.Empty(r.Created);
            Assert.Contains(r.Skipped, s => s.Reason.Es.Contains("no existe la carpeta"));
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
            Assert.Contains(r.Skipped, s => s.Reason.Es.Contains("enlace"));
            Assert.Empty(Directory.GetFileSystemEntries(target));
        }

        private const FileAttributes HiddenAndSystem = FileAttributes.Hidden | FileAttributes.System;

        [Fact] // Explorer shows hidden files to anyone who turned that on; protected system files stay hidden
        public void Hidden_decoys_are_hidden_and_system()
        {
            var p = Profile("ana", @"Desktop\keep.txt");
            var file = DecoyPlanter.Plant(TestDecoys.Config(DesktopText), new[] { p }, new FabxState(), Now).Created.Single();
            Assert.Equal(HiddenAndSystem, File.GetAttributes(file) & HiddenAndSystem);
            Assert.StartsWith("correo: ", File.ReadAllText(file));
        }

        [Fact]
        public void Visible_decoys_are_neither_hidden_nor_system()
        {
            var p = Profile("ana");
            var file = DecoyPlanter.Plant(TestDecoys.Config(Exodus), new[] { p }, new FabxState(), Now).Created.Single();
            Assert.Equal((FileAttributes)0, File.GetAttributes(file) & HiddenAndSystem);
        }

        [Fact] // 0.1.0 planted hidden decoys without the system attribute: the next check adds it, and nothing else changes
        public void An_intact_hidden_decoy_planted_hidden_only_becomes_system_too()
        {
            var p = Profile("ana", @"Desktop\keep.txt");
            var state = new FabxState();
            var cfg = TestDecoys.Config(DesktopText);
            var file = DecoyPlanter.Plant(cfg, new[] { p }, state, Now).Created.Single();
            File.SetAttributes(file, FileAttributes.Hidden | FileAttributes.Archive);
            var written = File.GetLastWriteTimeUtc(file);

            var r = DecoyPlanter.Plant(cfg, new[] { p }, state, Now);

            Assert.Empty(r.Created);
            Assert.Empty(r.Skipped);
            Assert.Equal(FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive, File.GetAttributes(file));
            Assert.Equal(written, File.GetLastWriteTimeUtc(file));
            Assert.True(DecoyPlanter.IsIntactDecoy(state, file));
        }

        [Fact] // the self-check adds the attribute while FABX holds the decoy: it must not break FABX's own oplock
        public void Making_a_held_decoy_system_never_breaks_fabx_own_oplock()
        {
            var p = Profile("ana", @"Desktop\keep.txt");
            var state = new FabxState();
            var cfg = TestDecoys.Config(DesktopText);
            var decoy = DecoyPlanter.Plant(cfg, new[] { p }, state, Now).Created.Single();
            File.SetAttributes(decoy, FileAttributes.Hidden);
            var breaks = 0;
            using var guard = new Fabx.Core.Oplocks.OplockGuard(decoy, TimeSpan.FromMilliseconds(1500), async (_, cancel) =>
            {
                System.Threading.Interlocked.Increment(ref breaks);
                try { await System.Threading.Tasks.Task.Delay(1400, cancel); } catch (OperationCanceledException) { }
            });
            guard.Arm();
            Assert.True(System.Threading.SpinWait.SpinUntil(() => guard.IsArmed, 3000));

            var sw = System.Diagnostics.Stopwatch.StartNew();
            Assert.Empty(DecoyPlanter.Plant(cfg, new[] { p }, state, Now).Skipped);
            sw.Stop();
            Assert.Equal(HiddenAndSystem, File.GetAttributes(decoy) & HiddenAndSystem);
            Assert.Equal(0, breaks);
            Assert.True(sw.ElapsedMilliseconds < 500, $"{sw.ElapsedMilliseconds} ms");
        }

        [Fact] // only FABX's own decoys are hidden: a real file at a decoy path keeps its attributes
        public void A_real_file_at_a_hidden_decoy_path_keeps_its_attributes()
        {
            var p = Profile("ana", @"Desktop\contraseñas.txt");
            var file = Path.Combine(p.ProfileDir, @"Desktop\contraseñas.txt");
            File.SetAttributes(file, FileAttributes.Hidden);
            var r = DecoyPlanter.Plant(TestDecoys.Config(DesktopText), new[] { p }, new FabxState(), Now);
            Assert.Contains(r.Skipped, s => s.Reason.Es.Contains("no es de FABX"));
            Assert.Equal(FileAttributes.Hidden, File.GetAttributes(file));
        }

        [Fact] // a second name for the decoy (a hard link someone made) is a reason to leave its attributes alone
        public void A_hidden_decoy_with_a_second_name_is_not_changed()
        {
            var p = Profile("ana", @"Desktop\keep.txt");
            var state = new FabxState();
            var cfg = TestDecoys.Config(DesktopText);
            var file = DecoyPlanter.Plant(cfg, new[] { p }, state, Now).Created.Single();
            File.SetAttributes(file, FileAttributes.Hidden);
            Assert.True(CreateHardLink(Path.Combine(p.ProfileDir, "other-name.txt"), file, IntPtr.Zero));

            DecoyPlanter.Plant(cfg, new[] { p }, state, Now);

            Assert.Equal(FileAttributes.Hidden, File.GetAttributes(file) & HiddenAndSystem);
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateHardLink(string newName, string existing, IntPtr security);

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
            Assert.Contains(r.Skipped, s => s.Reason.Es.Contains("no son de FABX"));
        }

        [Fact]
        public void Wildcards_and_roots_outside_the_decoy_path_are_refused()
        {
            var p = Profile("ana");
            var star = Exodus; star.Path = @"{AppData}\Exodus\*\seed.seco";
            var badRoot = Exodus; badRoot.Root = @"{LocalAppData}\Exodus";
            var r = DecoyPlanter.Plant(TestDecoys.Config(star, badRoot), new[] { p }, new FabxState(), Now);
            Assert.Empty(r.Created);
            Assert.Equal(2, r.Skipped.Count(s => s.Reason.Es.Contains("patrón no válido")));
        }

        // ---- Retiring ------------------------------------------------------------------

        private static (Fabx.Core.Config.UserProfile Profile, FabxState State) Planted(params Fabx.Core.Config.DecoySpec[] decoys)
        {
            var p = Profile("ana");
            var state = new FabxState();
            var r = DecoyPlanter.Plant(TestDecoys.Config(decoys), new[] { p }, state, Now);
            Assert.Equal(decoys.Length, r.Created.Count);
            return (p, state);
        }

        [Fact]
        public void Retire_removes_intact_decoys_and_fabx_folders()
        {
            var (p, state) = Planted(Exodus);
            var r = DecoyPlanter.RetireAll(state);
            Assert.False(Directory.Exists(Path.Combine(p.ProfileDir, @"AppData\Roaming\Exodus")));
            Assert.True(Directory.Exists(Path.Combine(p.ProfileDir, @"AppData\Roaming")));
            Assert.Single(r.Removed);
            Assert.Empty(state.Inventory);
            Assert.Empty(r.LeftAlone);
        }

        [Fact]
        public void Retire_leaves_a_changed_decoy_and_a_folder_with_foreign_files()
        {
            var (p, state) = Planted(Exodus);
            var root = Path.Combine(p.ProfileDir, @"AppData\Roaming\Exodus");
            var decoy = Path.Combine(root, @"exodus.wallet\seed.seco");
            File.AppendAllText(decoy, "x");
            File.WriteAllText(Path.Combine(root, "real.json"), "{}");
            var r = DecoyPlanter.RetireAll(state);
            Assert.True(File.Exists(decoy));
            Assert.True(File.Exists(Path.Combine(root, "real.json")));
            Assert.Contains(decoy, r.LeftAlone);
            Assert.Contains(root, r.LeftAlone);
            Assert.Empty(r.Removed);
            Assert.Empty(state.Inventory);
        }

        [Fact] // Review Focus 2: a junction swapped in after planting never redirects a deletion
        public void Retire_never_deletes_through_a_junction()
        {
            var (p, state) = Planted(Exodus);
            var wallet = Path.Combine(p.ProfileDir, @"AppData\Roaming\Exodus\exodus.wallet");
            var elsewhere = TempFiles.NewDir("victima");
            var victim = Path.Combine(elsewhere, "seed.seco");
            File.Copy(Path.Combine(wallet, "seed.seco"), victim);   // same bytes, same hash
            File.Delete(Path.Combine(wallet, "seed.seco"));
            Directory.Delete(wallet);
            Junction.Create(wallet, elsewhere);
            DecoyPlanter.RetireAll(state);
            Assert.True(File.Exists(victim));
            Assert.True(Directory.Exists(elsewhere));
            Assert.Empty(state.Inventory);
        }

        [Fact]
        public void Retire_only_touches_the_chosen_items()
        {
            var (p, state) = Planted(Exodus, Electrum);
            var electrum = Path.Combine(p.ProfileDir, @"AppData\Roaming\Electrum");
            DecoyPlanter.Retire(state, i => i.Path.StartsWith(electrum, StringComparison.OrdinalIgnoreCase));
            Assert.False(Directory.Exists(electrum));
            Assert.True(File.Exists(Path.Combine(p.ProfileDir, @"AppData\Roaming\Exodus\exodus.wallet\seed.seco")));
            Assert.Equal(3, state.Inventory.Count);   // Exodus: file and two folders
        }

        [Fact] // the real app may hold the decoy open: it is retired later, not forgotten
        public void A_decoy_in_use_stays_in_the_inventory_for_a_later_retire()
        {
            var (p, state) = Planted(Exodus);
            var decoy = Path.Combine(p.ProfileDir, @"AppData\Roaming\Exodus\exodus.wallet\seed.seco");
            using (new FileStream(decoy, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var busy = DecoyPlanter.RetireAll(state);
                Assert.Contains(decoy, busy.LeftAlone);
                Assert.Equal(3, state.Inventory.Count);   // the file and its two clean FABX folders
            }
            var r = DecoyPlanter.RetireAll(state);
            Assert.Equal(new[] { decoy }, r.Removed);
            Assert.Empty(state.Inventory);
            Assert.False(Directory.Exists(Path.Combine(p.ProfileDir, @"AppData\Roaming\Exodus")));
        }

        [Fact] // a huge file at a decoy path is never hashed: it cannot be FABX's
        public void A_file_bigger_than_any_decoy_is_not_fabx()
        {
            var p = Profile("ana");
            var state = new FabxState();
            var file = DecoyPlanter.Plant(TestDecoys.Config(DesktopText), new[] { p }, state, Now).Created.Single();
            File.SetAttributes(file, FileAttributes.Normal);
            using (var fs = new FileStream(file, FileMode.Open)) fs.SetLength(DecoyContent.MaxSize + 1);
            var again = DecoyPlanter.Plant(TestDecoys.Config(DesktopText), new[] { p }, state, Now);
            Assert.Contains(again.Skipped, s => s.Reason.Es.Contains("no es de FABX"));
        }

        [Fact]
        public void Real_app_roots_are_found_by_marker_or_foreign_file()
        {
            var (p, state) = Planted(Exodus, Electrum);
            Assert.Empty(DecoyPlanter.RealAppRoots(TestDecoys.Config(Exodus, Electrum), new[] { p }, state));
            Directory.CreateDirectory(Path.Combine(p.ProfileDir, @"AppData\Local\exodus"));
            File.WriteAllText(Path.Combine(p.ProfileDir, @"AppData\Roaming\Electrum\config"), "{}");
            Assert.Equal(2, DecoyPlanter.RealAppRoots(TestDecoys.Config(Exodus, Electrum), new[] { p }, state).Count);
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

        [Fact] // it closed the file between reading it and deleting it: now and then an uninstall left decoys behind
        public void Retiring_decoys_does_not_mind_when_the_garbage_collector_comes_by()
        {
            using var stop = new System.Threading.ManualResetEventSlim();
            var collector = new System.Threading.Thread(() => { while (!stop.IsSet) { GC.Collect(); GC.WaitForPendingFinalizers(); } }) { IsBackground = true };
            collector.Start();
            try
            {
                for (var i = 0; i < 40; i++)
                {
                    var state = new FabxState();
                    var planted = DecoyPlanter.Plant(TestDecoys.Config(TestDecoys.Exodus), new[] { TestDecoys.Profile("ana") }, state, DateTime.UtcNow).Created;
                    Assert.NotEmpty(planted);
                    Assert.Equal(planted.Count, DecoyPlanter.RetireAll(state).Removed.Count);
                    Assert.All(planted, path => Assert.False(System.IO.File.Exists(path)));
                }
            }
            finally { stop.Set(); collector.Join(5000); }
        }
    }
}
