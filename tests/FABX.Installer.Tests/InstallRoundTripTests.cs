using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Automation;
using Fabx.Core.Ipc;
using Fabx.Installer.Actions;
using Microsoft.Win32;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace Fabx.Installer.Tests
{
    /// <summary>
    /// A test that really installs FABX. It only runs when <c>FABX_DISPOSABLE_MACHINE=1</c> (GitHub's runner: an elevated, throw-away
    /// Windows machine); anywhere else it is skipped, so it never installs anything on a developer's PC. Also carries the trait
    /// <c>Category=Installs</c>.
    /// </summary>
    [TraitDiscoverer("Fabx.Installer.Tests.InstallsTraitDiscoverer", "FABX.Installer.Tests")]
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class DisposableMachineFactAttribute : FactAttribute, ITraitAttribute
    {
        public DisposableMachineFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("FABX_DISPOSABLE_MACHINE") != "1")
                Skip = "Installs FABX for real: only on a disposable machine (FABX_DISPOSABLE_MACHINE=1), never on a developer PC.";
        }
    }

    public sealed class InstallsTraitDiscoverer : ITraitDiscoverer
    {
        public IEnumerable<KeyValuePair<string, string>> GetTraits(IAttributeInfo traitAttribute)
        {
            yield return new KeyValuePair<string, string>("Category", "Installs");
        }
    }

    /// <summary>
    /// Install, upgrade and uninstall FABX for real (msiexec, silent), one test after another. Each test removes any FABX an earlier
    /// test left, and removes its own in <see cref="Dispose"/>. msiexec logs and, when a test fails, the state and history go to
    /// <c>FABX_TEST_LOGS</c> (CI uploads that folder).
    /// </summary>
    public class InstallRoundTripTests : IDisposable
    {
        private const string UpgradeCode = "{A6813801-824B-43E0-AA84-120AF79FD50F}";
        private static readonly JavaScriptSerializer Json = new() { MaxJsonLength = int.MaxValue };

        private readonly ITestOutputHelper _output;
        private readonly string _name;
        private readonly List<Process> _started = new();
        private int _logCounter;

        public InstallRoundTripTests(ITestOutputHelper output)
        {
            _output = output;
            _name = "test-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            Directory.CreateDirectory(Logs);
            Assert.True(new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator), "the install tests need an elevated process (GitHub's runner is)");
            RemoveAnyFabx();
        }

        public void Dispose()
        {
            foreach (var p in _started) { try { if (!p.HasExited) p.Kill(); } catch (Exception) { } p.Dispose(); }
            try { RemoveAnyFabx(); } catch (Exception e) { _output.WriteLine("cleanup failed: " + e.Message); }
        }

        // ---- the tests ----

        [DisposableMachineFact]
        public void Install_starts_the_service_and_the_install_folder_is_trusted()
        {
            Guarded("install", () =>
            {
                Install(EnglishMsi, "install");

                using (var service = new ServiceController("FABX"))
                {
                    Assert.True(Until(() => { service.Refresh(); return service.Status == ServiceControllerStatus.Running; }, 60000), "the FABX service is not running; status " + service.Status);
                    Assert.Equal(ServiceStartMode.Automatic, service.StartType);
                    var depends = service.ServicesDependedOn.Select(s => s.ServiceName).ToList();
                    Assert.Contains("CryptSvc", depends, StringComparer.OrdinalIgnoreCase);
                    Assert.Contains("mpssvc", depends, StringComparer.OrdinalIgnoreCase);
                }
                var recovery = QueryRecovery("FABX");
                Assert.Equal(86400u, recovery.ResetSeconds);
                Assert.Equal(new[] { (1, 5000), (1, 30000), (1, 60000) }, recovery.Actions);   // SC_ACTION_RESTART after 5 s, 30 s, 60 s
                Assert.True(RecoveryOnNonCrashFailures("FABX"), "SERVICE_CONFIG_FAILURE_ACTIONS_FLAG is not set: a failed start would not be restarted");

                Assert.True(FolderAccess.OnlyAdminsCanWrite(InstallDir), "FolderAccess does not accept " + InstallDir);
                Assert.True(File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "FABX.lnk")), "no Startup shortcut");
                Assert.True(File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "FABX.lnk")), "no Start menu shortcut");

                using var clients = new PipeClients();
                clients.Install();
                Assert.True(Until(() => Pipe("FABX.Tray.exe", "status").Ok, 60000), "the tray copy gets no status: " + Pipe("FABX.Tray.exe", "status").Describe());

                // A copy as the approval helper (elevated): past authorization, so the unknown group is refused as unknown.
                var unknown = Pipe("FABX.Approve.exe", "release-group", "no-such-group", expected: Path.Combine(Path.GetTempPath(), "fabx-nothing.exe"));
                Assert.False(unknown.Ok, unknown.Describe());
                Assert.Equal("no encontrado", unknown.Error);
                Assert.NotEqual(Ops.NotRecognizedError, unknown.Error);

                // Not frozen at start (the service's own folder), so the history has no "sin firma" line for it.
                var approvePath = Path.Combine(InstallDir, "FABX.Approve.exe");
                Assert.DoesNotContain(History(), line => line.IndexOf("sin firma", StringComparison.OrdinalIgnoreCase) >= 0
                    && line.IndexOf("FABX.Approve.exe", StringComparison.OrdinalIgnoreCase) >= 0);
                Assert.True(File.Exists(approvePath));
            });
        }

        [DisposableMachineFact]
        public void Upgrade_keeps_the_state()
        {
            Guarded("upgrade", () =>
            {
                var upgradeMsi = Environment.GetEnvironmentVariable("FABX_UPGRADE_MSI");
                Assert.False(string.IsNullOrEmpty(upgradeMsi) || !File.Exists(upgradeMsi), "FABX_UPGRADE_MSI must name the 0.1.1 .msi built in the same run (it is missing: " + upgradeMsi + ")");
                var newVersion = Version.Parse(PropertyOf(upgradeMsi!, "ProductVersion"));
                Assert.NotEqual(Version.Parse(Built.Version), newVersion);

                Install(EnglishMsi, "install-old");
                var decoys = WaitForInventory();
                _output.WriteLine("decoys: " + decoys.InventoryPaths.Count);

                // A program that FABX freezes (an unsigned program opening a decoy), approved through the approval-helper copy.
                int approvalsBefore;
                using (var clients = new PipeClients())
                {
                    clients.Install();
                    Assert.True(Until(() => Pipe("FABX.Tray.exe", "status").Ok, 60000), "the tray copy gets no status");
                    var helper = StartFrozenHelper(decoys);
                    var group = WaitForFrozen(helper);
                    var release = Pipe("FABX.Approve.exe", "release-group", group.Id, expected: group.ImagePath);
                    Assert.True(release.Ok, release.Describe());
                    // "Es mío" on a decoy group retires that decoy (no approval is stored for a decoy).
                    Assert.True(Until(() => ReadState().InventoryPaths.Count < decoys.InventoryPaths.Count, 20000), "the decoy was not retired from state.json after the release");
                    approvalsBefore = ReadState().ApprovalCount;
                    try { helper.Kill(); } catch (InvalidOperationException) { }
                }   // the originals are put back here
                var before = ReadState();
                var historyBefore = History();
                Assert.NotEmpty(historyBefore);
                Assert.Equal(approvalsBefore, before.ApprovalCount);

                var tray = Track(Process.Start(new ProcessStartInfo(Path.Combine(InstallDir, "FABX.Tray.exe")) { UseShellExecute = false })!);
                Thread.Sleep(5000);
                Assert.False(tray.HasExited, "the real tray ended by itself (exit code " + (tray.HasExited ? tray.ExitCode.ToString() : "") + ")");

                Install(upgradeMsi!, "install-new");   // exit 0, never 3010: the tray closes without a restart

                var service = Path.Combine(InstallDir, "FABX.Service.exe");
                var fileVersion = FileVersionInfo.GetVersionInfo(service);
                Assert.True(fileVersion.FileMajorPart == newVersion.Major && fileVersion.FileMinorPart == newVersion.Minor && fileVersion.FileBuildPart == newVersion.Build,
                    "FABX.Service.exe is " + fileVersion.FileVersion + ", expected " + newVersion);
                using (var sc = new ServiceController("FABX"))
                    Assert.True(Until(() => { sc.Refresh(); return sc.Status == ServiceControllerStatus.Running; }, 60000), "the service is not running after the upgrade");
                Assert.False(IsInstalled(ProductCodeOf(EnglishMsi)), "the old version is still installed");
                Assert.True(IsInstalled(ProductCodeOf(upgradeMsi!)));

                var after = ReadState();
                Assert.Equal(before.ApprovalsJson, after.ApprovalsJson);
                Assert.Equal(before.InventoryJson, after.InventoryJson);   // the same decoys, the same recorded hashes (a test never opens a decoy itself)
                var historyAfter = History();
                Assert.True(historyAfter.Length >= historyBefore.Length, "the history lost lines");
                Assert.Equal(historyBefore, historyAfter.Take(historyBefore.Length).ToArray());

                Assert.True(tray.WaitForExit(30000), "the old tray is still running");
                Assert.Empty(Process.GetProcessesByName("FABX.Tray"));

                AssertFolderMatchesMsi(upgradeMsi!);
            });
        }

        [DisposableMachineFact]   // the same command line as the tray's "Actualizar" (TrayLogic.InstallArguments)
        public void An_update_from_the_app_closes_the_old_tray_and_opens_the_new_one()
        {
            Guarded("update", () =>
            {
                var upgradeMsi = Environment.GetEnvironmentVariable("FABX_UPGRADE_MSI")!;
                var newVersion = PropertyOf(upgradeMsi, "ProductVersion");
                Install(EnglishMsi, "install-old");
                Assert.Empty(Process.GetProcessesByName("FABX.Tray"));   // a plain install without pages opens nothing
                var old = Track(Process.Start(new ProcessStartInfo(Path.Combine(InstallDir, "FABX.Tray.exe")) { UseShellExecute = false })!);
                Thread.Sleep(5000);
                Assert.False(old.HasExited, "the real tray ended by itself");

                Assert.Equal(0, Msiexec("update", $"/i \"{upgradeMsi}\" FABX_OPEN=1", "/qb"));

                Assert.True(old.WaitForExit(30000), "the old tray is still running");
                Process? opened = null;
                Assert.True(Until(() => (opened = Process.GetProcessesByName("FABX.Tray").FirstOrDefault()) != null, 60000), "FABX was not opened after the update");
                Track(opened!);
                Assert.Equal(Path.Combine(InstallDir, "FABX.Tray.exe"), opened!.MainModule!.FileName, ignoreCase: true);
                Assert.StartsWith(newVersion, FileVersionInfo.GetVersionInfo(opened.MainModule.FileName).ProductVersion);
                Thread.Sleep(5000);
                Assert.False(opened.HasExited, "the new tray ended by itself");
                using var service = new ServiceController("FABX");
                Assert.True(Until(() => { service.Refresh(); return service.Status == ServiceControllerStatus.Running; }, 60000), "the service is not running after the update");
            });
        }

        [DisposableMachineFact]   // the whole way, with nothing replaced: a faulty updater could not be repaired by an update
        public void An_old_FABX_finds_the_published_version_and_its_button_installs_it()
        {
            Guarded("self-update", () =>
            {
                var oldMsi = Environment.GetEnvironmentVariable("FABX_OLD_MSI")!;
                Assert.Equal("0.0.1", PropertyOf(oldMsi, "ProductVersion"));
                Assert.Equal(0, Msiexec("install-old", $"/i \"{oldMsi}\""));
                var tray = Track(Process.Start(new ProcessStartInfo(Path.Combine(InstallDir, "FABX.Tray.exe"), "--open") { UseShellExecute = false })!);

                // It looks two minutes after it starts. The runner's Windows is in English.
                AutomationElement? button = null;
                Assert.True(Until(() => (button = ButtonOf(tray.Id, "Update", "Actualizar")) != null, 300000), "FABX did not offer the published version");
                var watch = Stopwatch.StartNew();
                ((InvokePattern)button!.GetCurrentPattern(InvokePattern.Pattern)).Invoke();

                Version Installed() => new(FileVersionInfo.GetVersionInfo(Path.Combine(InstallDir, "FABX.Service.exe")).ProductVersion);
                Assert.True(Until(() => InstalledProducts().Any(c => !string.Equals(c, ProductCodeOf(oldMsi), StringComparison.OrdinalIgnoreCase)) && Installed() > new Version(0, 5, 0), 300000),
                    "the published version was not installed");
                _output.WriteLine($"0.0.1 updated itself to {Installed()} in {watch.Elapsed.TotalSeconds:F0} s");
                Assert.True(tray.WaitForExit(30000), "the old tray is still running");
                using (var service = new ServiceController("FABX"))
                    Assert.True(Until(() => { service.Refresh(); return service.Status == ServiceControllerStatus.Running; }, 60000), "the service is not running after the update");
                Assert.Single(InstalledProducts());
                // The installers know FABX_OPEN since 0.6.0.
                if (Installed() >= new Version(0, 6, 0))
                    Assert.True(Until(() => Process.GetProcessesByName("FABX.Tray").Any(p => p.Id != tray.Id), 60000), "FABX was not opened after the update");
            });
        }

        /// <summary>A visible button of a program's windows with one of these texts.</summary>
        private static AutomationElement? ButtonOf(int pid, params string[] texts)
        {
            var condition = new AndCondition(
                new PropertyCondition(AutomationElement.ProcessIdProperty, pid),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new OrCondition(texts.Select(t => (Condition)new PropertyCondition(AutomationElement.NameProperty, t)).ToArray()));
            foreach (AutomationElement window in AutomationElement.RootElement.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ProcessIdProperty, pid)))
                if (window.FindFirst(TreeScope.Descendants, condition) is { } button) return button;
            return null;
        }

        [DisposableMachineFact]
        public void Uninstall_leaves_nothing()
        {
            Guarded("uninstall", () =>
            {
                Install(EnglishMsi, "install");
                var decoys = WaitForInventory();
                var tray = Track(Process.Start(new ProcessStartInfo(Path.Combine(InstallDir, "FABX.Tray.exe")) { UseShellExecute = false })!);
                Thread.Sleep(5000);
                Assert.False(tray.HasExited, "the real tray ended by itself");

                var helper = StartFrozenHelper(decoys);
                var service = Path.Combine(InstallDir, "FABX.Service.exe");
                Assert.True(Until(() =>
                {
                    var r = ProcessRunner.Run(service, "--pending", TimeSpan.FromSeconds(60));
                    return r.ExitCode == 0 && Json.DeserializeObject(r.Output.Trim()) is IEnumerable list && list.Cast<object>().OfType<Dictionary<string, object>>().Any(d => Convert.ToInt32(d["pid"]) == helper.Id);
                }, 60000), "--pending never listed the frozen test helper");

                Uninstall(ProductCodeOf(EnglishMsi), "uninstall");

                Assert.True(helper.WaitForExit(30000), "the frozen program was left (it must be closed, FABX_PENDING=close)");
                Assert.True(tray.WaitForExit(30000), "the tray was left running");
                Assert.False(ServiceController.GetServices().Any(s => s.ServiceName == "FABX"), "the FABX service is still there");
                Assert.Equal(0, FirewallRulesInGroupFabx());
                var logman = Path.Combine(Environment.SystemDirectory, "logman.exe");
                var sessions = ProcessRunner.Run(logman, "query -ets", TimeSpan.FromSeconds(60));
                // logman itself fails (0x80071068) when any session of the machine ends while it lists them: it is asked again.
                for (var i = 0; i < 5 && sessions.ExitCode != 0; i++)
                {
                    Thread.Sleep(1000);
                    sessions = ProcessRunner.Run(logman, "query -ets", TimeSpan.FromSeconds(60));
                }
                Assert.Equal(0, sessions.ExitCode);
                Assert.DoesNotContain(sessions.Output.Split('\n'), l => l.TrimStart().StartsWith("FABX", StringComparison.OrdinalIgnoreCase));
                Assert.False(Directory.Exists(DataDir), DataDir + " is still there");
                Assert.False(Directory.Exists(InstallDir), InstallDir + " is still there");
                Assert.False(File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "FABX.lnk")), "the Startup shortcut is still there");
                Assert.False(File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "FABX.lnk")), "the Start menu shortcut is still there");
                Assert.All(decoys.InventoryPaths, p => Assert.False(File.Exists(p) || Directory.Exists(p), "the decoy " + p + " is still there"));
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                    using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (var key = hklm.OpenSubKey(@"SOFTWARE\FABX"))
                        Assert.Null(key);
                Assert.False(IsInstalled(ProductCodeOf(EnglishMsi)));
            });
        }

        [DisposableMachineFact]
        public void Idle_resources_stay_small()
        {
            Guarded("idle", () =>
            {
                Install(EnglishMsi, "install");
                var tray = Track(Process.Start(new ProcessStartInfo(Path.Combine(InstallDir, "FABX.Tray.exe")) { UseShellExecute = false })!);
                // Settle: decoys planted, Defender done scanning the new files, the first self-check run.
                Thread.Sleep(60000);
                Assert.False(tray.HasExited, "the real tray ended by itself");
                var service = Process.GetProcessesByName("FABX.Service").OrderBy(p => p.StartTime).First();

                // Three idle minutes, each measured on its own. FABX identifies every program that starts and sees every file opened,
                // so its CPU in a minute follows the runner's own background work (11 starts in one minute once took the middle of
                // three to 0.656 s). FABX's own idle cost is what is left in the quietest minute: the limit is on that one, and a
                // regression that costs CPU all the time still shows there.
                var minutes = new List<double>();
                var starts = new List<int>();
                using (var watcher = new System.Management.ManagementEventWatcher(new System.Management.WqlEventQuery("SELECT * FROM Win32_ProcessStartTrace")))
                {
                    var started = 0;
                    watcher.EventArrived += (_, _) => Interlocked.Increment(ref started);
                    watcher.Start();
                    for (var i = 0; i < 3; i++)
                    {
                        service.Refresh();
                        var before = service.TotalProcessorTime;
                        var startedBefore = Volatile.Read(ref started);
                        Thread.Sleep(60000);
                        service.Refresh();
                        minutes.Add((service.TotalProcessorTime - before).TotalSeconds);
                        starts.Add(Volatile.Read(ref started) - startedBefore);
                    }
                    watcher.Stop();
                }
                tray.Refresh();
                var cpu = minutes.Min();
                var memory = service.PrivateMemorySize64 + tray.PrivateMemorySize64;
                var perMinute = string.Join(", ", minutes.Select((m, i) => $"{m:F3} s ({starts[i]} programs started)"));
                var numbers = $"service CPU per idle minute: {perMinute}; quietest {cpu:F3} s = {cpu / 60 * 100:F2} % of one core, "
                    + $"{cpu / 60 / Environment.ProcessorCount * 100:F2} % of this {Environment.ProcessorCount}-core machine; "
                    + $"private bytes: service {service.PrivateMemorySize64 / 1048576.0:F1} MB + tray {tray.PrivateMemorySize64 / 1048576.0:F1} MB = {memory / 1048576.0:F1} MB";
                _output.WriteLine(numbers);
                File.WriteAllText(Path.Combine(Logs, "idle-resources.txt"), numbers + Environment.NewLine);   // the CI log prints this file
                Assert.True(cpu < 0.6, $"the service used {cpu:F3} s of CPU in its quietest idle minute (limit 0.6 s, 1 % of one core): {perMinute}");
                Assert.True(memory < 100L * 1024 * 1024, $"service + tray use {memory / 1048576.0:F1} MB private (limit 100 MB)");
            });
        }

        // ---- running msiexec ----

        private static string Logs => Environment.GetEnvironmentVariable("FABX_TEST_LOGS") is { Length: > 0 } logs ? logs : Path.Combine(Path.GetTempPath(), "fabx-install-logs");
        private static string EnglishMsi => Built.Msi("en");
        private static string InstallDir => Path.Combine(Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "FABX");
        private static string DataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FABX");

        private int Msiexec(string label, string arguments, string ui = "/qn")
        {
            var log = Path.Combine(Logs, $"{_name}-{++_logCounter}-{label}.log");
            var result = ProcessRunner.Run(Path.Combine(Environment.SystemDirectory, "msiexec.exe"), arguments + $" {ui} /norestart /l*v \"{log}\"", TimeSpan.FromMinutes(10));
            _output.WriteLine($"msiexec {arguments}: exit {result.ExitCode}, log {log}");
            Assert.True(result.Started && !result.TimedOut, "msiexec " + arguments + " did not finish in 10 minutes (log " + log + ")");
            return result.ExitCode;
        }

        private void Install(string msi, string label) =>
            Assert.True(Msiexec(label, $"/i \"{msi}\"") == 0, $"msiexec /i {Path.GetFileName(msi)} must end with 0 (3010 would mean a restart is needed); see the log in {Logs}");

        private void Uninstall(string productCode, string label) =>
            Assert.True(Msiexec(label, $"/x {productCode} FABX_PENDING=close") == 0, $"msiexec /x {productCode} must end with 0; see the log in {Logs}");

        [DllImport("msi.dll", CharSet = CharSet.Unicode)] private static extern int MsiQueryProductStateW(string product);

        private static bool IsInstalled(string productCode) { var s = MsiQueryProductStateW(productCode); return s == 3 || s == 4 || s == 5; }   // local, source, default

        private static string PropertyOf(string msi, string property) { using var db = new MsiDatabase(msi); return db.Properties()[property]; }

        private static string ProductCodeOf(string msi) => PropertyOf(msi, "ProductCode");

        /// <summary>Removes any FABX that is installed, so a test starts (and ends) with no FABX.</summary>
        private void RemoveAnyFabx()
        {
            foreach (var code in InstalledProducts()) Uninstall(code, "cleanup");
        }

        [DllImport("msi.dll", CharSet = CharSet.Unicode)] private static extern uint MsiEnumRelatedProductsW(string upgradeCode, uint reserved, uint index, StringBuilder product);

        /// <summary>The product codes of every installed FABX, whatever its version.</summary>
        private static List<string> InstalledProducts()
        {
            var codes = new List<string>();
            var code = new StringBuilder(39);
            for (uint i = 0; MsiEnumRelatedProductsW(UpgradeCode, 0, i, code) == 0; i++) codes.Add(code.ToString());
            return codes;
        }

        /// <summary>Runs a test body; when it fails, keeps the state and history (the uninstall deletes them) in the logs folder.</summary>
        private void Guarded(string label, Action body)
        {
            try { body(); }
            catch (Exception e)
            {
                try
                {
                    var keep = Path.Combine(Logs, $"{_name}-{label}-data");
                    Directory.CreateDirectory(keep);
                    File.WriteAllText(Path.Combine(keep, "exception.txt"), e.ToString());
                    foreach (var file in new[] { "state.json", "history.jsonl" })
                        if (File.Exists(Path.Combine(DataDir, file))) CopyShared(Path.Combine(DataDir, file), Path.Combine(keep, file));
                    File.WriteAllText(Path.Combine(keep, "processes.txt"), string.Join(Environment.NewLine, Process.GetProcesses().Select(p => p.Id + " " + p.ProcessName)));
                }
                catch (Exception) { }
                throw;
            }
        }

        private static void CopyShared(string from, string to)
        {
            using var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var target = new FileStream(to, FileMode.Create, FileAccess.Write);
            source.CopyTo(target);
        }

        private static bool Until(Func<bool> condition, int timeoutMs, int stepMs = 500)
        {
            var watch = Stopwatch.StartNew();
            while (true)
            {
                try { if (condition()) return true; }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidOperationException || e is ArgumentException || e is KeyNotFoundException) { }
                if (watch.ElapsedMilliseconds > timeoutMs) return false;
                Thread.Sleep(stepMs);
            }
        }

        private Process Track(Process p) { _started.Add(p); return p; }

        // ---- the service ----

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr OpenSCManagerW(string? machine, string? database, uint access);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr OpenServiceW(IntPtr manager, string name, uint access);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool QueryServiceConfig2W(IntPtr service, uint level, IntPtr buffer, uint size, out uint needed);
        [DllImport("advapi32.dll")] private static extern bool CloseServiceHandle(IntPtr handle);

        [StructLayout(LayoutKind.Sequential)]
        private struct ServiceFailureActions { public uint ResetPeriod; public IntPtr RebootMessage; public IntPtr Command; public uint ActionCount; public IntPtr Actions; }

        /// <summary>SERVICE_CONFIG_FAILURE_ACTIONS: the reset period and each (SC_ACTION type, delay in ms).</summary>
        private static (uint ResetSeconds, (int Type, int DelayMs)[] Actions) QueryRecovery(string serviceName)
        {
            var manager = OpenSCManagerW(null, null, 0x0001);   // SC_MANAGER_CONNECT
            Assert.NotEqual(IntPtr.Zero, manager);
            try
            {
                var service = OpenServiceW(manager, serviceName, 0x0001 | 0x0004);   // SERVICE_QUERY_CONFIG | SERVICE_QUERY_STATUS
                Assert.NotEqual(IntPtr.Zero, service);
                try
                {
                    QueryServiceConfig2W(service, 2, IntPtr.Zero, 0, out var needed);   // SERVICE_CONFIG_FAILURE_ACTIONS
                    var buffer = Marshal.AllocHGlobal((int)needed);
                    try
                    {
                        Assert.True(QueryServiceConfig2W(service, 2, buffer, needed, out _), "QueryServiceConfig2 failed: " + Marshal.GetLastWin32Error());
                        var actions = Marshal.PtrToStructure<ServiceFailureActions>(buffer);
                        var list = new (int, int)[(int)actions.ActionCount];
                        for (var i = 0; i < list.Length; i++)
                            list[i] = (Marshal.ReadInt32(actions.Actions, i * 8), Marshal.ReadInt32(actions.Actions, i * 8 + 4));
                        return (actions.ResetPeriod, list);
                    }
                    finally { Marshal.FreeHGlobal(buffer); }
                }
                finally { CloseServiceHandle(service); }
            }
            finally { CloseServiceHandle(manager); }
        }

        /// <summary>SERVICE_CONFIG_FAILURE_ACTIONS_FLAG (4): fFailureActionsOnNonCrashFailures.</summary>
        private static bool RecoveryOnNonCrashFailures(string serviceName)
        {
            var manager = OpenSCManagerW(null, null, 0x0001);
            Assert.NotEqual(IntPtr.Zero, manager);
            try
            {
                var service = OpenServiceW(manager, serviceName, 0x0001 | 0x0004);
                Assert.NotEqual(IntPtr.Zero, service);
                try
                {
                    var buffer = Marshal.AllocHGlobal(16);
                    try
                    {
                        Assert.True(QueryServiceConfig2W(service, 4, buffer, 16, out _), "QueryServiceConfig2(4) failed: " + Marshal.GetLastWin32Error());
                        return Marshal.ReadInt32(buffer) != 0;
                    }
                    finally { Marshal.FreeHGlobal(buffer); }
                }
                finally { CloseServiceHandle(service); }
            }
            finally { CloseServiceHandle(manager); }
        }

        private static int FirewallRulesInGroupFabx()
        {
            var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2") ?? throw new InvalidOperationException("no firewall policy object");
            dynamic policy = Activator.CreateInstance(type)!;
            var count = 0;
            foreach (dynamic rule in policy.Rules)
                if (string.Equals((string?)rule.Grouping, "FABX", StringComparison.OrdinalIgnoreCase)) count++;
            return count;
        }

        // ---- the pipe, through copies of the test helper under the names FABX trusts ----

        private sealed class PipeAnswer
        {
            public int ExitCode; public bool Ok; public string? Error; public string Raw = ""; public Dictionary<string, object>? Json;
            public string Describe() => $"exit {ExitCode}: {Raw}";
        }

        private static PipeAnswer Pipe(string client, string op, string? id = null, string? expected = null)
        {
            var args = "pipe \"" + FolderAccess.LongPath(Path.Combine(InstallDir, "FABX.Service.exe")) + "\" " + op + (id != null ? " " + id : "") + (expected != null ? " --expected \"" + expected + "\"" : "");
            var r = ProcessRunner.Run(Path.Combine(InstallDir, client), args, TimeSpan.FromSeconds(90));
            var raw = (r.Output + r.Error).Trim();
            var answer = new PipeAnswer { ExitCode = r.ExitCode, Raw = raw };
            if (r.Started && !r.TimedOut && (r.ExitCode == 0 || r.ExitCode == 1) && raw.StartsWith("{", StringComparison.Ordinal))
            {
                answer.Json = Json.Deserialize<Dictionary<string, object>>(r.Output.Trim());
                answer.Ok = answer.Json.TryGetValue("ok", out var ok) && ok is true;
                answer.Error = answer.Json.TryGetValue("error", out var error) ? error as string : null;
            }
            return answer;
        }

        /// <summary>FABX.Tray.exe and FABX.Approve.exe (and their .config) replaced by the test helper; the originals are put back when disposed.</summary>
        private sealed class PipeClients : IDisposable
        {
            private static readonly string[] Names = { "FABX.Tray.exe", "FABX.Approve.exe" };
            private readonly string _backup = Path.Combine(Path.GetTempPath(), "fabx-orig-" + Guid.NewGuid().ToString("N"));
            private bool _installed;

            public void Install()
            {
                var helper = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FABX.TestHelper.exe");
                Assert.True(File.Exists(helper), "the test helper is not next to the tests: " + helper);
                Directory.CreateDirectory(_backup);
                _installed = true;
                foreach (var name in Names)
                {
                    foreach (var suffix in new[] { "", ".config" })
                    {
                        var target = Path.Combine(InstallDir, name + suffix);
                        if (File.Exists(target)) File.Copy(target, Path.Combine(_backup, name + suffix), true);
                        if (File.Exists(helper + suffix)) File.Copy(helper + suffix, target, true);   // overwrite: the owner and permissions of the file stay
                    }
                }
            }

            public void Dispose()
            {
                if (!_installed) return;
                foreach (var file in Directory.GetFiles(_backup))
                    File.Copy(file, Path.Combine(InstallDir, Path.GetFileName(file)), true);
                try { Directory.Delete(_backup, true); } catch (IOException) { }
                _installed = false;
            }
        }

        // ---- state, history and frozen programs ----

        private sealed class StateSnapshot
        {
            public List<string> InventoryPaths = new();
            /// <summary>The decoy files of the inventory (FABX's folders have no hash).</summary>
            public List<string> DecoyFiles = new();
            public string InventoryJson = "";
            public string ApprovalsJson = "";
            public int ApprovalCount;
        }

        private static StateSnapshot ReadState()
        {
            using var stream = new FileStream(Path.Combine(DataDir, "state.json"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var state = Json.Deserialize<Dictionary<string, object>>(reader.ReadToEnd());
            var inventory = Items(state, "inventory").OrderBy(d => (string)d["path"], StringComparer.OrdinalIgnoreCase).ToList();
            var approvals = Items(state, "approvals").ToList();
            return new StateSnapshot
            {
                InventoryPaths = inventory.Select(d => (string)d["path"]).ToList(),
                DecoyFiles = inventory.Where(d => d.TryGetValue("sha256", out var h) && h is string hash && hash.Length > 0).Select(d => (string)d["path"]).ToList(),
                InventoryJson = Json.Serialize(inventory.Select(d => new[] { d["path"], d["sha256"] })),
                ApprovalsJson = Json.Serialize(approvals),
                ApprovalCount = approvals.Count,
            };
        }

        private static IEnumerable<Dictionary<string, object>> Items(Dictionary<string, object> parent, string key) =>
            parent.TryGetValue(key, out var value) && value is IEnumerable list ? list.Cast<object>().OfType<Dictionary<string, object>>() : Enumerable.Empty<Dictionary<string, object>>();

        /// <summary>Waits for FABX to plant its decoys (they are in the inventory of state.json). A test never opens a decoy itself: it would be a decoy opening.</summary>
        private static StateSnapshot WaitForInventory()
        {
            StateSnapshot? found = null;
            Assert.True(Until(() => (found = ReadState()).InventoryPaths.Count > 0, 180000, 2000), "FABX created no decoys in 3 minutes (the inventory of state.json is empty)");
            return found!;
        }

        private static string[] History()
        {
            var file = Path.Combine(DataDir, "history.jsonl");
            if (!File.Exists(file)) return new string[0];
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>
        /// The test helper, started from the test's own folder (unsigned, like any download) and told to open a decoy FABX created: FABX freezes
        /// it there, before it reads anything. (Starting elevated and unsigned is no longer a reason to freeze a program.)
        /// </summary>
        private Process StartFrozenHelper(StateSnapshot decoys)
        {
            var helper = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FABX.TestHelper.exe");
            // A decoy file from the inventory (files have a hash, folders none), never checked with File.Exists: looking at a decoy
            // is a decoy opening, and that earlier open once let the helper's own open go before FABX froze it.
            var decoy = decoys.DecoyFiles.First();
            var result = Path.Combine(Path.GetTempPath(), "fabx-helper-" + Guid.NewGuid().ToString("N") + ".txt");
            return Track(Process.Start(new ProcessStartInfo(helper, $"open \"{decoy}\" \"{result}\"") { UseShellExecute = false, CreateNoWindow = true })!);
        }

        private static (string Id, string ImagePath) WaitForFrozen(Process helper)
        {
            (string, string)? found = null;
            Assert.True(Until(() =>
            {
                var status = Pipe("FABX.Tray.exe", "status");
                if (!status.Ok || status.Json == null || !status.Json.TryGetValue("status", out var s) || s is not Dictionary<string, object> st) return false;
                foreach (var group in Items(st, "frozen"))
                    if (group.TryGetValue("culprit", out var c) && c is Dictionary<string, object> culprit && Convert.ToInt32(culprit["pid"]) == helper.Id)
                    {
                        found = ((string)group["group"], (string)culprit["imagePath"]);
                        return true;
                    }
                return false;
            }, 60000), "FABX never froze the test helper (an unsigned program that opened a decoy)");
            return found!.Value;
        }

        // ---- the install folder against the .msi ----

        private static void AssertFolderMatchesMsi(string msi)
        {
            using var db = new MsiDatabase(msi);
            var directories = db.Query("SELECT `Directory`, `Directory_Parent`, `DefaultDir` FROM `Directory`")
                .ToDictionary(r => r[0]!, r => (Parent: r[1], Name: DirectoryName(r[2]!)));
            var components = db.Query("SELECT `Component`, `Directory_` FROM `Component`").ToDictionary(r => r[0]!, r => r[1]!);
            var expected = new Dictionary<string, (long Size, string? Version)>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in db.Query("SELECT `File`, `Component_`, `FileName`, `FileSize`, `Version` FROM `File`"))
            {
                var parts = new List<string> { DirectoryName(row[2]!) };
                var directory = components[row[1]!];
                while (directory != "InstallFolder")
                {
                    var d = directories[directory];
                    parts.Insert(0, d.Name);
                    directory = d.Parent ?? throw new InvalidOperationException("File outside the install folder: " + row[2]);
                }
                expected[string.Join("\\", parts)] = (long.Parse(row[3]!), row[4]);
            }
            Assert.NotEmpty(expected);

            var root = InstallDir.TrimEnd('\\') + "\\";
            var actual = Directory.EnumerateFiles(InstallDir, "*", SearchOption.AllDirectories).Select(f => f.Substring(root.Length)).ToList();
            var missing = expected.Keys.Except(actual, StringComparer.OrdinalIgnoreCase).ToList();
            var extra = actual.Except(expected.Keys, StringComparer.OrdinalIgnoreCase).ToList();
            var expectedFolders = new HashSet<string>(expected.Keys.SelectMany(k => Ancestors(k)), StringComparer.OrdinalIgnoreCase);
            var extraFolders = Directory.EnumerateDirectories(InstallDir, "*", SearchOption.AllDirectories).Select(f => f.Substring(root.Length)).Where(f => !expectedFolders.Contains(f)).ToList();
            Assert.True(missing.Count == 0, "in the .msi but not on disk: " + string.Join(", ", missing));
            Assert.True(extra.Count == 0, "on disk but not in the .msi: " + string.Join(", ", extra));
            Assert.True(extraFolders.Count == 0, "folders that are not in the .msi: " + string.Join(", ", extraFolders));
            foreach (var pair in expected)
            {
                var path = Path.Combine(InstallDir, pair.Key);
                Assert.True(new FileInfo(path).Length == pair.Value.Size, $"{pair.Key} is {new FileInfo(path).Length} bytes, the .msi says {pair.Value.Size}");
                if (pair.Value.Version != null && Version.TryParse(pair.Value.Version, out var wanted))
                {
                    var v = FileVersionInfo.GetVersionInfo(path);
                    Assert.True(new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart, v.FilePrivatePart) == wanted, $"{pair.Key} is {v.FileVersion}, the .msi says {wanted}");
                }
            }
        }

        private static IEnumerable<string> Ancestors(string relative)
        {
            var parts = relative.Split('\\');
            for (var i = 1; i < parts.Length; i++) yield return string.Join("\\", parts.Take(i));
        }

        private static string DirectoryName(string defaultDir)
        {
            var target = defaultDir.Split(':')[0];
            return target.Contains('|') ? target.Split('|')[1] : target;
        }
    }
}
