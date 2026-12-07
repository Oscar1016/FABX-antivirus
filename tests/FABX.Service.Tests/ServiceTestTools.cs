using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Fabx.Service.Tests
{
    /// <summary>Runs FABX.Service.exe from the test output folder.</summary>
    public static class ServiceTestTools
    {
        public static string ServiceExe => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FABX.Service.exe");

        /// <summary>Runs the service exe to the end and returns its exit code and everything it printed.</summary>
        public static (int Code, string Output) RunServiceExe(params string[] args)
        {
            var psi = new ProcessStartInfo(ServiceExe, string.Join(" ", args.Select(a => "\"" + a + "\"")))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            var error = p.StandardError.ReadToEndAsync();
            var output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(60000)) { p.Kill(); throw new TimeoutException("FABX.Service.exe did not finish"); }
            return (p.ExitCode, output + error.Result);
        }
    }
}
