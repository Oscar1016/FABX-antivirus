using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Fabx.Core.Config;
using Fabx.Core.Engine;
using Fabx.Core.Freezing;
using Fabx.Core.Identity;
using Fabx.Core.State;
using Xunit;

namespace Fabx.Core.Tests
{
    public class FabxEngineTests
    {
        [Fact] // Review Focus 4
        public void Burst_of_decoy_opens_freezes_and_alerts_once()
        {
            var (engine, fake) = NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                var who = ProcessIdentity.Capture(p.Id)!;
                for (var i = 0; i < 50; i++) engine.Handle(new DecoyOpened(p.Id, DateTime.UtcNow, $@"C:\cebo{i}", "cebo"), who);
                Assert.Single(fake.Frozen);
                Assert.Single(fake.Alerts, a => a.Verdict == Verdict.Freeze);
                Assert.Single(engine.CurrentState.Pending, x => x.Pid == p.Id);
            }
            finally { p.Kill(); }
        }

        [Fact] // Review Focus 4, without an identity: the engine captures it once and remembers the process
        public void Burst_without_identity_freezes_once()
        {
            var (engine, fake) = NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                Thread.Sleep(100);
                for (var i = 0; i < 20; i++) engine.Handle(new DecoyOpened(p.Id, DateTime.UtcNow, $@"C:\cebo{i}", "cebo"), who: null);
                Assert.Single(fake.Frozen);
                Assert.Single(fake.Alerts);
            }
            finally { p.Kill(); }
        }

        [Fact] // Review Focus 3
        public void Event_for_a_process_that_started_later_is_ignored()
        {
            var (engine, fake) = NewEngine();
            var eventTime = DateTime.UtcNow.AddSeconds(-10);
            using var p = TestHelper.Start("wait");
            try
            {
                engine.Handle(new DecoyOpened(p.Id, eventTime, @"C:\cebo", "cebo"), who: null);   // engine captures with notStartedAfter
                Assert.Empty(fake.Frozen);
                Assert.Contains(fake.Alerts, a => a.Verdict == Verdict.LogOnly && a.Reason.Contains("ya terminado"));
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void Freeze_includes_descendants()
        {
            var (engine, fake) = NewEngine();
            using var parent = TestHelper.Start("wait");
            using var child = TestHelper.Start("wait");
            try
            {
                engine.Tree.Started(parent.Id, 1, DateTime.UtcNow.AddSeconds(-2));
                engine.Tree.Started(child.Id, parent.Id, DateTime.UtcNow.AddSeconds(-1));
                engine.Handle(new DecoyOpened(parent.Id, DateTime.UtcNow, @"C:\cebo", "cebo"), ProcessIdentity.Capture(parent.Id));
                Assert.Equal(new[] { parent.Id, child.Id }.OrderBy(x => x), fake.Frozen.Single().OrderBy(x => x));
            }
            finally { parent.Kill(); child.Kill(); }
        }

        [Fact]
        public void Quarantine_is_remembered_and_its_script_host_child_is_frozen()
        {
            var (engine, fake) = NewEngine();
            using var parent = TestHelper.Start("wait");
            try
            {
                var who = ProcessIdentity.Capture(parent.Id)!;   // unsigned, in a temp folder → no internet
                engine.Handle(new ProcessStarted(parent.Id, DateTime.UtcNow, 1), who);
                Assert.Single(fake.Quarantined);
                Assert.Contains(who.Sha256, engine.CurrentState.QuarantinedNetwork);

                var shell = new ProcessIdentity(parent.Id + 100_000, parent.Id, @"C:\Windows\System32\cmd.exe", "EE",
                    new SignatureInfo(SignatureState.Valid, "Microsoft Windows"), DateTime.UtcNow);
                engine.Handle(new ProcessStarted(shell.Pid, DateTime.UtcNow, parent.Id), shell);
                Assert.Contains(fake.Frozen, pids => pids.Contains(shell.Pid));
            }
            finally { parent.Kill(); }
        }

        [Fact] // a real wallet where a decoy would go must never be treated as a decoy (its own app would be frozen)
        public void Only_files_fabx_created_are_decoys()
        {
            var profile = Profiles.NewProfile("José Núñez", @"AppData\Roaming\Exodus\seed.seco", @"AppData\Roaming\Electrum\wallets\default_wallet", @"AppData\Roaming\atomic\x.log");
            var config = FabxConfig.SafeDefault();
            config.Decoys.Add(new DecoySpec { Path = @"{AppData}\Exodus\seed.seco", Label = "cartera Exodus" });
            config.Decoys.Add(new DecoySpec { Path = @"{AppData}\Electrum\wallets\default_wallet", Label = "cartera Electrum" });
            config.Decoys.Add(new DecoySpec { Path = @"{AppData}\atomic\x.log", Label = "cartera Atomic" });
            config.Decoys.Add(new DecoySpec { Path = @"{AppData}\Nada\missing.dat", Label = "no existe" });
            var exodus = Path.Combine(profile.ProfileDir, @"AppData\Roaming\Exodus\seed.seco");
            var atomic = Path.Combine(profile.ProfileDir, @"AppData\Roaming\atomic\x.log");
            var state = new FabxState();
            state.Inventory.Add(new CreatedItem { Path = exodus, Sha256 = ProcessIdentity.Sha256Of(exodus) });
            state.Inventory.Add(new CreatedItem { Path = atomic, Sha256 = "00" });   // FABX made it, but it has been replaced since

            var (decoys, realFiles) = FabxEngine.ResolveDecoys(config, new[] { profile }, state);

            Assert.Equal(new[] { exodus }, decoys.Keys);
            Assert.Equal("cartera Exodus", decoys[exodus]);
            Assert.Equal(2, realFiles.Count);   // Electrum (never created by FABX) and the replaced Atomic file
        }

        [Fact] // Review Focus 1-2
        public void Corrupt_config_and_state_are_reported_at_start()
        {
            var (engine, fake) = NewEngine(configError: "JSON inválido", corruptState: true);
            engine.ReportStartupProblems();
            Assert.Equal(2, fake.Alerts.Count(a => a.Verdict == Verdict.AlertOnly));
        }

        [Fact]
        public void History_rotates_after_one_megabyte()
        {
            var dir = TempFiles.NewDir("hist"); var h = new History(dir);
            for (var i = 0; i < 6000; i++) h.Append(SampleAlert(new string('x', 200)));
            Assert.True(File.Exists(Path.Combine(dir, "history.1.jsonl")));
            Assert.True(new FileInfo(Path.Combine(dir, "history.jsonl")).Length <= 1_100_000);
            Assert.False(File.Exists(Path.Combine(dir, "history.3.jsonl")));
        }

        [Fact]
        public void History_keeps_spanish_text_and_reads_the_last_lines()
        {
            var h = new History(TempFiles.NewDir("hist"));
            h.Append(SampleAlert("abrió un cebo: cartera Exodus"));
            h.Append(SampleAlert("segundo"));
            var last = h.ReadLast(1);
            Assert.Contains("segundo", Assert.Single(last));
            Assert.Contains("abrió un cebo: cartera Exodus", h.ReadLast(5)[0]);
        }

        // ---- helpers -----------------------------------------------------------------------

        internal static EngineAlert SampleAlert(string reason) =>
            new EngineAlert(Verdict.Freeze, reason, new ProcessIdentity(42, 1, @"C:\Users\José Núñez\Downloads\x.exe", "AA", SignatureInfo.Unsigned, DateTime.UtcNow), @"C:\cebo", DateTime.UtcNow);

        private static (FabxEngine Engine, FakeActions Fake) NewEngine(string? configError = null, bool corruptState = false)
        {
            var config = FabxConfig.SafeDefault();
            config.LearningDays = 0;
            var dir = TempFiles.NewDir("state");
            if (corruptState) File.WriteAllText(Path.Combine(dir, "state.json"), "{ roto");
            var fake = new FakeActions();
            var options = new EngineOptions("FABX-Test-f-" + Guid.NewGuid().ToString("N"), "FABX-Test-p-" + Guid.NewGuid().ToString("N"), Array.Empty<UserProfile>(), configError);
            return (new FabxEngine(config, new StateStore(dir), fake, options), fake);
        }
    }

    /// <summary>Records what the engine asked for and does nothing.</summary>
    internal sealed class FakeActions : IEngineActions
    {
        public List<IReadOnlyList<int>> Frozen { get; } = new();
        public List<ProcessIdentity> Quarantined { get; } = new();
        public List<EngineAlert> Alerts { get; } = new();

        public bool Freeze(IReadOnlyList<int> pids) { lock (Frozen) Frozen.Add(pids.ToList()); return true; }
        public void QuarantineNetwork(ProcessIdentity who) { lock (Quarantined) Quarantined.Add(who); }
        public void Alert(EngineAlert alert) { lock (Alerts) Alerts.Add(alert); }
    }

    /// <summary>Records what the engine asked for and lets the real actions do it.</summary>
    internal sealed class RecordingActions : IEngineActions
    {
        private readonly IEngineActions _inner;
        public RecordingActions(IEngineActions inner) => _inner = inner;

        public List<IReadOnlyList<int>> Frozen { get; } = new();
        public List<EngineAlert> Alerts { get; } = new();

        public bool Freeze(IReadOnlyList<int> pids) { lock (Frozen) Frozen.Add(pids.ToList()); return _inner.Freeze(pids); }
        public void QuarantineNetwork(ProcessIdentity who) => _inner.QuarantineNetwork(who);
        public void Alert(EngineAlert alert) { lock (Alerts) Alerts.Add(alert); _inner.Alert(alert); }
    }

    public class FabxEngineIntegrationTests
    {
        [Fact, Trait("Category", "RequiresAdmin")]
        public void Stealer_opening_a_decoy_is_frozen_before_it_reads()
        {
            Elevation.RequireAdmin();
            var profile = Profiles.NewProfile("José Núñez", @"AppData\Roaming\Exodus\exodus.wallet\seed.seco");
            var config = FabxConfig.SafeDefault(); config.LearningDays = 0;
            config.Decoys.Add(new DecoySpec { Path = @"{AppData}\Exodus\exodus.wallet\seed.seco", Label = "cartera Exodus" });
            var fake = new RecordingActions(new DefaultEngineActions(new History(TempFiles.NewDir("h"))));
            var options = new EngineOptions("FABX-Test-f-" + Guid.NewGuid().ToString("N"), "FABX-Test-p-" + Guid.NewGuid().ToString("N"), new[] { profile });
            var decoy = Path.Combine(profile.ProfileDir, @"AppData\Roaming\Exodus\exodus.wallet\seed.seco");
            var store = StoreWithDecoy(decoy);
            using var engine = new FabxEngine(config, store, fake, options);
            engine.Start(); Thread.Sleep(800);
            var result = TempFiles.NewPath();
            using var p = TestHelper.Start("open", decoy, result);
            try
            {
                Thread.Sleep(2500);
                Assert.Contains(fake.Frozen, pids => pids.Contains(p.Id));
                // Frozen because of the decoy, not because of another rule.
                Assert.Contains(fake.Alerts, a => a.Verdict == Verdict.Freeze && a.Who?.Pid == p.Id && string.Equals(a.Resource, decoy, StringComparison.OrdinalIgnoreCase));
                Assert.False(File.Exists(result));   // frozen inside the open: never read a byte
            }
            finally { ProcessFreezer.Resume(p.Id); p.Kill(); }
        }

        /// <summary>
        /// A state store whose inventory says FABX created this decoy (as Plan 3 will record it). The test
        /// helper is approved to run elevated: these tests run as administrator, so without that approval the
        /// unsigned helper would be frozen as soon as it starts, before it ever touches the decoy.
        /// </summary>
        internal static StateStore StoreWithDecoy(string decoy, string? directory = null)
        {
            var store = new StateStore(directory ?? TempFiles.NewDir("s"));
            var state = store.Load();
            state.Inventory.Add(new CreatedItem { Path = decoy, Sha256 = ProcessIdentity.Sha256Of(decoy), CreatedUtc = DateTime.UtcNow });
            state.Approvals.Add(new Approval { Kind = ApprovalKind.AdminRun, Sha256 = ProcessIdentity.Sha256Of(TestHelper.Path), CreatedUtc = DateTime.UtcNow });
            store.Save(state);
            return store;
        }
    }
}
