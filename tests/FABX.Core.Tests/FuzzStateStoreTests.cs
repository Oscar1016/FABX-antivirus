using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Fabx.Core.State;
using Xunit;

namespace Fabx.Core.Tests
{
    public class FuzzStateStoreTests
    {
        private static readonly DateTime When = new DateTime(2026, 12, 20, 10, 30, 0, DateTimeKind.Utc);

        /// <summary>state.json as the store writes it, with something of every kind, the old 0.2.x lists included.</summary>
        private static byte[] RealState()
        {
            var state = new FabxState { InstalledUtc = When, DecoyGeneration = 2, FreezingEnabled = true };
            state.Approvals.Add(new Approval { Id = "a1", Kind = ApprovalKind.Resource, Resource = @"C:\Users\José Núñez\cebo.dat", Sha256 = new string('A', 64), CreatedUtc = When });
            state.Approvals.Add(new Approval { Id = "a2", Kind = ApprovalKind.Network, Signer = "Ejemplo S.L.", ExeName = "juego.exe", CreatedUtc = When });
            state.Approvals.Add(new Approval { Id = "a3", Kind = ApprovalKind.AdminRun, Folder = @"C:\Users\José Núñez\AppData\Local\Juego", CreatedUtc = When });
            state.Pending.Add(new PendingFreeze { Pid = 4321, StartTimeUtc = When, ImagePath = @"C:\Users\ana\Downloads\hack.exe", Reason = "abrió un cebo", FrozenUtc = When, Group = "4321-1", Kind = FreezeKind.Decoy, Resource = @"C:\cebo", ResourceLabel = "Cartera", Sha256 = new string('B', 64), SignatureState = Fabx.Core.Identity.SignatureState.Unsigned, SessionId = 1, NetworkBlocked = true });
            state.Pending.Add(new PendingFreeze { Pid = 4330, StartTimeUtc = When, ImagePath = @"C:\Windows\System32\conhost.exe", Group = "4321-1", Role = MemberRole.Child, ParentPid = 4321, ParentStartUtc = When, ParentImagePath = @"C:\hack.exe" });
            state.Inventory.Add(new CreatedItem { Path = @"C:\Users\ana\AppData\Roaming\Exodus", Kind = CreatedKind.Folder, CreatedUtc = When });
            state.Inventory.Add(new CreatedItem { Path = @"C:\Users\ana\AppData\Roaming\Exodus\seed.seco", Sha256 = new string('C', 64), CreatedUtc = When });
            state.QuarantinedNetwork.Add(new string('D', 64));
            state.QuarantinedFiles.Add(new QuarantinedFile { OriginalPath = @"C:\Users\ana\Downloads\x.exe", Sha256 = new string('E', 64), StoredAs = "E.bin", TimeUtc = When });
            state.NetworkNotices.Add(new NetworkNotice { Id = "n1", ImagePath = @"C:\Users\ana\x.exe", Paths = new List<string> { @"C:\Users\ana\x.exe" }, Sha256 = "n1", SignatureState = Fabx.Core.Identity.SignatureState.Unsigned, Enforced = true, Reason = "nuevo", TimeUtc = When, SessionId = 2 });
            state.PendingUnblocks.Add(new PendingUnblock { ApprovalId = "a2", Path = @"C:\Users\ana\x.exe" });
            state.KeptBlocks.Add(new KeptBlock { Path = @"C:\Users\ana\y.exe", Sha256 = "AB", TimeUtc = DateTime.UtcNow });

            var dir = TempFiles.NewDir("real");
            new StateStore(dir).Save(state);
            return File.ReadAllBytes(Path.Combine(dir, "state.json"));
        }

        private static string Key(Approval a) => $"{a.Kind}|{a.Resource}|{a.Sha256}|{a.Signer}|{a.ExeName}|{a.Folder}";

