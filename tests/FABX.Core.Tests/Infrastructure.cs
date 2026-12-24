using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Fabx.Core.Config;

namespace Fabx.Core.Tests
{
    /// <summary>Whether a process is frozen.</summary>
    public static class Suspension
    {
        /// <summary>
        /// Every thread has a suspend count. Its wait reason is not enough: a thread waiting inside the kernel
        /// (a pipe write, an open held by an oplock) is already suspended but shows its old reason until it returns.
        /// </summary>
        public static bool IsFrozen(Process p)
        {
            p.Refresh();
            var threads = p.Threads.Cast<ProcessThread>().Select(t => t.Id).ToList();
            return threads.Count > 0 && threads.All(id => SuspendCount(id) > 0);
        }

        /// <summary>Freezes a live test process the way the engine does (with its start time).</summary>
        public static bool Suspend(Process p) => Fabx.Core.Freezing.ProcessFreezer.Suspend(p.Id, p.StartTime.ToUniversalTime());

        /// <summary>Whether any thread of the process is not suspended (it runs, or waits for something other than being resumed).</summary>
        public static bool HasRunningThread(Process p)
        {
            p.Refresh();
            return p.Threads.Cast<ProcessThread>().Any(t => SuspendCount(t.Id) == 0);
        }

        /// <summary>Whether any thread of the process is suspended.</summary>
        public static bool HasSuspendedThread(Process p)
        {
            p.Refresh();
            return p.Threads.Cast<ProcessThread>().Any(t => SuspendCount(t.Id) > 0);
        }

        private static long SuspendCount(int threadId)
        {
            var handle = OpenThread(ThreadQueryLimitedInformation, false, threadId);
            if (handle == IntPtr.Zero) return -1;
            try { return NtQueryInformationThread(handle, ThreadSuspendCount, out var count, sizeof(uint), out _) == 0 ? count : -1; }
            finally { CloseHandle(handle); }
        }

        private const int ThreadQueryLimitedInformation = 0x0800;
        private const int ThreadSuspendCount = 35;

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenThread(int access, bool inherit, int threadId);

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        [System.Runtime.InteropServices.DllImport("ntdll.dll")]
        private static extern int NtQueryInformationThread(IntPtr thread, int infoClass, out uint value, int length, out int returned);
    }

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

    /// <summary>
    /// A test whose meaning is "an ordinary program" while the engine identifies the process itself: run elevated (GitHub's runner
    /// runs everything as administrator) the engine rightly sees an elevated program instead, so the test is skipped there and runs
    /// on a normal PC.
    /// </summary>
    public sealed class NotElevatedFactAttribute : Xunit.FactAttribute
    {
        public NotElevatedFactAttribute()
        {
            if (Elevation.IsElevated()) Skip = "the engine captures this process itself, and run elevated it is an elevated program";
        }
    }

    public static class Owners
    {
        /// <summary>
        /// Makes the current user the file's owner. An elevated process creates files owned by Administrators, and FABX never moves
        /// a file owned by Administrators; a test about a user's file gives it to the user (a no-op when the test is not elevated).
        /// </summary>
        public static void GiveToCurrentUser(string file)
        {
            var security = File.GetAccessControl(file);
            security.SetOwner(WindowsIdentity.GetCurrent().User!);
            File.SetAccessControl(file, security);
        }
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

    public static class Profiles
    {
        /// <summary>A fake profile folder Users\&lt;name&gt; under the test run's temp folder, with these files in it.</summary>
        public static UserProfile NewProfile(string name, params string[] files)
        {
            var dir = TempFiles.NewDir(Path.Combine("Users", name));
            foreach (var f in files)
            {
                var full = Path.Combine(dir, f);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, "fake");
            }
            return new UserProfile("S-1-5-21-0-0-0-1001", dir);
        }
    }

    public static class Junction
    {
        /// <summary>Creates a directory junction (no administrator rights needed).</summary>
        public static void Create(string link, string target)
        {
            var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var cmd = Process.Start(psi) ?? throw new InvalidOperationException("Could not start cmd");
            var output = cmd.StandardOutput.ReadToEnd() + cmd.StandardError.ReadToEnd();
            cmd.WaitForExit();
            if (cmd.ExitCode != 0 || !Directory.Exists(link)) throw new InvalidOperationException("mklink /J failed: " + output);
        }
    }

    public static class Acl
    {
        /// <summary>Denies the current user writing in this folder until disposed.</summary>
        public static IDisposable DenyWrite(string dir)
        {
            using var identity = WindowsIdentity.GetCurrent();
            var rule = new FileSystemAccessRule(identity.User!, FileSystemRights.Write, AccessControlType.Deny);
            var info = new DirectoryInfo(dir);
            var security = info.GetAccessControl();
            security.AddAccessRule(rule);
            info.SetAccessControl(security);
            return new Undo(() =>
            {
                var s = info.GetAccessControl();
                s.RemoveAccessRuleSpecific(rule);
                info.SetAccessControl(s);
            });
        }

        private sealed class Undo : IDisposable
        {
            private Action? _undo;
            public Undo(Action undo) => _undo = undo;
            public void Dispose() { var undo = _undo; _undo = null; undo?.Invoke(); }
        }
    }

    public static class FileOwner
    {
        /// <summary>
        /// Makes the current user the file's owner. A file made by an elevated process is owned by Administrators, which FileQuarantine
        /// refuses to move; tests of a move set the owner explicitly so they behave the same elevated and not.
        /// </summary>
        public static string SetToCurrentUser(string path)
        {
            var security = new FileSecurity();
            security.SetOwner(WindowsIdentity.GetCurrent().User!);
            new FileInfo(path).SetAccessControl(security);
            return path;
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
            return FileOwner.SetToCurrentUser(path);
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
