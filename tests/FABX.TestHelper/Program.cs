using System;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Fabx.Core.Ipc;

namespace Fabx.TestHelper
{
    /// <summary>
    /// Plays "another process" in FABX tests. Never touches real user data: every path it
    /// receives comes from the test, under a temporary folder the test created.
    /// </summary>
    internal static class Program
    {
        private static int Main(string[] args)
        {
            if (args.Length == 0) return Usage();
            switch (args[0])
            {
                case "tick" when args.Length == 2: return Tick(args[1]);
                case "open" when args.Length == 3: return Open(args[1], args[2]);
                case "open-wait" when args.Length == 2: return OpenAndWait(args[1]);
                case "open-as" when args.Length == 3: return OpenAs.Run(args[1], args[2]);
                case "churn" when args.Length == 4: return Churn(args[1], args[2], args[3]);
                case "open-repeat" when args.Length == 5: return OpenRepeat(args[1], args[2], args[3], args[4]);
                case "busy" when args.Length == 2: return Busy(args[1]);
                case "wait": Thread.Sleep(Timeout.Infinite); return 0;
                case "resume" when args.Length == 2: return Resume(args[1]);
                case "connect" when args.Length == 4: return Connect(args[1], args[2], args[3]);
                case "hold" when args.Length == 3: return Hold(args[1], args[2]);
                case "pipe" when args.Length >= 3: return Pipe(args);
                case "single-instance" when args.Length == 1: return SingleInstanceCheck();
                default: return Usage();
            }
        }

        // pipe <expectedServerImage> <op> [id] [--expected <path>]: one request on FABX's pipe, as this program's image
        // (a test copies it as FABX.Tray.exe or FABX.Approve.exe). Prints the response JSON; exit 0 if Ok, 1 if not, 2 on an exception, 3 on a usage error.
        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryW(string path);

        private static int Pipe(string[] args)
        {
            try
            {
                var request = new PipeRequest { Op = args[2] };
                string? loadDll = null;
                for (var i = 3; i < args.Length; i++)
                {
                    if (args[i] == "--expected")
                    {
                        if (i + 1 >= args.Length) return UsageError("--expected needs a path");
                        request.ExpectedPath = args[++i];
                    }
                    else if (args[i] == "--load-dll")
                    {
                        if (i + 1 >= args.Length) return UsageError("--load-dll needs a path");
                        loadDll = args[++i];
                    }
                    else if (args[i].StartsWith("--", StringComparison.Ordinal)) return UsageError("unknown option " + args[i]);
                    else if (request.Id == null) request.Id = args[i];
                    else return UsageError("too many arguments");
                }
                // Tests only: a DLL (a copy of a Windows one, in a temp folder) loaded before connecting, as a profiler would be.
                if (loadDll != null && LoadLibraryW(loadDll) == IntPtr.Zero) return UsageError("cannot load " + loadDll);
                var response = new FabxPipeClient(PipeNames.Main, args[1]).Send(request);
                var bytes = Messages.Serialize(response);
                using (var stdout = Console.OpenStandardOutput()) stdout.Write(bytes, 0, bytes.Length);
                return response.Ok ? 0 : 1;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e.GetType().Name + ": " + e.Message);
                return 2;
            }
        }

        // resume <pid>: wakes a frozen process with NtResumeProcess, as any program of the same user can (a thief's "watchdog" does it).
        // Exit 0 if it was resumed, 1 if not, 3 on a usage error. Tests only ever give it a process they froze themselves.
        private static int Resume(string pid)
        {
            if (!int.TryParse(pid, NumberStyles.None, CultureInfo.InvariantCulture, out var id)) return UsageError("resume needs a PID");
            return Fabx.Core.Freezing.ProcessFreezer.Resume(id) ? 0 : 1;
        }

        // Appends an increasing counter to the file every 10 ms, forever.
        private static int Tick(string file)
        {
            using var stream = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            using var writer = new StreamWriter(stream) { AutoFlush = true };
            for (var n = 0; ; n++)
            {
                writer.WriteLine(n.ToString(CultureInfo.InvariantCulture));
                Thread.Sleep(10);
            }
        }

        // Writes the UTC ticks before opening `path` and after the open succeeded, then reads one byte.
        /// <summary>Opens the file, reads a byte and stays alive: a thief that goes on working after it touched the secret.</summary>
        private static int OpenAndWait(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                stream.ReadByte();
            Thread.Sleep(Timeout.Infinite);
            return 0;
        }

        private delegate void TimerCallback(IntPtr instance, IntPtr context, IntPtr timer);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern IntPtr CreateThreadpoolTimer(TimerCallback callback, IntPtr context, IntPtr environment);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern void SetThreadpoolTimer(IntPtr timer, ref long due, uint periodMs, uint windowMs);
        private static TimerCallback? _callback;   // kept alive while Windows calls it
        private static int _calls;

