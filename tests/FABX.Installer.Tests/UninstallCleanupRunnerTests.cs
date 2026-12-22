using System;
using System.Collections.Generic;
using System.Linq;
using Fabx.Installer.Actions;
using WixToolset.Dtf.WindowsInstaller;
using Xunit;

namespace Fabx.Installer.Tests
{
    public class UninstallCleanupRunnerTests
    {
        private const string Folder = @"C:\Program Files\FABX\";

        private sealed class Fake
        {
            public ProcessResult Pending = new(true, 0, "[]", "", false);
            public ProcessResult Cleanup = new(true, 0, "Listo: no queda nada de FABX", "", false);
            public int Quarantine;
            public UiAnswer Answer = UiAnswer.Yes;
            public List<string> Runs = new();
            public List<(string Text, MessageKind Kind)> Messages = new();
            public List<string> Log = new();
            public List<string> Ended = new();
            public List<string> Order = new();

            public CleanupEnvironment Env() => new()
            {
                Log = m => Log.Add(m),
                QuarantineFolder = @"C:\ProgramData\FABX\quarantine",
                FileExists = _ => true,
                CountQuarantine = _ => Quarantine,
                EndHelpers = f => { Ended.Add(f); Order.Add("end"); },
                Message = (t, k) => { Messages.Add((t, k)); Order.Add("message"); return Answer; },
                Run = (exe, args, _) =>
                {
                    Runs.Add(exe + "|" + args);
                    Order.Add(args.Split(' ')[0]);
                    return args.StartsWith("--pending") ? Pending : Cleanup;
                },
            };
        }

        private static CleanupData Data(string pending = "", int ui = 5) => new()
        {
            InstallFolder = Folder,
            PendingProperty = pending,
            UiLevel = ui,
            Texts = new UninstallTexts
            {
                QuestionOne = "one @NAMES@",
                QuestionMany = "many @COUNT@ @NAMES@",
                More = "+@MORE@",
                QuarantineOne = "q1",
                QuarantineMany = "q@FILES@",
                LeftOver = "left: @DETAILS@",
                LeftKept = "kept: @DETAILS@",
                LeftDamaged = "damaged: @DETAILS@",
            },
        };

        private static ProcessResult Json(params string[] names) =>
            new(true, 0, "[" + string.Join(",", names.Select(n => "{\"pid\":1,\"name\":\"" + n + "\"}")) + "]\r\n", "", false);

        [Fact]
        public void NothingPending_NoQuestion_ClosesAndRunsInOrder()
        {
            var f = new Fake();
            UninstallCleanupRunner.Run(Data(), f.Env());
            Assert.Empty(f.Messages);
            Assert.Equal(new[] { "--pending", "end", "--uninstall-cleanup" }, f.Order);
            Assert.Equal(new[] { Folder + "FABX.Service.exe|--pending --lang es", Folder + "FABX.Service.exe|--uninstall-cleanup --close --lang es" }, f.Runs);
            Assert.Equal(new[] { Folder }, f.Ended);
        }

        [Fact]
        public void Pending_Yes_Closes_No_Resumes_Other_Closes()
        {
            foreach (var (answer, verb) in new[] { (UiAnswer.Yes, "--close"), (UiAnswer.No, "--resume"), (UiAnswer.Other, "--close") })
            {
                var f = new Fake { Pending = Json("a.exe", "b.exe"), Answer = answer };
                UninstallCleanupRunner.Run(Data(), f.Env());
                var question = Assert.Single(f.Messages);
                Assert.Equal(MessageKind.Question, question.Kind);
                Assert.Equal("many 2 a.exe, b.exe", question.Text);
                Assert.Equal(Folder + "FABX.Service.exe|--uninstall-cleanup " + verb + " --lang es", f.Runs.Last());
                // the question comes before the helpers are ended and before the cleanup
                Assert.Equal(new[] { "--pending", "message", "end", "--uninstall-cleanup" }, f.Order);
            }
        }

        [Fact]
        public void QuestionIncludesTheQuarantineLine()
        {
            var f = new Fake { Pending = Json("a.exe"), Quarantine = 4 };
            UninstallCleanupRunner.Run(Data(), f.Env());
            Assert.Equal("one a.exe\n\nq4", Assert.Single(f.Messages).Text);
        }

        [Fact]
        public void NoPending_ButQuarantine_InformsOnce()
        {
            var f = new Fake { Quarantine = 2 };
            UninstallCleanupRunner.Run(Data(), f.Env());
            var message = Assert.Single(f.Messages);
            Assert.Equal(MessageKind.Info, message.Kind);
            Assert.Equal("q2", message.Text);
        }

        [Theory]
        [InlineData(3)]
        [InlineData(2)]
        [InlineData(1)]
        public void PendingExitNotZero_IsCannotKnow_NoQuestion_Closes(int exit)
        {
            var f = new Fake { Pending = new ProcessResult(true, exit, "[{\"name\":\"a.exe\"}]", "No se puede saber", false) };
            UninstallCleanupRunner.Run(Data(), f.Env());
            Assert.Empty(f.Messages);
            Assert.EndsWith("--uninstall-cleanup --close --lang es", f.Runs.Last());
        }

