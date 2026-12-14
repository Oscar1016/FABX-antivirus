using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using Fabx.Core.Decoys;
using Fabx.Core.Freezing;
using Fabx.Core.Identity;
using Fabx.Core.Network;
using Fabx.Core.State;
using Fabx.Core.Tests;
using Microsoft.Diagnostics.Tracing.Session;
using Xunit;
using Helper = Fabx.Core.Tests.TestHelper;
using static Fabx.Service.Tests.ServiceTestTools;

namespace Fabx.Service.Tests
{
    /// <summary>
    /// <c>--pending</c> and <c>--uninstall-cleanup</c>. Most run in this process with temporary state folders and fake
    /// "is the service running" answers; nothing here touches the real %ProgramData%\FABX, the real decoys, FABX's
    /// firewall group or FABX's own ETW sessions.
    /// </summary>
    public class UninstallTests
    {
        [DataContract]
        private sealed class PendingRow
        {
            [DataMember(Name = "pid")] public int Pid { get; set; }
            [DataMember(Name = "startTimeUtc")] public string StartTimeUtc { get; set; } = "";
            [DataMember(Name = "imagePath")] public string ImagePath { get; set; } = "";
            [DataMember(Name = "name")] public string Name { get; set; } = "";
            [DataMember(Name = "kind")] public string Kind { get; set; } = "";
        }

        private static List<PendingRow> ParseRows(string json)
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
            return ((PendingRow[])new DataContractJsonSerializer(typeof(PendingRow[])).ReadObject(stream)).ToList();
        }

        private sealed class Calls
        {
            public readonly List<string> Firewall = new();
            public readonly List<string> Stopped = new();
            public bool StopResult = true;
        }

        private static CleanupOptions Options(string stateDir, PendingAction action, Calls calls, bool service = false, bool console = false) => new()
        {
            StateFolder = stateDir,
            Action = action,
            ServiceRunning = () => service,
            ConsoleRunning = () => console,
            IsTrustedFolder = _ => true,   // the temp folder belongs to the current user, not to Administrators
            RemoveFirewallGroup = group => { calls.Firewall.Add(group); return 0; },
            ActiveSessions = () => new[] { "FABX-FileOpen" },
            StopSession = name => { calls.Stopped.Add(name); return calls.StopResult; },
        };

        private static (int Code, string Output, string Error) RunCleanup(CleanupOptions options)
        {
            var output = new StringWriter();
            var error = new StringWriter();
            var code = Uninstall.Cleanup(options, output, error);
            return (code, output.ToString(), error.ToString());
        }

        private static string NewStateDir() => TempFiles.NewDir("state");

        private static PendingFreeze PendingFor(Process p, DateTime? start = null) => new()
        {
            Pid = p.Id,
            StartTimeUtc = start ?? ProcessIdentity.StartTimeOf(p.Id)!.Value,
            ImagePath = Helper.Path,
            Kind = FreezeKind.Decoy,
        };

        private static void Save(string stateDir, params PendingFreeze[] pendings)
        {
            var store = new StateStore(stateDir);
            var s = store.Load();
            s.Pending.AddRange(pendings);
            store.Save(s);
        }

        private static Process FrozenHelper()
        {
            var p = Helper.Start("wait");
            Assert.True(ProcessFreezer.Suspend(p.Id));
            return p;
        }

