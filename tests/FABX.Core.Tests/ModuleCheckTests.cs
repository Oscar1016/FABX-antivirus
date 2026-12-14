using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Fabx.Core.Ipc;
using Xunit;

namespace Fabx.Core.Tests
{
    public class ModuleCheckTests
    {
        private static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        private static readonly string ProgramFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        private const string Trusted = @"C:\Users\someone\FabxBuild\bin";

        private static string[] Foreign(params string[] modules) => ModuleCheck.ForeignModules(modules, Trusted).ToArray();

        [Fact]
        public void Windows_program_files_and_the_trusted_folder_are_fine()
        {
            Assert.Empty(Foreign(Windows + @"\System32\kernel32.dll", Windows + @"\Microsoft.NET\Framework64\v4.0.30319\clr.dll",
                ProgramFiles + @"\Vendor\ime.dll", Trusted + @"\FABX.Core.dll", Trusted + @"\sub\x.dll"));
        }

        [Fact]
        public void A_module_in_a_user_folder_is_foreign()
        {
            var bad = @"C:\Users\someone\AppData\Local\Temp\profiler.dll";
            Assert.Equal(new[] { bad }, Foreign(Windows + @"\System32\kernel32.dll", bad));
            Assert.Single(Foreign(@"C:\ProgramData\x\p.dll"));
            Assert.Single(Foreign(Windows + @"\Temp\p.dll"));
        }

        [Fact]
        public void The_extended_length_prefix_is_removed_before_judging()
        {
            Assert.Empty(Foreign(@"\\?\" + Windows + @"\System32\ntdll.dll"));
            Assert.Single(Foreign(@"\\?\C:\Users\someone\Downloads\p.dll"));
            Assert.Empty(Foreign(@"\??\" + Windows + @"\System32\ntdll.dll"));
        }

        [Fact]
        public void A_path_that_cannot_be_read_is_foreign()
        {
            Assert.Equal(3, Foreign("", @"\Device\HarddiskVolume3\Windows\System32\x.dll", @"\\?\UNC\server\share\x.dll").Length);
            Assert.Single(Foreign(@"relative\x.dll"));
        }

        [Fact]
        public void A_folder_that_only_starts_like_the_trusted_one_is_not_trusted()
        {
            Assert.Single(Foreign(Trusted + @"-evil\x.dll"));
        }

        [Fact]
        public void The_test_process_modules_can_be_read()
        {
            var modules = ModuleCheck.ModulesOf(Process.GetCurrentProcess().Id);
            Assert.NotNull(modules);
            Assert.Contains(modules!, m => m.EndsWith("ntdll.dll", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void A_process_that_does_not_exist_is_refused()
        {
            var dead = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit") { CreateNoWindow = true, UseShellExecute = false })!;
            dead.WaitForExit();
            var pid = dead.Id;
            dead.Dispose();
            Assert.Null(ModuleCheck.ModulesOf(pid));
            Assert.Equal(ModuleCheck.Refusal, ModuleCheck.RefusalFor(pid, Trusted));
            Assert.Single(ModuleCheck.Offenders(pid, Trusted));
        }

        [Fact]
        public void A_pid_reused_after_the_connection_is_refused()
        {
            var self = Process.GetCurrentProcess().Id;
            Assert.Equal(ModuleCheck.Refusal, ModuleCheck.RefusalFor(self, Trusted, DateTime.UtcNow.AddDays(-1)));
            Assert.NotNull(ModuleCheck.ModulesOf(self, DateTime.UtcNow.AddMinutes(1)));
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryW(string path);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FreeLibrary(IntPtr module);

        [Fact]
        public void A_dll_loaded_from_a_temp_folder_is_reported_for_the_own_process()
        {
            var folder = Path.Combine(Path.GetTempPath(), "FABX-Test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            var copy = Path.Combine(folder, "version.dll");
            var module = IntPtr.Zero;
            try
            {
                File.Copy(Path.Combine(Environment.SystemDirectory, "version.dll"), copy);
                module = LoadLibraryW(copy);
                Assert.NotEqual(IntPtr.Zero, module);
                var modules = ModuleCheck.ModulesOf(Process.GetCurrentProcess().Id);
                Assert.NotNull(modules);
                Assert.Contains(modules!, m => string.Equals(m, copy, StringComparison.OrdinalIgnoreCase));
                var foreign = ModuleCheck.ForeignModules(modules!, Path.Combine(Path.GetTempPath(), "FABX-Test-trusted"));
                Assert.Contains(foreign, m => string.Equals(m, copy, StringComparison.OrdinalIgnoreCase));
                Assert.NotNull(ModuleCheck.RefusalFor(Process.GetCurrentProcess().Id, Path.Combine(Path.GetTempPath(), "FABX-Test-trusted")));
            }
            finally
            {
                if (module != IntPtr.Zero) FreeLibrary(module);
                try { Directory.Delete(folder, true); } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
            }
        }
    }
}
