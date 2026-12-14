using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Fabx.Core.Config;
using Fabx.Core.Engine;
using Fabx.Core.Identity;
using Fabx.Core.Ipc;
using Fabx.Core.Network;
using Fabx.Core.State;
using Fabx.Core.Tests;
using Xunit;
using static Fabx.Service.Tests.ServiceTestTools;

namespace Fabx.Service.Tests
{
    /// <summary>
    /// The tray and the approval helper against a real console FABX, end to end. The "tray" and the "helper" are copies of the test helper
    /// (it has a <c>pipe</c> command) named FABX.Tray.exe and FABX.Approve.exe in a folder of their own, which the service is told to trust
    /// (<c>--trusted-clients</c>). The "stealer" is another copy with one byte more, so it has a hash of its own.
    /// Everything runs as the test's children only (<c>--only-descendants-of</c>, a firewall group of the test's own).
    /// </summary>
    public class TrayPipeTests
    {
        [Fact, Trait("Category", "RequiresAdmin")]
        public void Tray_sees_a_frozen_decoy_reader_and_closes_it_into_quarantine()
        {
            Elevation.RequireAdmin();
            using var rig = new Rig(withDecoy: true, stealerKeepsInternet: true);
            rig.StartStealerAtDecoy();
            var group = rig.WaitForFrozenGroup();
            Assert.True(group.QuarantinesFile, "the group should offer to move the file");

            var answer = rig.Pipe(Rig.Tray, Ops.CloseGroup, group.Group);
            Assert.True(answer.Response?.Ok, answer.Describe());

            var stored = Path.Combine(rig.State, "quarantine", rig.StealerSha + ".bin");
            Assert.True(Rig.PollUntil(() => File.Exists(stored), 10000), "the program was not moved to " + stored);
            Assert.Equal(rig.StealerSha, ProcessIdentity.Sha256Of(stored), ignoreCase: true);
            Assert.False(File.Exists(rig.StealerExe), "the program is still in its folder");
            Assert.True(rig.StealerProcess!.WaitForExit(10000), "the program is still running");
            Assert.DoesNotContain(rig.Status().Frozen, g => g.Group == group.Group);
        }

        [Fact, Trait("Category", "RequiresAdmin")]
        public void Release_is_refused_to_the_tray_and_done_by_the_elevated_helper()
        {
            Elevation.RequireAdmin();
            using var rig = new Rig(withDecoy: true, stealerKeepsInternet: true);
            rig.StartStealerAtDecoy();
            var group = rig.WaitForFrozenGroup();
            var shown = group.Culprit.ImagePath;   // what the confirmation would show: the path as the status reports it

            var refused = rig.Pipe(Rig.Tray, Ops.ReleaseGroup, group.Group, expected: shown);
            Assert.False(refused.Response?.Ok ?? true, refused.Describe());
            Assert.Contains("necesita confirmación de Windows", refused.Response?.Error ?? "");
            Assert.True(IsSuspended(rig.StealerProcess!), "the tray must not release anything");

            var members = group.Members.Select(m => (m.Pid, m.StartTimeUtc)).ToList();
            var done = rig.Pipe(Rig.Approve, Ops.ReleaseGroup, group.Group, expected: shown);
            Assert.True(done.Response?.Ok, done.Describe());
            Assert.True(rig.StealerProcess!.WaitForExit(15000), "the released program did not go on to finish: some thread is still frozen");
            Assert.True(File.Exists(rig.StealerResult), "the released program never ran on");
            foreach (var (pid, start) in members)
            {
                if (ProcessIdentity.StartTimeOf(pid) is not { } live || (live - start).Duration() > TimeSpan.FromSeconds(1)) continue;   // gone or another process
                using var member = Process.GetProcessById(pid);
                Assert.False(Suspension.HasSuspendedThread(member), $"member {pid} still has a suspended thread");
            }
            // Read from the state inventory: this test host touching the decoy (even File.Exists) would be a decoy open.
            Assert.True(Rig.PollUntil(() => !rig.DecoyInInventory(), 5000), "the decoy is still in the inventory");
            Assert.DoesNotContain(rig.Status().Frozen, g => g.Group == group.Group);
        }

