using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Fabx.Installer.Actions;
using Xunit;

namespace Fabx.Installer.Tests
{
    /// <summary>The folder the cleanup runs FABX.Service.exe from: a rooted folder that has it, never a bare name searched on the path as SYSTEM.</summary>
    public class InstallFolderTests
    {
        private const string ProgramFiles = @"C:\Program Files";
        private static Func<string, bool> Exists(params string[] files) => path => files.Contains(path, StringComparer.OrdinalIgnoreCase);

        [Fact]
        public void TheGivenFolder_WhenRootedAndHoldingTheService_IsUsed()
        {
            var log = new List<string>();
            var folder = InstallFolder.Resolve(@"D:\Apps\FABX", Exists(@"D:\Apps\FABX\FABX.Service.exe"), ProgramFiles, log.Add);
            Assert.Equal(@"D:\Apps\FABX\", folder);
            Assert.Empty(log);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("FABX")]
        [InlineData(@"..\FABX\")]
        [InlineData(@"\FABX\")]
        [InlineData("C:FABX")]
        public void MissingOrNotRooted_FallsBackToProgramFiles_AndLogsIt(string? given)
        {
            var log = new List<string>();
            var folder = InstallFolder.Resolve(given, Exists(@"C:\Program Files\FABX\FABX.Service.exe", @"FABX\FABX.Service.exe", @"C:FABX\FABX.Service.exe"), ProgramFiles, log.Add);
            Assert.Equal(@"C:\Program Files\FABX\", folder);
            Assert.Contains(log, l => l.Contains("default install folder"));   // it says it fell back
        }

        [Fact]
        public void RootedButWithoutTheService_FallsBack()
        {
            var log = new List<string>();
            var folder = InstallFolder.Resolve(@"D:\Empty\", Exists(@"C:\Program Files\FABX\FABX.Service.exe"), ProgramFiles, log.Add);
            Assert.Equal(@"C:\Program Files\FABX\", folder);
            Assert.Contains(log, l => l.Contains("default install folder"));   // it says it fell back
        }

        [Fact]
        public void NeitherHasIt_IsNull_AndLogged()
        {
            var log = new List<string>();
            Assert.Null(InstallFolder.Resolve(@"D:\Empty\", Exists(), ProgramFiles, log.Add));
            Assert.NotEmpty(log);
            Assert.Null(InstallFolder.Resolve("", Exists(), ProgramFiles, log.Add));
        }

        [Fact]
        public void Runner_NeverRunsAnythingWhenThereIsNoService()
        {
            var runs = new List<string>();
            var ended = new List<string>();
            var log = new List<string>();
            var env = new CleanupEnvironment
            {
                Log = log.Add,
                FileExists = _ => false,
                ProgramFilesFolder = ProgramFiles,
                Run = (exe, args, _) => { runs.Add(exe + " " + args); return new ProcessResult(true, 0, "[]", "", false); },
                EndHelpers = f => ended.Add(f),
            };
            UninstallCleanupRunner.Run(new CleanupData { InstallFolder = "", UiLevel = 5 }, env);
            Assert.Empty(runs);
            Assert.Empty(ended);
            Assert.Contains(log, l => l.Contains("FABX.Service.exe"));
        }

        [Fact]
        public void Runner_WithAnEmptyFolder_UsesProgramFiles_ForTheServiceAndForEndingTheHelpers()
        {
            var runs = new List<string>();
            var ended = new List<string>();
            var env = new CleanupEnvironment
            {
                FileExists = p => p.Equals(@"C:\Program Files\FABX\FABX.Service.exe", StringComparison.OrdinalIgnoreCase),
                ProgramFilesFolder = ProgramFiles,
                Run = (exe, args, _) => { runs.Add(exe + "|" + args); return new ProcessResult(true, 0, args.StartsWith("--pending") ? "[]" : "ok", "", false); },
                EndHelpers = f => ended.Add(f),
            };
            UninstallCleanupRunner.Run(new CleanupData { InstallFolder = "", UiLevel = 2 }, env);
            Assert.Equal(new[] { @"C:\Program Files\FABX\FABX.Service.exe|--pending --lang es", @"C:\Program Files\FABX\FABX.Service.exe|--uninstall-cleanup --close --lang es" }, runs);
            Assert.Equal(new[] { @"C:\Program Files\FABX\" }, ended);
            Assert.All(runs, r => Assert.True(Path.IsPathRooted(r.Split('|')[0])));
        }
    }
}
