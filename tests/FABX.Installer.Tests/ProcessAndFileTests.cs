using System;
using System.Diagnostics;
using System.IO;
using Fabx.Installer.Actions;
using Xunit;

namespace Fabx.Installer.Tests
{
    public class ProcessRunnerTests
    {
        private static string System32(string name) => Path.Combine(Environment.SystemDirectory, name);

        [Fact]
        public void CapturesOutputAndExitCode()
        {
            var r = ProcessRunner.Run(System32("cmd.exe"), "/c echo hola& echo oops 1>&2& exit /b 7", TimeSpan.FromSeconds(30));
            Assert.True(r.Started);
            Assert.False(r.TimedOut);
            Assert.Equal(7, r.ExitCode);
            Assert.Contains("hola", r.Output);
            Assert.Contains("oops", r.Error);
        }

        [Fact]
        public void Timeout_KillsTheProgram()
        {
            var sw = Stopwatch.StartNew();
            var r = ProcessRunner.Run(System32("ping.exe"), "-n 60 127.0.0.1", TimeSpan.FromMilliseconds(700));
            Assert.True(r.TimedOut);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20));
        }

        [Fact]
        public void MissingProgram_IsNotStarted_NotAnException()
        {
            var r = ProcessRunner.Run(Path.Combine(Path.GetTempPath(), "fabx-does-not-exist", "x.exe"), "", TimeSpan.FromSeconds(5));
            Assert.False(r.Started);
            Assert.NotEmpty(r.Error);
        }
    }

    public class QuarantineCounterTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "fabx-q-" + Guid.NewGuid().ToString("N"));
        public QuarantineCounterTests() => Directory.CreateDirectory(_root);
        public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

        [Fact]
        public void MissingFolder_IsZero() => Assert.Equal(0, QuarantineCounter.Count(Path.Combine(_root, "nope")));

        [Fact]
        public void CountsFilesRecursively()
        {
            Directory.CreateDirectory(Path.Combine(_root, "a", "b"));
            File.WriteAllText(Path.Combine(_root, "1.txt"), "x");
            File.WriteAllText(Path.Combine(_root, "a", "2.txt"), "x");
            File.WriteAllText(Path.Combine(_root, "a", "b", "3.txt"), "x");
            Assert.Equal(3, QuarantineCounter.Count(_root));
        }

        [Fact]
        public void NeverFollowsALink()
        {
            var outside = Path.Combine(Path.GetTempPath(), "fabx-q-out-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(outside);
            try
            {
                File.WriteAllText(Path.Combine(outside, "secret.txt"), "x");
                File.WriteAllText(Path.Combine(_root, "mine.txt"), "x");
                var link = Path.Combine(_root, "link");
                var r = ProcessRunner.Run(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/c mklink /J \"{link}\" \"{outside}\"", TimeSpan.FromSeconds(30));
                Assert.Equal(0, r.ExitCode);
                Assert.Equal(1, QuarantineCounter.Count(_root));
                Assert.Equal(0, QuarantineCounter.Count(link));
            }
            finally
            {
                if (Directory.Exists(Path.Combine(_root, "link"))) Directory.Delete(Path.Combine(_root, "link"), false);   // the link only
                Directory.Delete(outside, true);
            }
        }
    }

    public class FabxProcessesTests
    {
        [Theory]
        [InlineData(@"C:\Program Files\FABX\FABX.Tray.exe", @"C:\Program Files\FABX\", true)]
        [InlineData(@"c:\program files\fabx\FABX.Tray.exe", @"C:\Program Files\FABX", true)]
        [InlineData(@"C:\Program Files\FABX\sub\x.exe", @"C:\Program Files\FABX", true)]
        [InlineData(@"C:\Program Files\FABX-evil\FABX.Tray.exe", @"C:\Program Files\FABX", false)]
        [InlineData(@"C:\Program Files\FABX\..\Other\FABX.Tray.exe", @"C:\Program Files\FABX", false)]
        [InlineData(@"D:\Downloads\FABX.Tray.exe", @"C:\Program Files\FABX", false)]
        [InlineData(null, @"C:\Program Files\FABX", false)]
        [InlineData(@"C:\Program Files\FABX\FABX.Tray.exe", "", false)]
        public void IsInside(string? path, string folder, bool expected) => Assert.Equal(expected, FabxProcesses.IsInside(path, folder));
    }
}
