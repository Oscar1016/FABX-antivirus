using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Fabx.Core.Native;
using Fabx.Core.Rules;

namespace Fabx.Core.Analysis
{
    public enum ReadOutcome
    {
        Read,
        /// <summary>The file is gone.</summary>
        Missing,
        /// <summary>No access, or it is in use.</summary>
        NotReadable,
        /// <summary>It is not the file that was running any more.</summary>
        Changed,
        /// <summary>An interpreter (python.exe...) whose script is not known.</summary>
        UnknownScript,
    }

    /// <summary>What a look at a program's file says about it.</summary>
    /// <param name="Traits">What it may be able to do, the most telling first.</param>
    /// <param name="Hidden">Most of it is packed or encrypted: what it does cannot be seen.</param>
    /// <param name="PaddingBytes">Bytes that say nothing, all the same one after another.</param>
    /// <param name="FromSite">The site it was downloaded from, as the browser wrote it down.</param>
    public sealed record ProgramReport(ReadOutcome Outcome, IReadOnlyList<Trait> Traits, bool Hidden = false, long PaddingBytes = 0, string? FromSite = null)
    {
        internal static ProgramReport Failed(ReadOutcome outcome, string? site = null) => new(outcome, Array.Empty<Trait>(), FromSite: site);
    }

    /// <summary>
    /// Reads the file of a frozen program, without running it, to tell the user what it is made for: the words in it (<see cref="TraitList"/>),
    /// the scripts inside a Python program, whether it is packed or padded, and where it came from. Everything stays on this PC. The file is a
    /// stranger's: nothing in it is trusted, every size is checked, and what is shown is never text of its own.
    /// </summary>
    public sealed class ProgramReader
    {
        private const int Block = 64 * 1024;
        // A thief can be padded to 1 GB: its beginning and its end say it all.
        internal const long MaxWhole = 128L * 1024 * 1024;
        private const long MaxStart = 96L * 1024 * 1024;
        private const long MaxEnd = MaxWhole - MaxStart;
        private const int MaxScript = 16 * 1024 * 1024;
        private const int MaxScripts = 64;
        private const double PackedEntropy = 7.2;   // bits per byte; ordinary code is around 6, packed or encrypted data almost 8

        private static readonly string[] Interpreters =
        {
            "python.exe", "pythonw.exe", "py.exe", "node.exe", "powershell.exe", "pwsh.exe", "wscript.exe", "cscript.exe", "mshta.exe", "cmd.exe",
            "java.exe", "javaw.exe", "AutoIt3.exe", "AutoIt3_x64.exe",
        };
        private static readonly string[] ScriptTypes = { ".py", ".pyw", ".js", ".mjs", ".cjs", ".ps1", ".vbs", ".jse", ".wsf", ".hta", ".bat", ".cmd", ".jar", ".au3", ".a3x" };

        private readonly TraitList _list;

        public ProgramReader(TraitList list) => _list = list;

        /// <summary>Never throws. It can take a few seconds: never on the thread of a window.</summary>
        /// <param name="sha256">Of the program that was frozen: a file that is another one by now says nothing about it. Empty: not known.</param>
        /// <param name="commandLine">How it was started; an interpreter's script is in it.</param>
        public ProgramReport Read(string imagePath, string sha256, string? commandLine, CancellationToken cancel = default)
        {
            try
            {
                var finder = new WordFinder(_list.Traits.SelectMany(t => t.Words));
                if (Interpreters.Contains(Path.GetFileName(imagePath), StringComparer.OrdinalIgnoreCase))
                    return ReadScript(finder, commandLine, cancel);
                return ReadFile(finder, imagePath, sha256, cancel);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return ProgramReport.Failed(ReadOutcome.Missing); }
            catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException) { return ProgramReport.Failed(ReadOutcome.NotReadable); }
        }

        private ProgramReport Report(WordFinder finder, bool hidden = false, long padding = 0, string? site = null) =>
            new(ReadOutcome.Read, _list.Traits.Where(t => t.IsIn(finder.Has)).ToList(), hidden, padding, site);

        // ---- interpreters: the danger is the script ----

        private ProgramReport ReadScript(WordFinder finder, string? commandLine, CancellationToken cancel)
        {
            if (string.IsNullOrWhiteSpace(commandLine)) return ProgramReport.Failed(ReadOutcome.UnknownScript);
            FeedText(finder, commandLine!);   // "powershell -Command ..." carries it whole
            var arguments = ProcessRules.SplitCommandLine(commandLine!).Skip(1).ToList();
            var known = false;
            foreach (var argument in arguments)
            {
                if (Decoded(argument) is { } hiddenCommand)   // -EncodedCommand
                {
                    FeedText(finder, hiddenCommand);
                    known = true;
                }
                if (!IsScriptPath(argument)) continue;
                using var file = Open(argument);
                Feed(finder, file, Math.Min(file.Length, MaxScript), cancel);
                known = true;
                break;   // the rest are the script's own arguments
            }
            known |= arguments.Any(a => a.IndexOf(' ') > 0 && a.Length > 40);   // a whole command written in the line
            return known ? Report(finder) : ProgramReport.Failed(ReadOutcome.UnknownScript);
        }