        /// <summary>Loads these bytes and checks what holds for any state file: a whole state, or a fresh one with the file kept aside.</summary>
        private static (FabxState State, string? Error) Load(byte[] bytes)
        {
            var dir = TempFiles.NewDir("fuzz");
            var file = Path.Combine(dir, "state.json");
            File.WriteAllBytes(file, bytes);
            var store = new StateStore(dir);
            var readOnly = store.TryReadOnly(out var seen, out var readError);
            Assert.True(readOnly ? seen is not null : readError is not null && seen is null);
            Assert.True(File.Exists(file));

            var clock = Stopwatch.StartNew();
            var state = store.Load();
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), "slow load: " + clock.Elapsed);
            Assert.Equal(readOnly, store.LastLoadError is null);

            var copies = Directory.GetFiles(dir, "state.corrupt-*.json");
            if (store.LastLoadError is null) Assert.Empty(copies);
            else
            {
                Assert.Equal(bytes, File.ReadAllBytes(Assert.Single(copies)));
                Assert.False(File.Exists(file));
                Assert.Empty(state.Approvals);
                Assert.Empty(state.Pending);
                Assert.Empty(state.Inventory);
            }

            // Everything downstream relies on this.
            Assert.NotEqual(default, state.InstalledUtc);
            Assert.All(state.Approvals, a => Assert.NotNull(a));
            Assert.All(state.Pending, p =>
            {
                Assert.NotNull(p.ImagePath);
                Assert.NotNull(p.Reason);
                Assert.NotNull(p.Group);
                Assert.NotNull(p.Sha256);
                Assert.NotNull(p.ParentImagePath);
                Assert.NotNull(p.ParentSha256);
                _ = p.HasParent;
                _ = p.GroupKey;
            });
            Assert.All(state.Inventory, i => { Assert.False(string.IsNullOrEmpty(i.Path)); Assert.NotNull(i.Sha256); });
            Assert.All(state.QuarantinedNetwork, h => Assert.NotNull(h));
            Assert.All(state.QuarantinedFiles, f => { Assert.NotNull(f.OriginalPath); Assert.NotNull(f.Sha256); Assert.NotNull(f.StoredAs); });
            Assert.All(state.NetworkNotices, n =>
            {
                Assert.NotNull(n.Id);
                Assert.NotNull(n.ImagePath);
                Assert.NotNull(n.Sha256);
                Assert.NotNull(n.Reason);
                Assert.All(n.Paths, p => Assert.NotNull(p));
            });
            Assert.All(state.PendingUnblocks, u => { Assert.NotNull(u.ApprovalId); Assert.NotNull(u.Path); });
            Assert.All(state.KeptBlocks, k => { Assert.NotNull(k.Path); Assert.NotNull(k.Sha256); });
            var error = store.LastLoadError?.Es;
            store.Save(state);   // and it can be saved again
            return (state, error);
        }

        [Fact]
        public void The_real_state_loads_whole()
        {
            var (state, error) = Load(RealState());
            Assert.Null(error);
            Assert.Equal(3, state.Approvals.Count);
            Assert.Equal(2, state.Pending.Count);
            Assert.Equal(2, state.Inventory.Count);
            Assert.Single(state.NetworkNotices);
        }

        [Fact]
        public void A_truncated_state_is_damaged_and_holds_no_approval()
        {
            var real = RealState();
            var cuts = 0;
            Fuzz.ForEachSeed(new[] { 1 }, (r, input) =>
            {
                for (var length = r.Next(12); length < real.Length; length += 1 + r.Next(48))
                {
                    var bytes = real.Take(length).ToArray();
                    input(Encoding.UTF8.GetString(bytes));
                    var (state, error) = Load(bytes);
                    Assert.True(error is not null, $"loaded {length} of {real.Length} bytes");
                    Assert.Empty(state.Approvals);
                    cuts++;
                }
            });
            Assert.True(cuts > 50);
        }

        [Fact]
        public void Damaged_bytes_never_throw_and_never_add_an_approval()
        {
            var real = RealState();
            Fuzz.ForEachSeed(new[] { 11, 12, 13, 14 }, (r, input) =>
            {
                for (var i = 0; i < 30; i++)
                {
                    var bytes = r.Next(20) == 0 ? r.Bytes(r.Next(400)) : r.Damage(real);
                    input(Encoding.UTF8.GetString(bytes));
                    var (state, _) = Load(bytes);
                    // Without a checksum a changed byte inside a text changes that text, and a repeated piece can repeat
                    // an approval: what can be promised is that no new kind of thing is approved.
                    Assert.True(state.Approvals.Select(Key).Distinct().Count() <= 3);
                }
            });
        }

        [Fact]
        public void Removed_and_repeated_keys_never_throw_or_invent_values()
        {
            var real = RealState();
            var originals = Load(real).State.Approvals.Select(a => Key(a).Split('|')).ToList();
            var text = Encoding.UTF8.GetString(real);
            Fuzz.ForEachSeed(new[] { 21, 22, 23, 24 }, (r, input) =>
            {
                for (var i = 0; i < 30; i++)
                {
                    var json = Json.Parse(text);
                    for (var n = r.Next(1, 5); n > 0; n--) json.Mutate(r, newValues: false);
                    input(json.ToString());
                    foreach (var approval in Load(Encoding.UTF8.GetBytes(json.ToString())).State.Approvals)
                    {
                        // A key removed blanks a field (the kind falls back to the first one); it never puts a value in it.
                        var fields = Key(approval).Split('|');
                        Assert.Contains(originals, o => fields.Select((f, at) => f == o[at] || (at == 0 ? f == nameof(ApprovalKind.Resource) : f.Length == 0)).All(same => same));
                    }
                }
            });
        }

        [Fact]
        public void Wrong_types_nulls_huge_numbers_and_deep_nesting_never_throw()
        {
            var real = Encoding.UTF8.GetString(RealState());
            Fuzz.ForEachSeed(new[] { 31, 32, 33, 34 }, (r, input) =>
            {
                for (var i = 0; i < 30; i++)
                {
                    var json = Json.Parse(real);
                    for (var n = r.Next(1, 4); n > 0; n--) json.Mutate(r, newValues: true);
                    var text = json.ToString();
                    input(text);
                    Load(Encoding.UTF8.GetBytes(text));
                }
            });
        }

        [Theory]
        [InlineData("")]
        [InlineData("null")]
        [InlineData("[]")]
        [InlineData("7")]
        [InlineData("{\"pending\":[{\"pid\":1,\"parentPid\":2,\"parentImagePath\":null}]}")]
        [InlineData("{\"pending\":[{\"imagePath\":null,\"reason\":null,\"group\":null,\"sha256\":null,\"signatureState\":null,\"parentSha256\":null,\"parentSignatureState\":null}]}")]
        [InlineData("{\"inventory\":[{\"path\":\"C:\\\\x\"}]}")]
        [InlineData("{\"quarantinedFiles\":[{\"storedAs\":null,\"originalPath\":null,\"sha256\":null}]}")]
        [InlineData("{\"networkNotices\":[{\"paths\":[null],\"imagePath\":null,\"id\":null}],\"pendingUnblocks\":[{\"path\":null,\"approvalId\":null}]}")]
        public void Odd_documents(string text) => Load(Encoding.UTF8.GetBytes(text));

        [Fact]
        public void Very_deep_nesting_does_not_crash_the_process()
        {
            const int depth = 500_000;
            var deep = new string('[', depth) + new string(']', depth);
            foreach (var text in new[] { deep, "{\"unknown\":" + deep + "}", "{\"approvals\":" + deep + "}", "{\"installedUtc\":" + deep + "}", new string('[', depth) })
                Load(Encoding.UTF8.GetBytes(text));
        }
    }
}