        [Fact, Trait("Category", "RequiresAdmin")]
        public void A_refused_or_stale_release_thaws_nothing()
        {
            Elevation.RequireAdmin();
            using var rig = new Rig(withDecoy: true, stealerKeepsInternet: true);
            rig.StartStealerAtDecoy();
            var group = rig.WaitForFrozenGroup();

            // The helper, but with a path other than the one the group has (the notice changed since the user was shown it).
            var stale = rig.Pipe(Rig.Approve, Ops.ReleaseGroup, group.Group, expected: Path.Combine(Path.GetDirectoryName(group.Culprit.ImagePath)!, "otro.exe"));
            Assert.False(stale.Response?.Ok ?? true, stale.Describe());
            Assert.Equal(Ops.ChangedError, stale.Response?.Error);
            Assert.Contains("ha cambiado", stale.Response?.Error ?? "");

            Thread.Sleep(500);
            Assert.True(IsSuspended(rig.StealerProcess!), "a refused release must leave the program frozen");
            Assert.Contains(rig.Status().Frozen, g => g.Group == group.Group);
            Assert.True(rig.DecoyInInventory(), "a refused release must not retire the decoy");
        }

        [Fact, Trait("Category", "RequiresAdmin")]
        public void Allow_network_removes_the_rule_of_the_test_group()
        {
            Elevation.RequireAdmin();
            using var rig = new Rig(withDecoy: false, stealerKeepsInternet: false);   // it runs elevated (allowed) but has no internet
            rig.StartStealerWaiting();
            var firewall = new WindowsFirewallQuarantine(rig.Group);
            Assert.True(Rig.PollUntil(() => firewall.BlockedPaths()?.Contains(rig.StealerExe, StringComparer.OrdinalIgnoreCase) == true, 20000),
                "the program was not left without internet");
            var notice = rig.WaitForNotice();
            Assert.Equal(rig.StealerSha, notice.Id, ignoreCase: true);

            var answer = rig.Pipe(Rig.Approve, Ops.AllowNetwork, notice.Id, expected: notice.ImagePath);
            Assert.True(answer.Response?.Ok, answer.Describe());
            Assert.DoesNotContain(rig.StealerExe, firewall.BlockedPaths()!, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain(rig.Status().WithoutInternet, n => n.Id == notice.Id);
        }

        [Fact, Trait("Category", "RequiresAdmin")]
        public void Allow_network_is_refused_when_the_helper_has_a_module_from_a_temp_folder()
        {
            Elevation.RequireAdmin();
            using var rig = new Rig(withDecoy: false, stealerKeepsInternet: false);
            rig.StartStealerWaiting();
            var firewall = new WindowsFirewallQuarantine(rig.Group);
            Assert.True(Rig.PollUntil(() => firewall.BlockedPaths()?.Contains(rig.StealerExe, StringComparer.OrdinalIgnoreCase) == true, 20000),
                "the program was not left without internet");
            var notice = rig.WaitForNotice();

            var folder = Path.Combine(Path.GetTempPath(), "FABX-Test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var copy = Path.Combine(folder, "version.dll");
                File.Copy(Path.Combine(Environment.SystemDirectory, "version.dll"), copy);
                var answer = rig.Pipe(Rig.Approve, Ops.AllowNetwork, notice.Id, expected: notice.ImagePath, loadDll: copy);
                Assert.False(answer.Response?.Ok ?? true, answer.Describe());
                Assert.Equal(ModuleCheck.Refusal, answer.Response?.Error);
                Assert.Contains(rig.StealerExe, firewall.BlockedPaths()!, StringComparer.OrdinalIgnoreCase);   // still without internet
            }
            finally
            {
                // The helper has exited by now, so the copy is no longer loaded.
                try { Directory.Delete(folder, true); } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
            }
        }

        [Fact, Trait("Category", "RequiresAdmin")]
        public void The_elevated_helper_is_never_frozen_at_start_even_without_approvals()
        {
            Elevation.RequireAdmin();
            // No AdminRun and no Network approval for the clients: as an unsigned program that starts elevated from a user-writable
            // place it would be frozen. It is FABX's own helper in the trusted folder, so it is not.
            using var rig = new Rig(withDecoy: false, stealerKeepsInternet: false, seedClients: false);
            // Approvals match unsigned programs by SHA-256 alone: nothing in the state may carry the helper's hash (the stealer has another one).
            var helperSha = ProcessIdentity.Sha256Of(Path.Combine(rig.ClientsDir, Rig.Approve));
            Assert.DoesNotContain(new StateStore(rig.State).Load().Approvals, a => string.Equals(a.Sha256, helperSha, StringComparison.OrdinalIgnoreCase));
            Assert.NotEqual(helperSha, rig.StealerSha);
            var answer = rig.Pipe(Rig.Approve, Ops.Status, null);   // a frozen helper never answers: the call gives up after 40 s
            Assert.True(answer.Response?.Ok == true, answer.Describe());
            var history = File.Exists(Path.Combine(rig.State, "history.jsonl")) ? File.ReadAllText(Path.Combine(rig.State, "history.jsonl")) : "";
            Assert.DoesNotContain("sin firma se ejecutó como administrador", history);
            Assert.DoesNotContain("sin internet hasta que lo apruebes", history);
        }

        /// <summary>One console FABX with its clients and its stealer; everything it started is undone on dispose.</summary>
        private sealed class Rig : IDisposable
        {
            /// <summary>Like SpinWait.SpinUntil, but pauses 200 ms between looks (each look may start a process or call COM).</summary>
            public static bool PollUntil(Func<bool> condition, int timeoutMs)
            {
                var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
                while (true)
                {
                    if (condition()) return true;
                    if (DateTime.UtcNow >= deadline) return false;
                    Thread.Sleep(200);
                }
            }

            public bool DecoyInInventory()
            {
                var store = new StateStore(State);
                var state = store.Load();
                Assert.Null(store.LastLoadError);   // an unreadable state must not read as "not in the inventory"
                return state.Inventory.Any(i => string.Equals(i.Path, Decoy, StringComparison.OrdinalIgnoreCase));
            }

            public const string Tray = "FABX.Tray.exe";
            public const string Approve = "FABX.Approve.exe";

            private readonly List<string> _folders = new();
            private readonly List<Process> _started = new();
            private readonly Process _service;
            private readonly BlockingCollection<string> _lines;

            public string State { get; }
            public string Group { get; } = NewFirewallGroup();
            public string ClientsDir { get; }
            public string StealerExe { get; }
            public string StealerSha { get; }
            public string Decoy { get; }
            public string StealerResult { get; } = TempFiles.NewPath("ladron-resultado.txt");
            public Process? StealerProcess { get; private set; }
            private HashSet<string>? _sessionsBefore;   // FABX-Console-* sessions that existed before this rig's FABX started

            private static HashSet<string> ConsoleSessions() =>
                new(Microsoft.Diagnostics.Tracing.Session.TraceEventSession.GetActiveSessionNames().Where(n => n.StartsWith("FABX-Console-", StringComparison.Ordinal)), StringComparer.Ordinal);

            private readonly string _serviceExe = Fabx.Core.Ipc.FolderAccess.LongPath(Path.GetFullPath(ServiceExe));

            public Rig(bool withDecoy, bool stealerKeepsInternet, bool seedClients = true)
            {
                try
                {
                    ClientsDir = NewFolder("clientes-fabx");
                    CopyHelperAs(ClientsDir, Tray);
                    CopyHelperAs(ClientsDir, Approve);
                    var stealerDir = NewFolder("ladron");
                    StealerExe = CopyHelperAs(stealerDir, "ladron.exe");
                    using (var f = new FileStream(StealerExe, FileMode.Append, FileAccess.Write)) f.WriteByte(0);   // another hash
                    FileOwner.SetToCurrentUser(StealerExe);   // elevated, the copy would be owned by Administrators and never moved
                    StealerSha = ProcessIdentity.Sha256Of(StealerExe);
                    Assert.NotEqual(ProcessIdentity.Sha256Of(Path.Combine(ClientsDir, Tray)), StealerSha);

                    var root = TempFiles.NewPath("Exodus");
                    OwnFolderOf(root);
                    OwnFolderOf(StealerResult);
                    Decoy = Path.Combine(root, @"exodus.wallet\seed.seco");
                    var config = withDecoy
                        ? WriteConfig(new DecoySpec { Path = Decoy, Root = root, Content = "binary", Label = "cartera de prueba" })
                        : WriteConfig();
                    OwnFolderOf(config);
                    State = TempFiles.NewDir("state");
                    OwnFolderOf(State);
                    // The tray and the helper (same bytes: one hash) and the stealer start elevated, like this test: they may run elevated,
                    // and the clients keep their internet. The stealer keeps it only when the test says so.
                    var tray = Path.Combine(ClientsDir, Tray);
                    // seedClients false: FABX's own programs must not need any approval.
                    var clients = seedClients ? new[] { tray } : new string[0];
                    Seed(State, adminRunFor: new[] { StealerExe }.Concat(clients).ToArray(), internetFor: (stealerKeepsInternet ? new[] { StealerExe } : new string[0]).Concat(clients).ToArray());

                    var args = ConsoleArgs(config, State, Group).Concat(new[] { "--trusted-clients", ClientsDir }).ToArray();
                    _sessionsBefore = ConsoleSessions();
                    _service = StartServiceExe(args);
                    _lines = ReadLines(_service);
                    var seen = new List<string>();
                    Assert.True(WaitForLine(_lines, "FABX en marcha", TimeSpan.FromSeconds(30), seen), "FABX did not start: " + string.Join(" | ", seen));
                    Assert.True(WaitForLine(_lines, "Canal de la bandeja listo", TimeSpan.FromSeconds(30), seen), "the pipe is not ready: " + string.Join(" | ", seen));
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            /// <summary>TempFiles puts everything in a folder of its own per call: that folder is this test's to delete.</summary>
            private void OwnFolderOf(string path) => _folders.Add(Path.GetDirectoryName(path)!);

            private string NewFolder(string name)
            {
                var dir = TempFiles.NewDir(name);
                OwnFolderOf(dir);
                return dir;
            }

            /// <summary>The test helper, its config and what it needs to run, under another name (so it has the identity of that name).</summary>
            private static string CopyHelperAs(string folder, string exeName)
            {
                var target = Path.Combine(folder, exeName);
                File.Copy(OutputFile("FABX.TestHelper.exe"), target);
                if (File.Exists(OutputFile("FABX.TestHelper.exe.config"))) File.Copy(OutputFile("FABX.TestHelper.exe.config"), target + ".config");
                foreach (var dll in Directory.GetFiles(AppDomain.CurrentDomain.BaseDirectory, "*.dll").Where(NeededByTheHelper))
                {
                    var copy = Path.Combine(folder, Path.GetFileName(dll));
                    if (!File.Exists(copy)) File.Copy(dll, copy);
                }
                return target;
            }

            private static bool NeededByTheHelper(string dll)
            {
                var name = Path.GetFileName(dll);
                return name == "FABX.Core.dll" || name.StartsWith("System.", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("Microsoft.Win32.", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Microsoft.Bcl.", StringComparison.OrdinalIgnoreCase);
            }

            /// <summary>The stealer opens the decoy (without reading more than a byte): FABX freezes it there.</summary>
            public void StartStealerAtDecoy()
            {
                Assert.Contains(new StateStore(State).Load().Inventory, i => string.Equals(i.Path, Decoy, StringComparison.OrdinalIgnoreCase));   // FABX planted it
                StealerProcess = Track(StartWithOutput(StealerExe, $"open \"{Decoy}\" \"{StealerResult}\"", out _));
            }

            public void StartStealerWaiting() => StealerProcess = Track(StartWithOutput(StealerExe, "wait", out _));

            private Process Track(Process p) { _started.Add(p); return p; }

            public FrozenGroupView WaitForFrozenGroup()
            {
                FrozenGroupView? found = null;
                Assert.True(Rig.PollUntil(() =>
                {
                    found = Status().Frozen.FirstOrDefault(g => string.Equals(g.Culprit.Sha256, StealerSha, StringComparison.OrdinalIgnoreCase));
                    return found != null;
                }, 30000), "the status never showed the frozen stealer");
                Assert.True(Rig.PollUntil(() => IsSuspended(StealerProcess!), 10000), "the stealer is not frozen");
                return found!;
            }

            public NetworkNoticeView WaitForNotice()
            {
                NetworkNoticeView? found = null;
                Assert.True(Rig.PollUntil(() =>
                {
                    found = Status().WithoutInternet.FirstOrDefault(n => string.Equals(n.Sha256, StealerSha, StringComparison.OrdinalIgnoreCase));
                    return found != null;
                }, 30000), "the status never showed the program without internet");
                return found!;
            }

            public EngineStatus Status()
            {
                var answer = Pipe(Tray, Ops.Status, null);
                Assert.True(answer.Response?.Ok == true && answer.Response.Status != null, answer.Describe());
                return answer.Response!.Status!;
            }

            public sealed class PipeAnswer
            {
                public PipeAnswer(int exitCode, PipeResponse? response, string error) { ExitCode = exitCode; Response = response; Error = error; }
                public int ExitCode { get; }
                public PipeResponse? Response { get; }
                public string Error { get; }
                public string Describe() => $"exit {ExitCode}, error '{Error}', response error '{Response?.Error}'";
            }

            /// <summary>One request on the pipe, made by a copy of the test helper that runs as <paramref name="client"/> (in the trusted folder).</summary>
            public PipeAnswer Pipe(string client, string op, string? id, string? expected = null, string? loadDll = null)
            {
                var args = new List<string> { "pipe", _serviceExe, op };
                if (id != null) args.Add(id);
                if (expected != null) { args.Add("--expected"); args.Add(expected); }
                if (loadDll != null) { args.Add("--load-dll"); args.Add(loadDll); }
                var psi = new ProcessStartInfo(Path.Combine(ClientsDir, client), string.Join(" ", args.Select(a => "\"" + a + "\"")))
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardErrorEncoding = Encoding.UTF8,
                };
                using var p = Process.Start(psi)!;
                var error = p.StandardError.ReadToEndAsync();
                using var output = new MemoryStream();
                var copy = p.StandardOutput.BaseStream.CopyToAsync(output);
                if (!p.WaitForExit(40000))
                {
                    try { p.Kill(); } catch (InvalidOperationException) { }
                    p.WaitForExit(5000);
                    error.Wait(10000);
                    throw new TimeoutException("the pipe client did not finish");
                }
                copy.Wait(10000);
                var bytes = output.ToArray();
                return new PipeAnswer(p.ExitCode, bytes.Length > 0 ? Messages.ParseResponse(bytes) : null, error.Wait(10000) ? error.Result : "(stderr not closed)");
            }

            public void Dispose()
            {
                try
                {
                    if (_service is { HasExited: false })
                    {
                        try { _service.StandardInput.WriteLine(); } catch (IOException) { }
                        if (!_service.WaitForExit(5000)) _service.Kill();
                        _service.WaitForExit(10000);
                    }
                }
                finally
                {
                    // A killed FABX leaves its ETW sessions: stop only the ones that appeared after this rig's FABX started, and none when
                    // it was refused (exit 2: another console FABX runs and owns its own sessions).
                    if (_sessionsBefore != null && !(_service is { HasExited: true, ExitCode: 2 }))
                        foreach (var name in ConsoleSessions().Where(n => !_sessionsBefore.Contains(n)).ToList())
                            try { Microsoft.Diagnostics.Tracing.Session.TraceEventSession.GetActiveSession(name)?.Stop(); } catch (Exception e) when (e is InvalidOperationException || e is System.ComponentModel.Win32Exception) { }
                    // The helpers' console hosts were frozen too: undo every freeze FABX recorded, then end what this test started.
                    if (State != null) ResumeEverythingFrozen(State);
                    foreach (var p in _started)
                        try { if (!p.HasExited) p.Kill(); p.WaitForExit(5000); } catch (InvalidOperationException) { }
                    new WindowsFirewallQuarantine(Group).RemoveAll();
                    _service?.Dispose();
                    foreach (var folder in _folders)
                        try { Directory.Delete(folder, recursive: true); } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
                }
            }
        }
    }
}