        private static bool IsScriptPath(string argument)
        {
            try { return Path.IsPathRooted(argument) && ScriptTypes.Contains(Path.GetExtension(argument), StringComparer.OrdinalIgnoreCase) && File.Exists(argument); }
            catch (ArgumentException) { return false; }
        }

        private static string? Decoded(string argument)
        {
            if (argument.Length < 40 || argument.Length % 4 != 0) return null;
            try { return Encoding.Unicode.GetString(Convert.FromBase64String(argument)); }
            catch (FormatException) { return null; }
        }

        private static void FeedText(WordFinder finder, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            finder.Restart();
            finder.Feed(bytes, bytes.Length);
        }

        // ---- programs ----

        private static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, Block, FileOptions.SequentialScan);

        private ProgramReport ReadFile(WordFinder finder, string path, string sha256, CancellationToken cancel)
        {
            var site = SiteOf(path);
            using var file = Open(path);
            var whole = file.Length <= MaxWhole;
            using var hash = whole && sha256.Length > 0 ? SHA256.Create() : null;
            var look = Feed(finder, file, whole ? file.Length : MaxStart, cancel, hash);
            if (hash is not null)
            {
                hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                if (!string.Equals(BitConverter.ToString(hash.Hash).Replace("-", ""), sha256, StringComparison.OrdinalIgnoreCase))
                    return ProgramReport.Failed(ReadOutcome.Changed, site);
            }
            if (!whole)
            {
                file.Position = file.Length - MaxEnd;
                look = look.Plus(Feed(finder, file, MaxEnd, cancel));
                look = look with { Same = look.Same + FillingBetween(file, MaxStart, file.Length - MaxEnd) };
            }
            // A Python program is packed as a whole; its scripts can be read.
            var scripts = FeedPythonScripts(finder, file, cancel);
            var hidden = scripts == 0 && look.Said > 0 && look.Packed * 10 > look.Said * 7;
            return Report(finder, hidden, look.Same, site);
        }

        /// <param name="Said">Blocks that say something.</param>
        /// <param name="Packed">Those of them that look packed or encrypted.</param>
        /// <param name="Same">Bytes in blocks where every byte is the same.</param>
        private sealed record Look(int Said, int Packed, long Same)
        {
            public Look Plus(Look other) => new(Said + other.Said, Packed + other.Packed, Same + other.Same);
        }

        private static Look Feed(WordFinder finder, Stream from, long most, CancellationToken cancel, HashAlgorithm? hash = null)
        {
            var buffer = new byte[Block];
            int said = 0, packed = 0;
            long same = 0;
            finder.Restart();
            while (most > 0)
            {
                cancel.ThrowIfCancellationRequested();
                var read = 0;
                while (read < buffer.Length && read < most)
                {
                    var got = from.Read(buffer, read, (int)Math.Min(buffer.Length - read, most - read));
                    if (got <= 0) break;
                    read += got;
                }
                if (read == 0) break;
                most -= read;
                hash?.TransformBlock(buffer, 0, read, null, 0);
                if (IsFilling(buffer, read)) { same += read; finder.Restart(); continue; }
                said++;
                if (read > 4096 && Entropy(buffer, read) > PackedEntropy) packed++;
                finder.Feed(buffer, read);
            }
            return new Look(said, packed, same);
        }

        /// <summary>How much of what is not read is filling, from a few pieces of it.</summary>
        private static long FillingBetween(FileStream file, long from, long to)
        {
            const int pieces = 64;
            var piece = new byte[Block];
            var filling = 0;
            for (var i = 0; i < pieces; i++)
                if (ReadAt(file, from + (to - from) / pieces * i, piece) && IsFilling(piece, piece.Length)) filling++;
            return (to - from) / pieces * filling;
        }

        private static bool IsFilling(byte[] bytes, int count)
        {
            for (var i = 1; i < count; i++) if (bytes[i] != bytes[0]) return false;
            return count == Block;
        }

        private static double Entropy(byte[] bytes, int count)
        {
            var times = new int[256];
            for (var i = 0; i < count; i++) times[bytes[i]]++;
            return -times.Where(n => n > 0).Sum(n => (double)n / count * Math.Log((double)n / count, 2));
        }

        // ---- PyInstaller: a program with Python and the scripts packed at its end ----

        private static readonly byte[] PythonMark = { 0x4D, 0x45, 0x49, 0x0C, 0x0B, 0x0A, 0x0B, 0x0E };
        private const int CookieBytes = 88;

        /// <returns>How many scripts were read.</returns>
        private static int FeedPythonScripts(WordFinder finder, FileStream file, CancellationToken cancel)
        {
            var tail = new byte[(int)Math.Min(file.Length, 64 * 1024)];
            var tailAt = file.Length - tail.Length;
            if (!ReadAt(file, tailAt, tail)) return 0;
            var mark = LastIndexOf(tail, PythonMark);
            if (mark < 0 || mark + CookieBytes > tail.Length) return 0;
            long packageBytes = BigEndian(tail, mark + 8), listAt = BigEndian(tail, mark + 12);
            var listBytes = BigEndian(tail, mark + 16);
            var start = tailAt + mark + CookieBytes - packageBytes;
            if (start < 0 || listAt < 0 || listBytes is <= 0 or > 8 * 1024 * 1024) return 0;
            var list = new byte[listBytes];
            if (!ReadAt(file, start + listAt, list)) return 0;

            var read = 0;
            for (var at = 0; at + 18 <= list.Length && read < MaxScripts;)
            {
                var entryBytes = BigEndian(list, at);
                if (entryBytes < 18 || at + entryBytes > list.Length) break;
                long offset = BigEndian(list, at + 4);
                var packedBytes = BigEndian(list, at + 8);
                var name = Encoding.UTF8.GetString(list, at + 18, entryBytes - 18).TrimEnd('\0');
                // 's': a script of the program. PyInstaller's own ("pyi...") say nothing.
                if (list[at + 17] == (byte)'s' && !name.StartsWith("pyi", StringComparison.Ordinal) && offset >= 0 && packedBytes is > 0 and <= MaxScript)
                {
                    cancel.ThrowIfCancellationRequested();
                    var script = new byte[packedBytes];
                    if (ReadAt(file, start + offset, script) && FeedScript(finder, script, packed: list[at + 16] != 0, cancel)) read++;
                }
                at += entryBytes;
            }
            return read;
        }

        private static bool FeedScript(WordFinder finder, byte[] script, bool packed, CancellationToken cancel)
        {
            if (!packed) { finder.Restart(); finder.Feed(script, script.Length); return true; }
            if (script.Length < 3) return false;
            try
            {
                using var inflated = new DeflateStream(new MemoryStream(script, 2, script.Length - 2), CompressionMode.Decompress);   // after zlib's two bytes
                return Feed(finder, inflated, MaxScript, cancel).Said > 0;
            }
            catch (InvalidDataException) { return false; }
        }

        private static bool ReadAt(FileStream file, long at, byte[] into)
        {
            if (at < 0 || at + into.Length > file.Length) return false;
            file.Position = at;
            for (var read = 0; read < into.Length;)
            {
                var got = file.Read(into, read, into.Length - read);
                if (got <= 0) return false;
                read += got;
            }
            return true;
        }

        private static int BigEndian(byte[] b, int at) => (b[at] << 24) | (b[at + 1] << 16) | (b[at + 2] << 8) | b[at + 3];

        private static int LastIndexOf(byte[] bytes, byte[] what)
        {
            for (var at = bytes.Length - what.Length; at >= 0; at--)
            {
                var i = 0;
                while (i < what.Length && bytes[at + i] == what[i]) i++;
                if (i == what.Length) return at;
            }
            return -1;
        }

        // ---- where it came from ----

        /// <summary>The site in the mark that browsers leave on what they download (Zone.Identifier); null when there is none.</summary>
        internal static string? SiteOf(string path)
        {
            using var handle = NativeMethods.CreateFile(path + ":Zone.Identifier", NativeMethods.GENERIC_READ, NativeMethods.FILE_SHARE_ALL, IntPtr.Zero, NativeMethods.OPEN_EXISTING, 0, IntPtr.Zero);
            if (handle.IsInvalid) return null;
            using var stream = new FileStream(handle, FileAccess.Read);
            var bytes = new byte[8192];
            var read = stream.Read(bytes, 0, bytes.Length);
            return SiteIn(Encoding.UTF8.GetString(bytes, 0, read));
        }

        internal static string? SiteIn(string mark)
        {
            foreach (var key in new[] { "HostUrl=", "ReferrerUrl=" })
                foreach (var line in mark.Split('\n'))
                    if (line.StartsWith(key, StringComparison.OrdinalIgnoreCase)
                        && Uri.TryCreate(line.Substring(key.Length).Trim(), UriKind.Absolute, out var address)
                        && (address.Scheme == Uri.UriSchemeHttp || address.Scheme == Uri.UriSchemeHttps)
                        && address.IdnHost is { Length: > 0 and <= 100 } site) return site;
            return null;
        }
    }
}