        // busy <name>: Windows' thread pool always has more to do than threads, so it goes on making new ones; the shared memory with that name
        // says how many jobs have started. What a program with a lot going on looks like when it is frozen. Memory, not a file: Windows ends a
        // write that had begun when the program was frozen, and an emptied file looked like a program that had run.
        private static int Busy(string name)
        {
            using var map = MemoryMappedFile.OpenExisting(name);
            using var count = map.CreateViewAccessor(0, sizeof(int));
            _callback = (_, _, _) =>
            {
                count.Write(0, Interlocked.Increment(ref _calls));
                Thread.Sleep(2000);
            };
            for (var i = 1; i <= 4; i++)
            {
                var due = -1_000_000L * i;
                SetThreadpoolTimer(CreateThreadpoolTimer(_callback, IntPtr.Zero, IntPtr.Zero), ref due, 200, 0);
            }
            Thread.Sleep(Timeout.Infinite);
            return 0;
        }

        // churn <folder> <seconds> <resultFile>: opens and closes the files of a folder the test created, as fast as it can,
        // then writes how many opens it made and how many seconds they took.
        private static int Churn(string folder, string seconds, string resultFile)
        {
            var files = Directory.GetFiles(folder);
            var limit = TimeSpan.FromSeconds(double.Parse(seconds, CultureInfo.InvariantCulture));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            long opens = 0;
            while (clock.Elapsed < limit)
                foreach (var file in files)
                {
                    new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete).Dispose();
                    opens++;
                }
            File.WriteAllLines(resultFile, new[] { opens.ToString(CultureInfo.InvariantCulture), clock.Elapsed.TotalSeconds.ToString(CultureInfo.InvariantCulture) });
            return 0;
        }

        // open-repeat <path> <count> <gapMs> <resultFile>: opens a file the test created again and again, then writes the UTC
        // ticks taken just before each open.
        private static int OpenRepeat(string path, string count, string gapMs, string resultFile)
        {
            var ticks = new string[int.Parse(count, CultureInfo.InvariantCulture)];
            var gap = int.Parse(gapMs, CultureInfo.InvariantCulture);
            for (var i = 0; i < ticks.Length; i++)
            {
                ticks[i] = DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);
                new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete).Dispose();
                Thread.Sleep(gap);
            }
            File.WriteAllLines(resultFile, ticks);
            return 0;
        }

        private static int Open(string path, string resultFile)
        {
            var before = DateTime.UtcNow.Ticks;
            long after;
            int exitCode;
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                after = DateTime.UtcNow.Ticks;
                stream.ReadByte();
                exitCode = 0;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                after = -1;
                exitCode = 2;
            }
            File.WriteAllLines(resultFile, new[]
            {
                before.ToString(CultureInfo.InvariantCulture),
                after.ToString(CultureInfo.InvariantCulture),
            });
            return exitCode;
        }

        // Tries a TCP connection for up to 3 s and writes the SocketError number: 0 connected, 10060 timed out,
        // 10013 refused by the firewall. Tests only ever use 192.0.2.1 (TEST-NET-1, leads nowhere) or 127.0.0.1.
        private static int Connect(string ip, string port, string resultFile)
        {
            int code;
            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                try
                {
                    var pending = socket.BeginConnect(IPAddress.Parse(ip), int.Parse(port, CultureInfo.InvariantCulture), null, null);
                    if (pending.AsyncWaitHandle.WaitOne(3000))
                    {
                        socket.EndConnect(pending);
                        code = 0;
                    }
                    else code = (int)SocketError.TimedOut;
                }
                catch (SocketException e) { code = (int)e.SocketErrorCode; }
            }
            File.WriteAllText(resultFile, code.ToString(CultureInfo.InvariantCulture));
            return 0;
        }

        // Connects to 127.0.0.1:<port>, writes "connected", reads until the connection ends, then writes "closed".
        private static int Hold(string port, string resultFile)
        {
            using var log = new StreamWriter(new FileStream(resultFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { AutoFlush = true };
            using var client = new TcpClient();
            client.Connect(IPAddress.Loopback, int.Parse(port, CultureInfo.InvariantCulture));
            log.WriteLine("connected");
            try
            {
                var buffer = new byte[256];
                var stream = client.GetStream();
                while (stream.Read(buffer, 0, buffer.Length) > 0) { }
            }
            catch (IOException) { }
            log.WriteLine("closed");
            return 0;
        }

        private static int UsageError(string message)
        {
            Console.Error.WriteLine("pipe: " + message);
            return 3;
        }

        // single-instance: plays a second approval helper (needs elevation, like the helper). Prints "acquired" (exit 0) or "busy" (exit 4)
        // and lets go when it ends; exit 2 on an exception.
        private static int SingleInstanceCheck()
        {
            try
            {
                using var single = Fabx.Ui.SingleInstance.Acquire(Fabx.Ui.Texts.For(new CultureInfo("en")));
                Console.WriteLine(single.Acquired ? "acquired" : "busy");
                return single.Acquired ? 0 : 4;
            }
            catch (Exception e)
            {
                Console.WriteLine("error: " + e.Message);
                return 2;
            }
        }

        private static int Usage()
        {
            Console.Error.WriteLine("usage: FABX.TestHelper tick <file> | open <path> <resultFile> | open-as win32|relative|id|link <what> | wait | connect <ip> <port> <resultFile> | hold <port> <resultFile> | resume <pid> | churn <folder> <seconds> <resultFile> | open-repeat <path> <count> <gapMs> <resultFile> | pipe <serverExe> <op> [id] [--expected <path>] | single-instance");
            return 1;
        }
    }
}
