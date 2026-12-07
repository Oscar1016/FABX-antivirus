using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;

namespace Fabx.Core.Tests
{
    /// <summary>Starts FABX.TestHelper.exe, the program that plays "another process" in tests.</summary>
    public static class TestHelper
    {
        public static string Path =>
            System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FABX.TestHelper.exe");

        public static Process Start(params string[] args)
        {
            var psi = new ProcessStartInfo(Path, string.Join(" ", args.Select(Quote)))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            return Process.Start(psi) ?? throw new InvalidOperationException("Could not start the test helper");
        }

        private static string Quote(string arg) =>
            arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0 ? arg : "\"" + arg.Replace("\"", "\\\"") + "\"";
    }

    public static class Elevation
    {
        public static bool IsElevated()
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }

        public static void RequireAdmin()
        {
            if (!IsElevated()) throw new InvalidOperationException("Run elevated: this test needs administrator rights");
        }
    }

    /// <summary>Temporary paths under a folder owned by this test run, deleted when the run ends.</summary>
    public static class TempFiles
    {
        private static readonly string Root = CreateRoot();

        private static string CreateRoot()
        {
            var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fabx-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            };
            return root;
        }

        public static string NewPath(string? relative = null)
        {
            var path = System.IO.Path.Combine(Root, Guid.NewGuid().ToString("N"), relative ?? "file.tmp");
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            return path;
        }

        public static string NewDir(string relative)
        {
            var path = System.IO.Path.Combine(Root, Guid.NewGuid().ToString("N"), relative);
            Directory.CreateDirectory(path);
            return path;
        }

        public static string NewFile(string relative, string content = "fake")
        {
            var path = NewPath(relative);
            File.WriteAllText(path, content, Encoding.UTF8);
            return path;
        }

        /// <summary>Reads lines while another process may still be writing the file.</summary>
        public static string[] ReadAllLinesShared(string path)
        {
            if (!File.Exists(path)) return Array.Empty<string>();
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs);
            return reader.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        }
    }
}
