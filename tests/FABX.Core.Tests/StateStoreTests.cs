using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Fabx.Core.Identity;
using Fabx.Core.State;
using Xunit;

namespace Fabx.Core.Tests
{
    public class StateStoreTests
    {
        [Fact]
        public void Save_then_load_roundtrips()
        {
            var dir = TempFiles.NewDir("state"); var store = new StateStore(dir);
            var s = store.Load();
            s.Approvals.Add(new Approval { Kind = ApprovalKind.Network, Sha256 = "AB" });
            s.Pending.Add(new PendingFreeze { Pid = 42, ImagePath = @"C:\Users\José Núñez\x.exe", Reason = "abrió un cebo" });
            store.Save(s);
            var again = new StateStore(dir).Load();
            Assert.Equal("AB", again.Approvals.Single().Sha256);
            Assert.Equal(ApprovalKind.Network, again.Approvals.Single().Kind);
            Assert.Equal(@"C:\Users\José Núñez\x.exe", again.Pending.Single().ImagePath);
            Assert.Equal(s.InstalledUtc, again.InstalledUtc);
        }

        [Fact]
        public void Plan3_pending_without_group_loads_as_its_own_group()
        {
            var dir = TempFiles.NewDir("state");
            File.WriteAllText(Path.Combine(dir, "state.json"), @"{""installedUtc"":""2026-12-01T00:00:00.0000000Z"",""pending"":[{""pid"":42,""startTimeUtc"":""2026-12-01T10:00:00.0000000Z"",""imagePath"":""C:\\x.exe"",""reason"":""abrio un cebo"",""frozenUtc"":""2026-12-01T10:01:00.0000000Z""}]}");
            var store = new StateStore(dir);
            var s = store.Load();
            Assert.Null(store.LastLoadError);
            var p = Assert.Single(s.Pending);
            Assert.Equal(string.Empty, p.Group);
            Assert.Equal($"42-{p.StartTimeUtc.Ticks}", p.GroupKey);
            Assert.Equal(FreezeKind.Other, p.Kind);
            Assert.Equal(MemberRole.Culprit, p.Role);
            Assert.Equal(string.Empty, p.Sha256);
            Assert.Equal(string.Empty, p.SignatureState);
            Assert.Null(p.Resource);
            Assert.Equal(-1, p.SessionId);
        }

        [Fact]
        public void Group_and_details_roundtrip()
        {
            var dir = TempFiles.NewDir("state"); var store = new StateStore(dir);
            var s = store.Load();
            s.Pending.Add(new PendingFreeze { Pid = 7, Group = "7-123", Kind = FreezeKind.BrowserDebug, Role = MemberRole.Launcher, Resource = @"C:\cebo", ResourceLabel = "cartera", Sha256 = "AB", Signer = "Vendor", SignatureState = "Valid", SessionId = 2 });
            store.Save(s);
            var p = new StateStore(dir).Load().Pending.Single();
            Assert.Equal(("7-123", FreezeKind.BrowserDebug, MemberRole.Launcher), (p.Group, p.Kind, p.Role));
            Assert.Equal(("cartera", "AB", "Vendor", "Valid", 2), (p.ResourceLabel, p.Sha256, p.Signer, p.SignatureState, p.SessionId));
        }

        [Fact]
        public void Missing_state_is_new_without_error()
        {
            var store = new StateStore(TempFiles.NewDir("state"));
            var s = store.Load();
            Assert.Null(store.LastLoadError);
            Assert.True((DateTime.UtcNow - s.InstalledUtc).TotalMinutes < 1);
            Assert.Empty(s.Approvals); Assert.Empty(s.Pending); Assert.Empty(s.Inventory); Assert.Empty(s.QuarantinedNetwork);
        }

        [Fact] // Review Focus 2
        public void Corrupt_state_is_kept_aside_and_replaced()
        {
            var dir = TempFiles.NewDir("state");
            File.WriteAllText(Path.Combine(dir, "state.json"), "{ medio escri");
            var store = new StateStore(dir);
            var s = store.Load();
            Assert.NotNull(store.LastLoadError);
            Assert.Empty(s.Approvals);
            Assert.Single(Directory.GetFiles(dir, "state.corrupt-*.json"));
        }

