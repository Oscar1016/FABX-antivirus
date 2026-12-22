using System.Collections.Generic;
using Fabx.Installer.Actions;
using Xunit;

namespace Fabx.Installer.Tests
{
    /// <summary>The uninstall asks the service to print in the installer's language, and reads both languages back.</summary>
    public class InstallerLanguageTests
    {
        [Theory]
        [InlineData("1033", "en")]
        [InlineData("3082", "es")]
        [InlineData("", "es")]
        [InlineData(null, "es")]
        public void The_language_comes_from_the_product_language(string? productLanguage, string expected) =>
            Assert.Equal(expected, CleanupData.LanguageOf(productLanguage));

        [Theory]
        [InlineData("en")]
        [InlineData("es")]
        public void The_service_is_run_with_the_language(string language)
        {
            var runs = new List<string>();
            var env = new CleanupEnvironment
            {
                FileExists = _ => true,
                CountQuarantine = _ => 0,
                EndHelpers = _ => { },
                Run = (_, args, _) => { runs.Add(args); return new ProcessResult(true, 0, "[]", "", false); },
            };
            var data = new CleanupData { InstallFolder = @"C:\Program Files\FABX\", UiLevel = 5, Language = language };
            UninstallCleanupRunner.Run(CleanupData.From(k => data.ToDictionary().TryGetValue(k, out var v) ? v : null), env);
            Assert.Equal(new[] { "--pending --lang " + language, "--uninstall-cleanup --close --lang " + language }, runs);
        }

        [Theory]
        [InlineData("State folder: deleted", "left: Decoy x")]
        [InlineData("State folder: kept", "kept: Decoy x")]
        [InlineData("State folder: kept (damaged state)", "damaged: Decoy x")]
        public void The_english_lines_of_the_cleanup_are_read(string line, string expected)
        {
            var warnings = new List<string>();
            var env = new CleanupEnvironment
            {
                FileExists = _ => true,
                CountQuarantine = _ => 0,
                EndHelpers = _ => { },
                Run = (_, args, _) => args.StartsWith("--pending")
                    ? new ProcessResult(true, 0, "[]", "", false)
                    : new ProcessResult(true, 1, "Watching sessions stopped: 2\r\n" + line + "\r\nLeft behind:\r\n  Decoy x\r\n", "", false),
                Message = (text, _) => { warnings.Add(text); return UiAnswer.Other; },
            };
            var data = new CleanupData
            {
                InstallFolder = @"C:\Program Files\FABX\",
                UiLevel = 5,
                Language = "en",
                Texts = new UninstallTexts { LeftOver = "left: @DETAILS@", LeftKept = "kept: @DETAILS@", LeftDamaged = "damaged: @DETAILS@" },
            };
            UninstallCleanupRunner.Run(data, env);
            Assert.Equal(expected, Assert.Single(warnings));
        }
    }
}
