using System;
using System.IO;
using Fabx.Core.State;
using Fabx.Core.Tests;
using Xunit;

namespace Fabx.Service.Tests
{
    /// <summary>--pending and --uninstall-cleanup print in the language the installer passes with --lang; Spanish without it.</summary>
    public class UninstallLanguageTests
    {
        [Theory]
        [InlineData(new[] { "--pending" }, true)]
        [InlineData(new[] { "--pending", "--lang", "es" }, true)]
        [InlineData(new[] { "--pending", "--lang", "en" }, false)]
        [InlineData(new[] { "--pending", "--LANG", "EN" }, false)]
        [InlineData(new[] { "--pending", "--lang", "fr" }, true)]
        public void The_language_is_read_from_the_arguments(string[] args, bool spanish) => Assert.Equal(spanish, Uninstall.IsSpanish(args));

        [Theory]
        [InlineData("en", "Choose only one")]
        [InlineData("es", "Elige una sola cosa")]
        public void The_cleanup_command_refuses_in_that_language(string language, string expected)
        {
            var previous = Console.Error;
            var error = new StringWriter();
            try
            {
                Console.SetError(error);
                Assert.Equal(1, Uninstall.CleanupCommand(new[] { "--uninstall-cleanup", "--resume", "--close", "--lang", language }));
            }
            finally { Console.SetError(previous); }
            Assert.StartsWith(expected, error.ToString());
        }

        [Fact]
        public void Pending_says_it_cannot_know_in_english()
        {
            var error = new StringWriter();
            var folder = TempFiles.NewDir("state");
            File.WriteAllText(Path.Combine(folder, "state.json"), "{ broken");
            Assert.Equal(3, Uninstall.Pending(folder, new StringWriter(), error, elevated: true, spanish: false));
            Assert.StartsWith("Which programs are waiting cannot be known: The state is damaged", error.ToString());
        }

        [Fact]
        public void The_cleanup_prints_english_lines()
        {
            var folder = TempFiles.NewDir("state");
            new StateStore(folder).Save(new FabxState());
            var output = new StringWriter();
            var options = new CleanupOptions
            {
                StateFolder = folder,
                Spanish = false,
                ServiceRunning = () => false,
                TakeConsoleLock = () => new MemoryStream(),
                OtherFabxRunning = () => false,
                IsElevated = () => true,
                IsTrustedFolder = _ => true,
                RemoveFirewallGroup = _ => 0,
                ActiveSessions = () => Array.Empty<string>(),
                StopSession = _ => true,
            };
            Assert.Equal(0, Uninstall.Cleanup(options, output, new StringWriter()));
            Assert.Equal(new[]
            {
                "Decoys removed: 0", "Firewall rules removed: 0", "Watching sessions stopped: 0", "State folder deleted", "State folder: deleted", "Done: nothing of FABX is left",
            }, output.ToString().Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries));
        }
    }
}
