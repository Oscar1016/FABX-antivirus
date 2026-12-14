using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Fabx.Installer.Actions
{
    internal readonly struct ProcessResult
    {
        public ProcessResult(bool started, int exitCode, string output, string error, bool timedOut)
        {
            Started = started; ExitCode = exitCode; Output = output; Error = error; TimedOut = timedOut;
        }
        public bool Started { get; }
        public int ExitCode { get; }
        public string Output { get; }
        public string Error { get; }
        public bool TimedOut { get; }
    }

    internal static class ProcessRunner
    {
        /// <summary>Runs a program without a window, captures what it prints, and kills it when it takes longer than <paramref name="timeout"/>.</summary>
        public static ProcessResult Run(string exe, string arguments, TimeSpan timeout)
        {
            var info = new ProcessStartInfo(exe, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            var output = new StringBuilder();
            var error = new StringBuilder();
            Process process;
            try { process = Process.Start(info) ?? throw new InvalidOperationException("no process"); }
            catch (Exception e) when (e is Win32Exception || e is InvalidOperationException || e is System.IO.FileNotFoundException)
            {
                return new ProcessResult(false, -1, "", e.Message, false);
            }
            using (process)
            {
                process.OutputDataReceived += (_, a) => { if (a.Data != null) lock (output) output.AppendLine(a.Data); };
                process.ErrorDataReceived += (_, a) => { if (a.Data != null) lock (error) error.AppendLine(a.Data); };
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                if (!process.WaitForExit((int)Math.Min(int.MaxValue, timeout.TotalMilliseconds)))
                {
                    try { process.Kill(); } catch (Exception e) when (e is InvalidOperationException || e is Win32Exception) { }
                    try { process.WaitForExit(5000); } catch (InvalidOperationException) { }
                    lock (output) lock (error) return new ProcessResult(true, -1, output.ToString(), error.ToString(), true);
                }
                process.WaitForExit();   // flushes the asynchronous output
                lock (output) lock (error) return new ProcessResult(true, process.ExitCode, output.ToString(), error.ToString(), false);
            }
        }
    }
}
