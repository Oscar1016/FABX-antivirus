using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Fabx.Core.Ipc;
using Xunit;

namespace Fabx.Core.Tests
{
    /// <summary>
    /// The tray (a standard user) checks who serves the pipe by reading the server's program. Windows does not let a standard user
    /// open a process that runs as SYSTEM, so on every real install the tray took FABX's own service for an impostor ("otro programa
    /// ocupa el canal de FABX") and never connected. CI did not see it: its clients run as administrator. When the process cannot be
    /// opened, the service manager says which service runs in it and what its program is: only administrators can change that.
    /// </summary>
    public class ServiceImagesTests
    {
        private static readonly string Svchost = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "svchost.exe");

        [Fact]
        public void A_running_service_gives_its_program_for_its_own_process()
        {
            var pid = PidOfService("EventLog");
            Assert.Equal(Svchost, ServiceImages.ImageIfServiceRunsIn("EventLog", pid), StringComparer.OrdinalIgnoreCase);
        }

        [Fact]
        public void Another_process_is_not_the_service()
        {
            using var me = Process.GetCurrentProcess();
            Assert.Null(ServiceImages.ImageIfServiceRunsIn("EventLog", me.Id));
            Assert.Null(ServiceImages.ImageIfServiceRunsIn("EventLog", 0));
        }

        [Fact]
        public void A_service_that_does_not_exist_gives_nothing()
        {
            using var me = Process.GetCurrentProcess();
            Assert.Null(ServiceImages.ImageIfServiceRunsIn("FABX-no-existe-" + Guid.NewGuid().ToString("N"), me.Id));
        }

        [Theory]
        [InlineData("\"C:\\Program Files\\FABX\\FABX.Service.exe\"", "C:\\Program Files\\FABX\\FABX.Service.exe")]
        [InlineData("\"C:\\Program Files\\FABX\\FABX.Service.exe\" --flag value", "C:\\Program Files\\FABX\\FABX.Service.exe")]
        [InlineData("C:\\Windows\\system32\\svchost.exe -k LocalServiceNetworkRestricted -p", "C:\\Windows\\system32\\svchost.exe")]
        [InlineData("C:\\Program Files\\FABX\\FABX.Service.exe", "C:\\Program Files\\FABX\\FABX.Service.exe")]
        [InlineData("C:\\Program Files\\FABX\\FABX.Service.exe --x", "C:\\Program Files\\FABX\\FABX.Service.exe")]
        public void The_program_is_read_from_the_service_command_line(string commandLine, string program) =>
            Assert.Equal(program, ServiceImages.ProgramOf(commandLine));

        [Theory]
        [InlineData("")]
        [InlineData("\"unterminated")]
        [InlineData("C:\\tool\\run.bat")]
        public void A_command_line_without_a_program_gives_nothing(string commandLine) => Assert.Null(ServiceImages.ProgramOf(commandLine));

        private static int PidOfService(string name)
        {
            using var sc = Process.Start(new ProcessStartInfo("sc.exe", "queryex " + name) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true })!;
            var output = sc.StandardOutput.ReadToEnd();
            sc.WaitForExit();
            var match = Regex.Match(output, @"PID\s*:\s*(\d+)");
            Assert.True(match.Success, output);
            return int.Parse(match.Groups[1].Value);
        }
    }
}
