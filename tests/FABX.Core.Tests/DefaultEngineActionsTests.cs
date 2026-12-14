using System;
using System.Collections.Generic;
using System.Linq;
using Fabx.Core.Engine;
using Fabx.Core.Identity;
using Fabx.Core.Network;
using Xunit;

namespace Fabx.Core.Tests
{
    public class DefaultEngineActionsTests
    {
        [Fact] // Review Focus 3
        public void Firewall_off_is_reported_and_the_rule_is_still_created()
        {
            var net = new FakeNetwork { Enforcing = false };
            var result = new DefaultEngineActions(new History(TempFiles.NewDir("h")), net).QuarantineNetwork(Unsigned(@"C:\Users\ana\Downloads\x.exe", pid: 999999));
            Assert.Equal(NetworkQuarantineResult.NotEnforcing, result);
            Assert.Single(net.Blocked);
        }

        [Fact]
        public void Failed_rule_is_reported()
        {
            var net = new FakeNetwork { BlockResult = false };
            var result = new DefaultEngineActions(new History(TempFiles.NewDir("h")), net).QuarantineNetwork(Unsigned(@"C:\Users\ana\x.exe", pid: 999999));
            Assert.Equal(NetworkQuarantineResult.Failed, result);
        }

        [Fact]
        public void A_working_quarantine_adds_nothing_to_the_history()
        {
            var net = new FakeNetwork();
            var dir = TempFiles.NewDir("h");
            var result = new DefaultEngineActions(new History(dir), net).QuarantineNetwork(Unsigned(@"C:\Users\ana\x.exe", pid: 999999));
            Assert.Equal(NetworkQuarantineResult.Blocked, result);
            Assert.Equal(new[] { @"C:\Users\ana\x.exe" }, net.Blocked);
            Assert.Empty(new History(dir).ReadLast(10));   // the engine writes the outcome itself
        }

        [Fact]
        public void Without_a_network_quarantine_it_says_so() =>
            Assert.Equal(NetworkQuarantineResult.Unavailable,
                new DefaultEngineActions(new History(TempFiles.NewDir("h"))).QuarantineNetwork(Unsigned(@"C:\Users\ana\x.exe", pid: 999999)));

        [Fact]
        public void Self_check_removes_orphan_rules()
        {
            var net = new FakeNetwork { Orphans = 2 };
            var dir = TempFiles.NewDir("h");
            var result = new DefaultEngineActions(new History(dir), net).SelfCheck(Array.Empty<string>());
            Assert.Equal(1, net.OrphanCalls);
            Assert.Contains("2", Assert.Single(result.Alerts).Reason);
            Assert.Empty(new History(dir).ReadLast(10));   // the engine writes what the self-check reports
        }

        [Fact] // review I3: renaming or deleting its own exe must not give a running program its internet back
        public void Self_check_keeps_the_rules_of_quarantined_programs_still_running()
        {
            var net = new FakeNetwork();
            _ = new DefaultEngineActions(new History(TempFiles.NewDir("h")), net).SelfCheck(new[] { @"C:\Users\ana\Downloads\x.exe" });
            Assert.True(net.LastInUse!(@"C:\Users\ana\Downloads\X.EXE"));
            Assert.False(net.LastInUse!(@"C:\Users\ana\Downloads\other.exe"));
        }

        [Fact] // review I2: a firewall turned off later is not silent
        public void Self_check_reports_when_the_firewall_stops_and_starts_applying_the_rules()
        {
            var net = new FakeNetwork { Enforcing = false };
            net.Blocked.Add(@"C:\Users\ana\Downloads\x.exe");
            var dir = TempFiles.NewDir("h");
            var actions = new DefaultEngineActions(new History(dir), net);
            var first = actions.SelfCheck(Array.Empty<string>());
            var second = actions.SelfCheck(Array.Empty<string>());   // told once, not every few minutes
            var told = Assert.Single(first.Alerts);
            Assert.Contains("apagado", told.Reason);
            Assert.Equal(Verdict.AlertOnly, told.Verdict);
            Assert.False(first.Enforcing);
            Assert.Empty(second.Alerts);
            Assert.False(second.Enforcing);
            net.Enforcing = true;
            var back = actions.SelfCheck(Array.Empty<string>());
            Assert.Contains("vuelve a aplicar", Assert.Single(back.Alerts).Reason);
            Assert.True(back.Enforcing);
            Assert.Empty(new History(dir).ReadLast(10));
        }

        [Fact] // with no program in quarantine there is nothing to warn about
        public void Self_check_says_nothing_about_the_firewall_without_rules()
        {
            var net = new FakeNetwork { Enforcing = false };
            var dir = TempFiles.NewDir("h");
            Assert.Empty(new DefaultEngineActions(new History(dir), net).SelfCheck(Array.Empty<string>()).Alerts);
            Assert.Empty(new History(dir).ReadLast(10));
        }

        [Fact]
        public void The_last_entries_of_a_large_file_are_read_without_the_older_files_or_the_whole_file()
        {
            var dir = TempFiles.NewDir("h");
            var probeDir = TempFiles.NewDir("h-probe");
            var probe = new History(probeDir);
            probe.Append(new EngineAlert(Verdict.LogOnly, new string('x', 200), null, null, new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc)));
            var line = System.IO.File.ReadAllLines(System.IO.Path.Combine(probeDir, "history.jsonl"))[0];
            var big = System.IO.Path.Combine(dir, "history.jsonl");
            using (var writer = new System.IO.StreamWriter(big, false, new System.Text.UTF8Encoding(false)))
                for (var i = 0; i < 20000; i++) writer.Write(line + "\n");   // about 5 MB
            Assert.True(new System.IO.FileInfo(big).Length > 4_000_000);
            var history = new History(dir, long.MaxValue);
            for (var i = 0; i < 5; i++)
                history.Append(new EngineAlert(Verdict.LogOnly, "último " + i, null, null, new DateTime(2026, 12, 2, 10, i, 0, DateTimeKind.Utc)));
            var older = System.IO.Path.Combine(dir, "history.1.jsonl");
            System.IO.File.WriteAllText(older, "no es historia\n");
            using (new System.IO.FileStream(older, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.None))   // opening it would fail
            {
                var last = history.ReadLastEntries(5);
                Assert.Equal(Enumerable.Range(0, 5).Select(i => "último " + i), last.Select(e => e.Reason));
                Assert.Equal(25, history.ReadLastEntries(25).Count);
            }
        }

