using System;
using System.Collections.Generic;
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
            var dir = TempFiles.NewDir("h");
            new DefaultEngineActions(new History(dir), net).QuarantineNetwork(Unsigned(@"C:\Users\ana\Downloads\x.exe", pid: 999999));
            Assert.Single(net.Blocked);
            Assert.Contains("firewall de Windows está apagado", string.Join("\n", new History(dir).ReadLast(10)));
        }

        [Fact]
        public void Failed_rule_is_reported()
        {
            var net = new FakeNetwork { BlockResult = false };
            var dir = TempFiles.NewDir("h");
            new DefaultEngineActions(new History(dir), net).QuarantineNetwork(Unsigned(@"C:\Users\ana\x.exe", pid: 999999));
            Assert.Contains("no se pudo crear la regla", string.Join("\n", new History(dir).ReadLast(10)));
        }

        [Fact]
        public void A_working_quarantine_adds_nothing_to_the_history()
        {
            var net = new FakeNetwork();
            var dir = TempFiles.NewDir("h");
            new DefaultEngineActions(new History(dir), net).QuarantineNetwork(Unsigned(@"C:\Users\ana\x.exe", pid: 999999));
            Assert.Equal(new[] { @"C:\Users\ana\x.exe" }, net.Blocked);
            Assert.Empty(new History(dir).ReadLast(10));   // the engine writes the decision itself
        }

        [Fact]
        public void Without_a_network_quarantine_it_says_so()
        {
            var dir = TempFiles.NewDir("h");
            new DefaultEngineActions(new History(dir)).QuarantineNetwork(Unsigned(@"C:\Users\ana\x.exe", pid: 999999));
            Assert.Contains("cuarentena de red no disponible", string.Join("\n", new History(dir).ReadLast(10)));
        }

        [Fact]
        public void Self_check_removes_orphan_rules()
        {
            var net = new FakeNetwork { Orphans = 2 };
            var dir = TempFiles.NewDir("h");
            new DefaultEngineActions(new History(dir), net).SelfCheck();
            Assert.Equal(1, net.OrphanCalls);
            Assert.Contains("2", string.Join("\n", new History(dir).ReadLast(10)));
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
        public IReadOnlyList<string> BlockedPaths() { lock (Blocked) return Blocked.ToArray(); }
        public int RemoveOrphans() { OrphanCalls++; return Orphans; }
        public int RemoveAll() { lock (Blocked) { var n = Blocked.Count; Blocked.Clear(); return n; } }
    }
}
