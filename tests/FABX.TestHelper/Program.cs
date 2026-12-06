using System;
using System.Globalization;
using System.IO;
using System.Threading;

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
                case "wait": Thread.Sleep(Timeout.Infinite); return 0;
                default: return Usage();
            }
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

        private static int Usage()
        {
            Console.Error.WriteLine("usage: FABX.TestHelper tick <file> | open <path> <resultFile> | wait");
            return 1;
        }
    }
}
