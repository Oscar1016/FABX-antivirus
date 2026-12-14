using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;
using static Fabx.Service.Tests.ServiceTestTools;

namespace Fabx.Service.Tests
{
    public class UninstallEncodingTests
    {
        /// <summary>
        /// The installer reads what the service prints as UTF-8; the console code page would turn "qué" into bytes it cannot decode.
        /// Run without administrator rights, <c>--pending</c> refuses with a Spanish line that has an accent. (As an administrator it
        /// prints plain-ASCII JSON, which proves nothing about accents, so the check is skipped by returning.)
        /// </summary>
        [Fact]
        public void PendingRefusal_IsUtf8_WhateverTheConsoleCodePageIs()
        {
            var state = Path.Combine(Path.GetTempPath(), "fabx-enc-" + Guid.NewGuid().ToString("N"));
            // The console code page is set to 850 (what a Spanish Windows console uses) first, so the check does not depend on this machine's code page.
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/c \"chcp 850 >nul & \"{ServiceExe}\" --pending --state \"{state}\"\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            var errorBytes = new MemoryStream();
            p.StandardOutput.ReadToEnd();   // nothing on the output; the refusal is small, so reading the error afterwards cannot block
            p.StandardError.BaseStream.CopyTo(errorBytes);
            Assert.True(p.WaitForExit(60000));
            if (p.ExitCode == 0) return;   // elevated test run: nothing to refuse
            Assert.Equal(3, p.ExitCode);
            var bytes = errorBytes.ToArray();
            Assert.False(bytes.Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }), "no byte order mark");
            var text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
            Assert.Equal("No se puede saber qué programas esperan sin ser administrador: ejecuta esta orden como administrador" + Environment.NewLine, text);
        }
    }

    public class OtherFabxTrustTests
    {
        private static Func<int, ProcessTrust> Trust(Dictionary<int, ProcessTrust> map) => pid => map[pid];

        [Fact]
        public void ClassifyingThisVeryProcess_CanBeDone_AndMatchesWhetherItIsElevated()
        {
            var trust = Uninstall.ClassifyProcess(Process.GetCurrentProcess().Id);
            Assert.NotEqual(ProcessTrust.CannotOpen, trust);
            Assert.Equal(Uninstall.IsAdministrator(), trust != ProcessTrust.Standard);
        }

        [Fact]
        public void NoOtherProcess_IsNotRunning() =>
            Assert.False(Uninstall.AnotherRealFabxRuns(new int[0], Trust(new())));

        [Fact]
        public void AStandardUsersProcessWithTheSameName_DoesNotCount()
        {
            // a squatter: any user can copy a program called FABX.Service.exe and run it
            Assert.False(Uninstall.AnotherRealFabxRuns(new[] { 10, 11 }, Trust(new() { [10] = ProcessTrust.Standard, [11] = ProcessTrust.Standard })));
        }

        [Theory]
        [InlineData(ProcessTrust.Elevated)]
        [InlineData(ProcessTrust.System)]
        [InlineData(ProcessTrust.CannotOpen)]   // fail safe: a process that cannot be inspected might be a real FABX
        public void ElevatedSystemOrUnknown_Counts(ProcessTrust trust)
        {
            Assert.True(Uninstall.AnotherRealFabxRuns(new[] { 10, 11 }, Trust(new() { [10] = ProcessTrust.Standard, [11] = trust })));
        }
    }
}