        [Fact]
        public void PendingTimeoutOrNotStarted_IsCannotKnow()
        {
            foreach (var r in new[] { new ProcessResult(true, -1, "[]", "", true), new ProcessResult(false, -1, "", "no file", false), new ProcessResult(true, 0, "garbage", "", false) })
            {
                var f = new Fake { Pending = r };
                UninstallCleanupRunner.Run(Data(), f.Env());
                Assert.Empty(f.Messages);
                Assert.EndsWith("--close --lang es", f.Runs.Last());
            }
        }

        [Fact]
        public void Property_Wins_NoQuestion()
        {
            var f = new Fake { Pending = Json("a.exe"), Quarantine = 3 };
            UninstallCleanupRunner.Run(Data("resume"), f.Env());
            Assert.Empty(f.Messages);
            Assert.EndsWith("--uninstall-cleanup --resume --lang es", f.Runs.Last());
        }

        [Fact]
        public void Silent_NeverAsks_AndCloses()
        {
            var f = new Fake { Pending = Json("a.exe"), Quarantine = 3 };
            UninstallCleanupRunner.Run(Data(ui: 2), f.Env());
            Assert.Empty(f.Messages);
            Assert.EndsWith("--uninstall-cleanup --close --lang es", f.Runs.Last());
        }

        [Fact]
        public void CleanupExit1_ShowsTheLeftLines_AsAWarning_AndDoesNotThrow()
        {
            var f = new Fake { Cleanup = new ProcessResult(true, 1, "Sesiones paradas: 2\r\nSe ha dejado:\r\n  Cebo x\r\n  Regla y\r\n", "", false) };
            UninstallCleanupRunner.Run(Data(), f.Env());
            var warning = Assert.Single(f.Messages);
            Assert.Equal(MessageKind.Warning, warning.Kind);
            Assert.Equal("left: Cebo x\nRegla y", warning.Text);
        }

        [Theory]
        [InlineData("Carpeta de estado: borrada", "left: Cebo x")]
        [InlineData("Carpeta de estado: conservada", "kept: Cebo x")]
        [InlineData("Carpeta de estado: conservada (estado dañado)", "damaged: Cebo x")]
        [InlineData("", "left: Cebo x")]   // no line: the "deleted but something left" text
        public void CleanupExit1_ChoosesTheWarningFromTheStateFolderLine(string line, string expected)
        {
            var output = "Sesiones paradas: 2\r\n" + (line.Length > 0 ? line + "\r\n" : "") + "Se ha dejado:\r\n  Cebo x\r\n";
            var f = new Fake { Cleanup = new ProcessResult(true, 1, output, "", false) };
            UninstallCleanupRunner.Run(Data(), f.Env());
            Assert.Equal(expected, Assert.Single(f.Messages).Text);
        }

        [Fact]
        public void CleanupExit2_WarnsWithTheErrorOutput()
        {
            var f = new Fake { Cleanup = new ProcessResult(true, 2, "", "Para el servicio FABX antes de limpiar", false) };
            UninstallCleanupRunner.Run(Data(), f.Env());
            Assert.Equal("left: Para el servicio FABX antes de limpiar", Assert.Single(f.Messages).Text);
        }

        [Fact]
        public void CleanupTimeout_OrNotStarted_Warns_And_SilentDoesNotWarn()
        {
            var f = new Fake { Cleanup = new ProcessResult(true, -1, "", "", true) };
            UninstallCleanupRunner.Run(Data(), f.Env());
            Assert.Equal("left: timeout", Assert.Single(f.Messages).Text);
            var g = new Fake { Cleanup = new ProcessResult(false, -1, "", "missing", false) };
            UninstallCleanupRunner.Run(Data(ui: 2), g.Env());
            Assert.Empty(g.Messages);
            Assert.Contains(g.Log, l => l.Contains("did not finish"));
        }

        [Fact]
        public void AnythingThatThrows_IsLogged_NotRaised()
        {
            var env = new Fake().Env();
            env.CountQuarantine = _ => throw new InvalidOperationException("boom");
            var f = new Fake();
            env.Log = m => f.Log.Add(m);
            UninstallCleanupRunner.Run(Data(), env);
            Assert.Contains(f.Log, l => l.Contains("boom"));
        }

        [Fact]
        public void CleanupData_RoundTripsThroughCustomActionData_WithSemicolonsAndEquals()
        {
            var data = Data("close", 3);
            data.InstallFolder = @"C:\Program Files\FA;BX=1\";
            data.Texts.QuestionMany = "a;b=c;;d @NAMES@ [x] {y}";
            var custom = new CustomActionData();
            foreach (var pair in data.ToDictionary()) custom[pair.Key] = pair.Value;
            var back = new CustomActionData(custom.ToString());
            var read = CleanupData.From(k => back.ContainsKey(k) ? back[k] : null);
            Assert.Equal(data.InstallFolder, read.InstallFolder);
            Assert.Equal("close", read.PendingProperty);
            Assert.Equal(3, read.UiLevel);
            Assert.Equal(data.Texts.QuestionMany, read.Texts.QuestionMany);
            Assert.Equal(data.Texts.LeftOver, read.Texts.LeftOver);
            Assert.Equal(data.Texts.LeftKept, read.Texts.LeftKept);
            Assert.Equal(data.Texts.LeftDamaged, read.Texts.LeftDamaged);
        }
    }
}
