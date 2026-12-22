using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Fabx.Core.Engine;
using Fabx.Core.Localization;
using Xunit;

namespace Fabx.Core.Tests
{
    public class ReasonsTests
    {
        private static int[] Placeholders(string template) =>
            Regex.Matches(template, @"\{(\d+)\}").Cast<Match>().Select(m => int.Parse(m.Groups[1].Value)).Distinct().OrderBy(i => i).ToArray();

        [Fact]
        public void Every_message_has_both_languages_with_the_same_arguments()
        {
            Assert.NotEmpty(Reasons.Catalog);
            foreach (var m in Reasons.Catalog)
            {
                Assert.False(string.IsNullOrWhiteSpace(m.Code));
                Assert.False(string.IsNullOrWhiteSpace(m.Es), m.Code);
                Assert.False(string.IsNullOrWhiteSpace(m.En), m.Code);
                Assert.Equal(Placeholders(m.Es), Placeholders(m.En));
                Assert.Equal(Enumerable.Range(0, m.Count), Placeholders(m.Es));
                // Every template can be filled with that many arguments.
                var args = Enumerable.Range(0, m.Count).Select(i => "a" + i).ToArray();
                Assert.True(Reasons.TryRender(m.Code, args, spanish: true, out _), m.Code);
                Assert.True(Reasons.TryRender(m.Code, args, spanish: false, out _), m.Code);
            }
            Assert.Equal(Reasons.Catalog.Count, Reasons.Catalog.Select(m => m.Code).Distinct().Count());
        }

        [Fact]
        public void A_reason_inside_another_is_translated_too()
        {
            var inner = Reasons.DecoyOpened.With("cartera Exodus");
            var outer = Reasons.ChildOfProcess.With(42, inner);
            Assert.Equal("hijo del proceso 42: abrió un cebo: cartera Exodus", outer.Es);
            Assert.True(Reasons.TryRender(outer.Code, outer.Args, spanish: false, out var english));
            Assert.Equal("child of process 42: opened a decoy: cartera Exodus", english);
        }

        [Fact]
        public void Braces_and_odd_text_in_an_argument_stay_as_they_are()
        {
            var r = Reasons.DecoyOpened.With("{0} {x} \u001f 3:");
            Assert.Equal("abrió un cebo: {0} {x} \u001f 3:", r.Es);
        }

        [Theory]
        [InlineData(null, new string[0])]
        [InlineData("", new string[0])]
        [InlineData("no.such.code", new[] { "a" })]
        [InlineData("decoy.opened", new string[0])]
        [InlineData("decoy.opened", new[] { "a", "b" })]
        [InlineData("decoy.opened", null)]
        [InlineData("decoy.opened", new[] { "\u001eno.such.code\u001f" })]
        [InlineData("decoy.opened", new[] { "\u001edecoy.opened\u001f99:x" })]
        public void What_this_version_does_not_know_is_not_rendered(string? code, string[]? args) =>
            Assert.False(Reasons.TryRender(code, args, spanish: false, out _));

        [Fact]
        public void The_history_keeps_the_code_and_arguments_beside_the_spanish_text()
        {
            var dir = TempFiles.NewDir("hist");
            var history = new History(dir);
            history.Append(new EngineAlert(Verdict.LogOnly, Reasons.DecoyOpened.With("cartera Exodus"), null, null, DateTime.UtcNow));
            var entry = Assert.Single(history.ReadLastEntries(5));
            Assert.Equal("abrió un cebo: cartera Exodus", entry.Reason);
            Assert.Equal("decoy.opened", entry.Code);
            Assert.Equal(new[] { "cartera Exodus" }, entry.Args);
        }

        [Fact]
        public void A_history_line_without_code_still_loads()
        {
            var dir = TempFiles.NewDir("hist");
            File.WriteAllText(Path.Combine(dir, "history.jsonl"),
                "{\"timeUtc\":\"2026-12-01T10:00:00.0000000Z\",\"verdict\":\"Freeze\",\"reason\":\"algo de antes\"}\n", new UTF8Encoding(false));
            var entry = Assert.Single(new History(dir).ReadLastEntries(5));
            Assert.Equal("algo de antes", entry.Reason);
            Assert.Null(entry.Code);
            Assert.Null(entry.Args);
        }

        [Fact]
        public void The_engine_gives_frozen_programs_and_alerts_their_code()
        {
            var (engine, fake) = FabxEngineTests.NewEngine();
            using var p = TestHelper.Start("wait");
            try
            {
                var who = new Identity.ProcessIdentity(p.Id, 1, @"C:\Users\ana\Downloads\x.exe", "AB", Identity.SignatureInfo.Unsigned,
                    Identity.ProcessIdentity.StartTimeOf(p.Id)!.Value, false);
                engine.Handle(new DecoyOpened(p.Id, DateTime.UtcNow, @"C:\cebo", "cartera Exodus"), who);
                var alert = Assert.Single(fake.Alerts, a => a.Verdict == Verdict.Freeze);
                Assert.Equal("decoy.opened", alert.Code);
                Assert.Equal(new[] { "cartera Exodus" }, alert.Args);
                var group = Assert.Single(engine.Status(null).Frozen);
                Assert.Equal(("decoy.opened", "decoy.opened", "decoy.opened"), (group.Code, group.Culprit.Code, group.Members[0].Code));
                Assert.Equal("cartera Exodus", Assert.Single(group.Args!));
            }
            finally { p.Kill(); }
        }

        [Fact]
        public void Every_decision_names_its_message()
        {
            var engine = new DecisionEngine(Config.FabxConfig.SafeDefault(), 1);
            var who = new Identity.ProcessIdentity(100, 1, @"C:\Users\ana\Downloads\x.exe", "AB", Identity.SignatureInfo.Unsigned, DateTime.UtcNow);
            var decision = engine.Decide(new DecoyOpened(100, DateTime.UtcNow, @"C:\cebo", "cartera Exodus"), who, new State.FabxState(), DateTime.UtcNow);
            Assert.Equal("decoy.opened", decision.Text.Code);
            Assert.Equal(decision.Text.Es, decision.Reason);
        }
    }
}