        [Fact] // Review Focus 2 (power cut in the middle of Save)
        public void Leftover_tmp_file_does_not_break_loading()
        {
            var dir = TempFiles.NewDir("state"); var store = new StateStore(dir);
            var s = store.Load(); s.QuarantinedNetwork.Add("CC"); store.Save(s);
            File.WriteAllText(Path.Combine(dir, "state.json.tmp"), "basura");
            var again = new StateStore(dir);
            Assert.Single(again.Load().QuarantinedNetwork);
            Assert.Null(again.LastLoadError);
            again.Save(again.Load());   // and the next save is not blocked by it
        }

        [Fact] // review: a state that was only locked for a moment must not be replaced by an empty one
        public void Locked_state_is_never_overwritten()
        {
            var dir = TempFiles.NewDir("state"); var store = new StateStore(dir);
            var s = store.Load(); s.Approvals.Add(new Approval { Kind = ApprovalKind.Network, Sha256 = "AB" }); store.Save(s);
            var path = Path.Combine(dir, "state.json");
            var before = File.ReadAllText(path);

            var again = new StateStore(dir);
            FabxState loaded;
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))   // a backup tool holds it
                loaded = again.Load();
            Assert.NotNull(again.LastLoadError);
            Assert.Empty(loaded.Approvals);
            Assert.Throws<IOException>(() => again.Save(loaded));
            Assert.Equal(before, File.ReadAllText(path));
        }

        [Fact] // Plan 2 state files have no "kind": those entries are files
        public void Inventory_entries_without_kind_are_files()
        {
            var dir = TempFiles.NewDir("state");
            File.WriteAllText(Path.Combine(dir, "state.json"), @"{""installedUtc"":""2026-12-01T00:00:00.0000000Z"",""inventory"":[{""path"":""C:\\x\\a.dat"",""sha256"":""AB""},{""path"":""C:\\x"",""sha256"":"""",""kind"":1}]}");
            var s = new StateStore(dir).Load();
            Assert.Equal(new[] { CreatedKind.File, CreatedKind.Folder }, s.Inventory.Select(i => i.Kind));
        }

        [Fact] // item 5
        public void Null_pending_unblocks_and_notices_are_dropped_on_load()
        {
            var dir = TempFiles.NewDir("state");
            File.WriteAllText(Path.Combine(dir, "state.json"),
                "{\"pendingUnblocks\":[null,{\"approvalId\":\"a\",\"path\":\"p\"}],\"networkNotices\":[null,{\"id\":\"n\"}],\"quarantinedFiles\":[null]}");
            var store = new StateStore(dir);
            var state = store.Load();
            Assert.Null(store.LastLoadError);
            Assert.Equal("p", Assert.Single(state.PendingUnblocks).Path);
            Assert.Equal("n", Assert.Single(state.NetworkNotices).Id);
            Assert.Empty(state.QuarantinedFiles);
        }

        [Fact] // review (minor): null items in valid JSON must not crash the engine later
        public void Null_items_in_the_state_are_dropped()
        {
            var dir = TempFiles.NewDir("state");
            File.WriteAllText(Path.Combine(dir, "state.json"), @"{""installedUtc"":""2026-12-01T00:00:00.0000000Z"",""approvals"":[null,{""kind"":1,""sha256"":""AB""}],""pending"":[null],""inventory"":[null],""quarantinedNetwork"":[null,""CC""]}");
            var store = new StateStore(dir);
            var s = store.Load();
            Assert.Null(store.LastLoadError);
            Assert.Equal("AB", Assert.Single(s.Approvals).Sha256);
            Assert.Empty(s.Pending);
            Assert.Empty(s.Inventory);
            Assert.Equal(new[] { "CC" }, s.QuarantinedNetwork);
        }

        [Fact]
        public void Concurrent_saves_never_throw_or_corrupt()
        {
            var dir = TempFiles.NewDir("state"); var store = new StateStore(dir);
            var s = store.Load();
            Parallel.For(0, 40, i => store.Save(s));
            var again = new StateStore(dir); again.Load();
            Assert.Null(again.LastLoadError);
        }
    }

    public class ApprovalsTests
    {
        [Fact]
        public void Unsigned_approval_is_by_hash_and_signed_by_publisher()
        {
            var s = new FabxState();
            s.Approvals.Add(Approvals.For(ApprovalKind.Network, WhoUnsigned("tool.exe", sha: "AA"), null));
            s.Approvals.Add(Approvals.For(ApprovalKind.Resource, WhoSigned("backup.exe", "Acme Inc."), @"C:\x\Login Data"));
            Assert.True(Approvals.IsApproved(s, ApprovalKind.Network, WhoUnsigned("tool.exe", sha: "AA"), null));
            Assert.False(Approvals.IsApproved(s, ApprovalKind.Network, WhoUnsigned("tool.exe", sha: "BB"), null));   // updated file → ask again
            Assert.True(Approvals.IsApproved(s, ApprovalKind.Resource, WhoSigned("backup.exe", "Acme Inc."), @"C:\x\Login Data"));
            Assert.False(Approvals.IsApproved(s, ApprovalKind.Resource, WhoSigned("backup.exe", "Acme Inc."), @"C:\x\Cookies"));
            Assert.False(Approvals.IsApproved(s, ApprovalKind.AdminRun, WhoUnsigned("tool.exe", sha: "AA"), null));   // kinds do not mix
        }

        [Fact] // a self-signed "Acme Inc." is not Acme
        public void Invalid_signature_does_not_inherit_a_publisher_approval()
        {
            var s = new FabxState();
            s.Approvals.Add(Approvals.For(ApprovalKind.Network, WhoSigned("backup.exe", "Acme Inc."), null));
            var fake = WhoSigned("backup.exe", "Acme Inc.") with { Signature = new SignatureInfo(SignatureState.Invalid, "Acme Inc."), Sha256 = "FF" };
            Assert.False(Approvals.IsApproved(s, ApprovalKind.Network, fake, null));
        }

        [Fact] // an unreadable file has no hash: an empty hash must not match an empty-hash approval
        public void Empty_hash_never_matches()
        {
            var s = new FabxState();
            s.Approvals.Add(new Approval { Kind = ApprovalKind.Network, Sha256 = "" });
            Assert.False(Approvals.IsApproved(s, ApprovalKind.Network, WhoUnsigned("tool.exe", sha: ""), null));
        }

        [Fact]
        public void Folder_approval_covers_network_for_files_inside()
        {
            var s = new FabxState();
            s.Approvals.Add(new Approval { Kind = ApprovalKind.Network, Folder = @"C:\Users\ana\Tools" });
            Assert.True(Approvals.IsApproved(s, ApprovalKind.Network, WhoUnsigned(@"C:\Users\ana\Tools\v2\a.exe", sha: "CC"), null));
            Assert.False(Approvals.IsApproved(s, ApprovalKind.Network, WhoUnsigned(@"C:\Users\ana\ToolsEvil\a.exe", sha: "CC"), null));
            Assert.False(Approvals.IsApproved(s, ApprovalKind.Resource, WhoUnsigned(@"C:\Users\ana\Tools\a.exe", sha: "CC"), @"C:\x"));   // folders are for network only
        }

        internal static ProcessIdentity WhoUnsigned(string nameOrPath, string sha) =>
            new ProcessIdentity(1234, 1, nameOrPath.Contains('\\') ? nameOrPath : @"C:\x\" + nameOrPath, sha, SignatureInfo.Unsigned, DateTime.UtcNow);

        internal static ProcessIdentity WhoSigned(string name, string signer) =>
            new ProcessIdentity(1234, 1, @"C:\x\" + name, "DD", new SignatureInfo(SignatureState.Valid, signer), DateTime.UtcNow);
    }
}
