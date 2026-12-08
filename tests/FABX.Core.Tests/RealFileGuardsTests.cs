using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Fabx.Core.Config;
using Fabx.Core.Engine;
using Fabx.Core.Identity;
using Xunit;

namespace Fabx.Core.Tests
{
    public class RealFileGuardsTests
    {
        private static GuardedFileSpec Spec(string ownerExe) =>
            new() { Label = "prueba", Owners = { new OwnerSpec { ExeName = ownerExe, Signer = "Nadie" } } };

        private static RealFileGuards NewGuards() =>
            new(TimeSpan.FromMilliseconds(500), (_, _) => Task.CompletedTask);

        [Fact]
        public void Owner_running_is_found_by_exe_name()
        {
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(200);
                Assert.True(RealFileGuards.OwnerRunning(Spec("FABX.TestHelper.exe")));
                Assert.False(RealFileGuards.OwnerRunning(Spec("fabx-no-existe.exe")));
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void Files_of_a_closed_app_are_held_and_disarming_lets_go()
        {
            var file = TempFiles.NewFile("Login Data");
            var spec = Spec("fabx-dueño-ausente.exe");
            using var guards = NewGuards();
            guards.Update(new Dictionary<string, GuardedFileSpec> { [file] = spec });
            Assert.True(guards.IsGuarded(file));
            guards.Disarm(spec);
            Assert.False(guards.IsGuarded(file));
        }

        [Fact]
        public void Files_of_a_running_app_are_not_held()
        {
            var file = TempFiles.NewFile("Cookies");
            using var owner = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(200);
                using var guards = NewGuards();
                guards.Update(new Dictionary<string, GuardedFileSpec> { [file] = Spec("FABX.TestHelper.exe") });
                Assert.False(guards.IsGuarded(file));
            }
            finally { owner.Kill(); }
        }

        [Fact]
        public void Update_lets_go_of_files_no_longer_listed_and_skips_missing_ones()
        {
            var file = TempFiles.NewFile("Web Data");
            var missing = TempFiles.NewPath("no-existe");
            var spec = Spec("fabx-dueño-ausente.exe");
            using var guards = NewGuards();
            guards.Update(new Dictionary<string, GuardedFileSpec> { [file] = spec, [missing] = spec });
            Assert.True(guards.IsGuarded(file));
            Assert.False(guards.IsGuarded(missing));
            guards.Update(new Dictionary<string, GuardedFileSpec>());
            Assert.False(guards.IsGuarded(file));
        }

        [Fact] // review M2: an unsigned program named like the app (a fake chrome.exe) does not free the app's files
        public void A_program_identified_as_not_the_app_does_not_count_as_the_app_running()
        {
            var file = TempFiles.NewFile("Cookies");
            using var impostor = StartCopy("fabx-impostor-" + Guid.NewGuid().ToString("N") + ".exe");
            try
            {
                Thread.Sleep(200);
                var spec = Spec(System.IO.Path.GetFileName(impostor.MainModule!.FileName));
                using var guards = NewGuards();
                guards.Update(new Dictionary<string, GuardedFileSpec> { [file] = spec });
                Assert.False(guards.IsGuarded(file));   // by name it is the app
                var notOwners = new Dictionary<int, DateTime> { [impostor.Id] = ProcessIdentity.StartTimeOf(impostor.Id)!.Value };
                guards.Update(new Dictionary<string, GuardedFileSpec> { [file] = spec }, notOwners);
                Assert.True(guards.IsGuarded(file));
            }
            finally { impostor.Kill(); }
        }

        /// <summary>The test helper under another exe name, in a folder of its own, waiting.</summary>
        internal static Process StartCopy(string exeName)
        {
            var exe = TempFiles.NewPath(exeName);
            System.IO.File.Copy(TestHelper.Path, exe);
            return Process.Start(new ProcessStartInfo(exe, "wait") { UseShellExecute = false, CreateNoWindow = true })!;
        }
    }
}