        private static void Release(params Process[] processes)
        {
            foreach (var p in processes)
            {
                try
                {
                    if (!p.HasExited) { ProcessFreezer.ResumeFully(p.Id, ProcessIdentity.StartTimeOf(p.Id) ?? DateTime.UtcNow); p.Kill(); }
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                p.Dispose();
            }
        }

        [Fact]
        public void Pending_lists_frozen_programs_as_json()
        {
            var stateDir = NewStateDir();
            var live = FrozenHelper();
            try
            {
                var dead = new PendingFreeze { Pid = 999999, StartTimeUtc = DateTime.UtcNow.AddHours(-1), ImagePath = @"C:\nada\muerto.exe", Kind = FreezeKind.Decoy };
                Save(stateDir, PendingFor(live), dead);
                var before = File.ReadAllBytes(Path.Combine(stateDir, "state.json"));

                var (code, output) = RunServiceExe("--pending", "--state", stateDir);

                Assert.True(code == 0, output);
                var rows = ParseRows(output);
                var row = Assert.Single(rows);
                Assert.Equal(live.Id, row.Pid);
                Assert.Equal(Helper.Path, row.ImagePath);
                Assert.Equal("FABX.TestHelper.exe", row.Name);
                Assert.Equal("Decoy", row.Kind);
                Assert.True(DateTime.TryParse(row.StartTimeUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out var start));
                Assert.True((start - ProcessIdentity.StartTimeOf(live.Id)!.Value).Duration() < TimeSpan.FromSeconds(1));
                Assert.Equal(before, File.ReadAllBytes(Path.Combine(stateDir, "state.json")));   // reading changes nothing
                Assert.True(IsSuspended(live));
            }
            finally { Release(live); }
        }

        [Fact]
        public void Pending_with_nobody_frozen_is_an_empty_array_and_creates_nothing()
        {
            var stateDir = Path.Combine(NewStateDir(), "no-existe");
            var (code, output) = RunServiceExe("--pending", "--state", stateDir);
            Assert.True(code == 0, output);
            Assert.Empty(ParseRows(output));
            Assert.False(Directory.Exists(stateDir));
        }

        [Fact]
        public void Pending_leaves_out_a_reused_pid()
        {
            var stateDir = NewStateDir();
            var other = FrozenHelper();
            try
            {
                Save(stateDir, PendingFor(other, DateTime.UtcNow.AddHours(-3)));
                var output = new StringWriter();
                Assert.Equal(0, Uninstall.Pending(stateDir, output, new StringWriter()));
                Assert.Empty(ParseRows(output.ToString()));
            }
            finally { Release(other); }
        }

        [Fact]
        public void Cleanup_refuses_while_the_service_runs()
        {
            var stateDir = NewStateDir();
            var calls = new Calls();
            var (code, _, error) = RunCleanup(Options(stateDir, PendingAction.None, calls, service: true));
            Assert.Equal(2, code);
            Assert.Contains("servicio", error);
            Assert.True(Directory.Exists(stateDir));
            Assert.Empty(calls.Firewall);
            Assert.Empty(calls.Stopped);
        }

        [Fact]
        public void Cleanup_refuses_while_a_console_FABX_runs()
        {
            var stateDir = NewStateDir();
            var calls = new Calls();
            var (code, _, error) = RunCleanup(Options(stateDir, PendingAction.None, calls, console: true));
            Assert.Equal(2, code);
            Assert.Contains("consola", error);
            Assert.True(Directory.Exists(stateDir));
            Assert.Empty(calls.Firewall);
        }

        [Fact]
        public void Cleanup_resume_thaws_the_same_process_only()
        {
            var stateDir = NewStateDir();
            var same = FrozenHelper();
            var reused = FrozenHelper();   // its PID is in the state, but with the start time of another process
            try
            {
                Save(stateDir, PendingFor(same), PendingFor(reused, DateTime.UtcNow.AddHours(-3)));
                var calls = new Calls();

                var (code, output, error) = RunCleanup(Options(stateDir, PendingAction.Resume, calls));

                Assert.True(code == 0, output + error);
                Assert.False(IsSuspended(same));
                Assert.False(same.HasExited);
                Assert.True(IsSuspended(reused));   // not the process FABX froze: not touched
                Assert.Contains("Reanudados: 1", output);
                Assert.False(Directory.Exists(stateDir));
            }
            finally { Release(same, reused); }
        }

        [Fact]
        public void Cleanup_close_ends_the_same_process_only()
        {
            var stateDir = NewStateDir();
            var same = FrozenHelper();
            var reused = FrozenHelper();
            try
            {
                Save(stateDir, PendingFor(same), PendingFor(reused, DateTime.UtcNow.AddHours(-3)));

                var (code, output, error) = RunCleanup(Options(stateDir, PendingAction.Close, new Calls()));

                Assert.True(code == 0, output + error);
                Assert.True(same.WaitForExit(5000));
                Assert.False(reused.HasExited);
                Assert.True(IsSuspended(reused));
                Assert.Contains("Cerrados: 1", output);
            }
            finally { Release(same, reused); }
        }

        [Fact]
        public void Cleanup_with_waiting_programs_needs_a_choice_and_does_nothing_without_one()
        {
            var stateDir = NewStateDir();
            var frozen = FrozenHelper();
            try
            {
                Save(stateDir, PendingFor(frozen));
                var calls = new Calls();

                var (code, _, error) = RunCleanup(Options(stateDir, PendingAction.None, calls));

                Assert.Equal(1, code);
                Assert.Contains("--resume", error);
                Assert.True(IsSuspended(frozen));
                Assert.True(File.Exists(Path.Combine(stateDir, "state.json")));
                Assert.Empty(calls.Firewall);
                Assert.Empty(calls.Stopped);
            }
            finally { Release(frozen); }
        }

        [Fact]
        public void Cleanup_without_waiting_programs_needs_no_choice()
        {
            var stateDir = NewStateDir();
            Save(stateDir, new PendingFreeze { Pid = 999999, StartTimeUtc = DateTime.UtcNow.AddHours(-1), ImagePath = @"C:\nada\muerto.exe" });
            var calls = new Calls();
            var (code, output, error) = RunCleanup(Options(stateDir, PendingAction.None, calls));
            Assert.True(code == 0, output + error);
            Assert.False(Directory.Exists(stateDir));
        }

        [Fact]
        public void Cleanup_removes_intact_decoys_and_deletes_the_state_folder_with_its_quarantine()
        {
            var stateDir = NewStateDir();
            var profile = TestDecoys.Profile("ana");
            var store = new StateStore(stateDir);
            var s = store.Load();
            var decoy = DecoyPlanter.Plant(TestDecoys.Config(TestDecoys.Exodus), new[] { profile }, s, DateTime.UtcNow).Created.Single();
            store.Save(s);
            var quarantine = Path.Combine(stateDir, "quarantine");
            Directory.CreateDirectory(quarantine);
            File.WriteAllText(Path.Combine(quarantine, "malo.exe"), "x");
            var calls = new Calls();

            var (code, output, error) = RunCleanup(Options(stateDir, PendingAction.None, calls));

            Assert.True(code == 0, output + error);
            Assert.False(File.Exists(decoy));
            Assert.False(Directory.Exists(stateDir));
            Assert.Contains("Cebos retirados: 1", output);
            Assert.Equal(new[] { WindowsFirewallQuarantine.DefaultGroup }, calls.Firewall);
            Assert.Equal(new[] { "FABX-FileOpen" }, calls.Stopped);
        }

        [Fact]
        public void Cleanup_leaves_files_that_are_not_FABX_s()
        {
            var stateDir = NewStateDir();
            var profile = TestDecoys.Profile("ana");
            var store = new StateStore(stateDir);
            var s = store.Load();
            var decoy = DecoyPlanter.Plant(TestDecoys.Config(TestDecoys.Exodus), new[] { profile }, s, DateTime.UtcNow).Created.Single();
            store.Save(s);
            File.WriteAllText(decoy, "ahora es un archivo mío");   // changed since FABX made it

            var (code, output, error) = RunCleanup(Options(stateDir, PendingAction.None, new Calls()));

            Assert.Equal(1, code);
            Assert.True(File.Exists(decoy));
            Assert.Equal("ahora es un archivo mío", File.ReadAllText(decoy));
            Assert.Contains(decoy, output + error);
            Assert.False(Directory.Exists(stateDir));   // the other steps still ran
        }

        [Fact]
        public void Cleanup_deletes_a_link_inside_the_state_folder_but_never_what_it_points_to()
        {
            var stateDir = NewStateDir();
            var precious = TempFiles.NewDir("mis-cosas");
            var keep = Path.Combine(precious, "foto.jpg");
            File.WriteAllText(keep, "mía");
            var quarantine = Path.Combine(stateDir, "quarantine");
            Directory.CreateDirectory(quarantine);
            Junction.Create(Path.Combine(quarantine, "enlace"), precious);

            var (code, output, error) = RunCleanup(Options(stateDir, PendingAction.None, new Calls()));

            Assert.True(code == 0, output + error);
            Assert.False(Directory.Exists(stateDir));
            Assert.True(File.Exists(keep));
            Assert.Equal("mía", File.ReadAllText(keep));
        }

        [Fact]
        public void Cleanup_deletes_a_state_folder_that_is_itself_a_link_without_following_it()
        {
            var target = TempFiles.NewDir("otra-carpeta");
            var keep = Path.Combine(target, "state.json");
            File.WriteAllText(keep, "{}");
            var stateDir = Path.Combine(TempFiles.NewDir("padre"), "FABX");
            Junction.Create(stateDir, target);

            var (code, output, error) = RunCleanup(Options(stateDir, PendingAction.None, new Calls()));

            Assert.True(code == 0, output + error);
            Assert.False(Directory.Exists(stateDir));
            Assert.True(File.Exists(keep));
        }

        [Fact]
        public void Cleanup_refuses_a_folder_that_holds_other_files_but_runs_the_other_steps()
        {
            var stateDir = NewStateDir();
            var mine = Path.Combine(stateDir, "mis-fotos.jpg");
            File.WriteAllText(mine, "mía");
            var calls = new Calls();

            var (code, output, error) = RunCleanup(Options(stateDir, PendingAction.None, calls));

            Assert.Equal(1, code);
            Assert.True(File.Exists(mine));
            Assert.Contains("mis-fotos.jpg", output + error);
            Assert.Single(calls.Firewall);   // the firewall and the sessions are still cleaned
            Assert.Single(calls.Stopped);
        }

        [Fact]
        public void Cleanup_refuses_a_folder_that_is_not_trusted_and_does_not_read_its_state()
        {
            var stateDir = NewStateDir();
            var frozen = FrozenHelper();
            try
            {
                Save(stateDir, PendingFor(frozen));   // a planted state could name any process
                var calls = new Calls();
                var options = Options(stateDir, PendingAction.Close, calls);
                options.IsTrustedFolder = _ => false;

                var (code, output, error) = RunCleanup(options);

                Assert.Equal(1, code);
                Assert.False(frozen.HasExited);
                Assert.True(Directory.Exists(stateDir));
                Assert.Contains(stateDir, output + error);
            }
            finally { Release(frozen); }
        }

        [Fact]
        public void Cleanup_runs_every_step_even_when_one_fails_and_says_what_was_left()
        {
            var stateDir = NewStateDir();
            var calls = new Calls { StopResult = false };
            var options = Options(stateDir, PendingAction.None, calls);
            options.RemoveFirewallGroup = _ => throw new InvalidOperationException("firewall caído");

            var (code, output, error) = RunCleanup(options);

            Assert.Equal(1, code);
            Assert.Single(calls.Stopped);
            Assert.False(Directory.Exists(stateDir));   // still deleted
            Assert.Contains("firewall", (output + error).ToLowerInvariant());
            Assert.Contains("FABX-FileOpen", output + error);
        }

        [Fact]
        public void Cleanup_resume_that_cannot_thaw_is_said_and_exits_with_1()
        {
            var stateDir = NewStateDir();
            var frozen = FrozenHelper();
            try
            {
                Save(stateDir, PendingFor(frozen));
                var options = Options(stateDir, PendingAction.Resume, new Calls());
                options.Resume = (_, _) => false;

                var (code, output, error) = RunCleanup(options);

                Assert.Equal(1, code);
                Assert.Contains(frozen.Id.ToString(), output + error);
                Assert.False(Directory.Exists(stateDir));
            }
            finally { Release(frozen); }
        }

        [Fact]
        public void Sessions_to_stop_are_the_services_own_and_the_console_ones_only_when_no_console_runs()
        {
            var active = new[] { "NT Kernel Logger", "FABX-FileOpen", "FABX-ProcessStart", "FABX-Console-FileOpen", "FABX-Test-abc", "Otra", "fabx-fileopen-x" };
            Assert.Equal(new[] { "FABX-FileOpen", "FABX-ProcessStart", "FABX-Console-FileOpen" }, Uninstall.SessionsToStop(active, consoleRunning: false));
            Assert.Equal(new[] { "FABX-FileOpen", "FABX-ProcessStart" }, Uninstall.SessionsToStop(active, consoleRunning: true));
        }

        [Fact]
        public void The_command_rejects_bad_options_before_doing_anything()
        {
            var stateDir = NewStateDir();
            var (both, bothOutput) = RunServiceExe("--uninstall-cleanup", "--resume", "--close", "--state", stateDir);
            Assert.Equal(1, both);
            Assert.Contains("--resume", bothOutput);
            var (group, groupOutput) = RunServiceExe("--uninstall-cleanup", "--resume", "--firewall-group", "Windows Defender Firewall", "--state", stateDir);
            Assert.Equal(1, group);
            Assert.Contains("--firewall-group", groupOutput);
            Assert.True(Directory.Exists(stateDir));
        }

        [Fact, Trait("Category", "RequiresAdmin")]
        public void Cleanup_removes_the_firewall_group_and_etw_sessions()
        {
            Elevation.RequireAdmin();
            var group = NewFirewallGroup();
            var firewall = new WindowsFirewallQuarantine(group);
            var other = new WindowsFirewallQuarantine(NewFirewallGroup());   // another test's group: must stay
            var session = "FABX-Test-Etw-" + Guid.NewGuid().ToString("N");
            var otherSession = "FABX-Test-Etw-" + Guid.NewGuid().ToString("N");
            var stateDir = NewStateDir();
            TraceEventSession? mine = null, theirs = null;
            try
            {
                mine = new TraceEventSession(session);
                theirs = new TraceEventSession(otherSession);
                Assert.True(firewall.Block(Helper.Path, "x"));
                Assert.True(other.Block(Helper.Path, "y"));
                Assert.Single(firewall.BlockedPaths()!);

                var output = new StringWriter();
                var options = new CleanupOptions
                {
                    StateFolder = stateDir,
                    FirewallGroup = group,
                    ServiceRunning = () => false,
                    ConsoleRunning = () => false,
                    IsTrustedFolder = _ => true,
                    ActiveSessions = () => new[] { session },   // only the session this test made, never FABX's own
                };
                var code = Uninstall.Cleanup(options, output, new StringWriter());

                Assert.True(code == 0, output.ToString());
                Assert.Empty(firewall.BlockedPaths()!);
                Assert.Single(other.BlockedPaths()!);
                Assert.Null(TraceEventSession.GetActiveSession(session));
                Assert.NotNull(TraceEventSession.GetActiveSession(otherSession));
                Assert.False(Directory.Exists(stateDir));
            }
            finally
            {
                firewall.RemoveAll();
                other.RemoveAll();
                mine?.Dispose();
                theirs?.Dispose();
                foreach (var name in new[] { session, otherSession })
                    using (var left = TraceEventSession.GetActiveSession(name)) left?.Stop();
            }
        }
    }
}