        [Fact]
        public void History_entries_reach_into_older_files_only_when_they_are_needed()
        {
            var dir = TempFiles.NewDir("h");
            var history = new History(dir, maxFileBytes: 400);   // a file holds two or three entries
            for (var i = 0; i < 12; i++)
                history.Append(new EngineAlert(Verdict.LogOnly, "entrada " + i, null, null, new DateTime(2026, 12, 1, 10, i, 0, DateTimeKind.Utc)));
            Assert.True(System.IO.File.Exists(System.IO.Path.Combine(dir, "history.1.jsonl")));
            var newest = history.ReadLastEntries(2);
            Assert.Equal(new[] { "entrada 10", "entrada 11" }, newest.Select(e => e.Reason));
            var many = history.ReadLastEntries(7);
            Assert.Equal(7, many.Count);
            Assert.Equal(Enumerable.Range(5, 7).Select(i => "entrada " + i), many.Select(e => e.Reason));
        }

        [Fact]
        public void Unblock_removes_the_rule_and_lists_what_is_still_blocked()
        {
            var net = new FakeNetwork();
            net.Blocked.Add(@"C:\Users\ana\x.exe");
            net.Blocked.Add(@"C:\Users\ana\y.exe");
            var actions = new DefaultEngineActions(new History(TempFiles.NewDir("h")), net);
            Assert.Equal(2, actions.BlockedPaths()!.Count);
            Assert.True(actions.Unblock(@"C:\Users\ana\x.exe"));
            Assert.False(actions.Unblock(@"C:\Users\ana\x.exe"));
            Assert.Equal(new[] { @"C:\Users\ana\y.exe" }, actions.BlockedPaths());
        }

        [Fact]
        public void Without_a_network_quarantine_nothing_is_blocked_or_unblocked()
        {
            var actions = new DefaultEngineActions(new History(TempFiles.NewDir("h")));
            Assert.False(actions.Unblock(@"C:\Users\ana\x.exe"));
            Assert.Empty(actions.BlockedPaths()!);
        }

        [Fact]
        public void History_entries_skip_broken_lines()
        {
            var dir = TempFiles.NewDir("h");
            var history = new History(dir);
            var who = Unsigned(@"C:\Users\ana\x.exe", pid: 4242);
            history.Append(new EngineAlert(Verdict.Freeze, "primero", who, @"C:\cebo", new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc)));
            System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "history.jsonl"), "{ roto\nno es json\n\n{}\n");
            history.Append(new EngineAlert(Verdict.LogOnly, "segundo", null, null, new DateTime(2026, 12, 1, 11, 0, 0, DateTimeKind.Utc)));
            System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "history.jsonl"), "[1,2\n");
            history.Append(new EngineAlert(Verdict.AlertOnly, "tercero", who, null, new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc)));

            var entries = history.ReadLastEntries(10);
            Assert.Equal(new[] { "primero", "segundo", "tercero" }, entries.Select(e => e.Reason));
            var first = entries[0];
            Assert.Equal("Freeze", first.Verdict);
            Assert.Equal(4242, first.Pid);
            Assert.Equal(@"C:\Users\ana\x.exe", first.ImagePath);
            Assert.Equal("AA", first.Sha256);
            Assert.Equal("Unsigned", first.Signature);
            Assert.Equal(@"C:\cebo", first.Resource);
            Assert.Equal(new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc), first.TimeUtc);
            Assert.Null(entries[1].Pid);
            // The count is of good entries: broken lines in between do not use it up.
            Assert.Equal(new[] { "segundo", "tercero" }, history.ReadLastEntries(2).Select(e => e.Reason));
            Assert.Empty(new History(TempFiles.NewDir("h2")).ReadLastEntries(5));
        }

        private static ProcessIdentity Unsigned(string path, int pid) =>
            new(pid, 1, path, "AA", SignatureInfo.Unsigned, DateTime.UtcNow, false);
    }

    /// <summary>Records what is asked of the firewall.</summary>
    internal sealed class FakeNetwork : INetworkQuarantine
    {
        public bool Enforcing { get; set; } = true;
        public bool BlockResult { get; set; } = true;
        public int Orphans { get; set; }
        public int OrphanCalls { get; private set; }
        public List<string> Blocked { get; } = new();

        public bool IsEnforcing() => Enforcing;
        public bool Block(string imagePath, string sha256) { lock (Blocked) Blocked.Add(imagePath); return BlockResult; }
        public bool Unblock(string imagePath) { lock (Blocked) return Blocked.Remove(imagePath); }
        public IReadOnlyList<string>? BlockedPaths() { lock (Blocked) return Blocked.ToArray(); }
        public Func<string, bool>? LastInUse { get; private set; }
        public int RemoveOrphans(Func<string, bool>? stillInUse = null) { OrphanCalls++; LastInUse = stillInUse; return Orphans; }
        public int RemoveAll() { lock (Blocked) { var n = Blocked.Count; Blocked.Clear(); return n; } }
    }
}
