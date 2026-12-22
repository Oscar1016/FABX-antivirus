using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace Fabx.Core.Engine
{
    /// <summary>
    /// What FABX saw and did, one JSON object per line in &lt;directory&gt;\history.jsonl. Past 5 MB the
    /// file becomes history.1.jsonl (and that one history.2.jsonl): at most three files are kept.
    /// Thread-safe.
    /// </summary>
    public sealed class History
    {
        public const long DefaultMaxFileBytes = 5_000_000;
        private const int KeptFiles = 3;
        private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        private static readonly DataContractJsonSerializer Serializer = new DataContractJsonSerializer(typeof(HistoryEntry),
            new DataContractJsonSerializerSettings { DateTimeFormat = new DateTimeFormat("o") { DateTimeStyles = DateTimeStyles.RoundtripKind } });

        private readonly string _directory;
        private readonly long _maxFileBytes;
        private readonly object _gate = new();

        public History(string directory, long maxFileBytes = DefaultMaxFileBytes)
        {
            _directory = directory;
            _maxFileBytes = maxFileBytes;
        }

        private string FilePath(int index) => Path.Combine(_directory, index == 0 ? "history.jsonl" : $"history.{index}.jsonl");

        /// <summary>Throws only if the disk fails.</summary>
        public void Append(EngineAlert a)
        {
            var bytes = Utf8.GetBytes(ToJson(a) + "\n");
            lock (_gate)
            {
                Directory.CreateDirectory(_directory);
                var current = new FileInfo(FilePath(0));
                if (current.Exists && current.Length + bytes.Length > _maxFileBytes) Rotate();
                using var stream = new FileStream(FilePath(0), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
                // A crash can leave the last line without its end: the new entry must not be glued to it.
                if (stream.Length > 0)
                {
                    stream.Position = stream.Length - 1;
                    if (stream.ReadByte() != '\n') stream.WriteByte((byte)'\n');
                }
                stream.Seek(0, SeekOrigin.End);
                stream.Write(bytes, 0, bytes.Length);
            }
        }

        /// <summary>The last <paramref name="n"/> lines, oldest first (reaching into older files if needed).</summary>
        public IReadOnlyList<string> ReadLast(int n)
        {
            lock (_gate)
            {
                var lines = new List<string>();
                for (var i = 0; i < KeptFiles && lines.Count < n; i++)
                    lines.InsertRange(0, ReadLines(FilePath(i)));
                return lines.Skip(Math.Max(0, lines.Count - n)).ToList();
            }
        }

        /// <summary>
        /// The last <paramref name="n"/> entries that can be read, oldest first. A line that is not a history entry (cut by a
        /// crash, edited by hand) is skipped and does not count. The newest file is read first; an older one only when more
        /// entries are needed. Each file is read backwards from its end in chunks of <see cref="ChunkBytes"/>, each chunk under the
        /// lock, only as far as the entries need; the lines are parsed outside it.
        /// </summary>
        public IReadOnlyList<HistoryEntry> ReadLastEntries(int n)
        {
            var entries = new List<HistoryEntry>();
            for (var file = 0; file < KeptFiles && entries.Count < n; file++)
                foreach (var line in LinesBackwards(FilePath(file)))
                {
                    if (ParseEntry(line) is { } entry) entries.Add(entry);
                    if (entries.Count >= n) break;
                }
            entries.Reverse();
            return entries;
        }

        private const int ChunkBytes = 64 * 1024;

        /// <summary>
        /// The lines of the file, last first, read from the end in chunks. The file stays open between chunks (a rotation moves it, it
        /// does not break the read); what is appended meanwhile is simply not seen.
        /// </summary>
        private IEnumerable<string> LinesBackwards(string path)
        {
            FileStream? stream;
            lock (_gate)
                stream = File.Exists(path) ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete) : null;
            if (stream == null) yield break;
            using (stream)
            {
                var position = stream.Length;
                var carry = Array.Empty<byte>();   // the start of a line whose beginning is in an earlier chunk
                while (position > 0)
                {
                    var size = (int)Math.Min(ChunkBytes, position);
                    position -= size;
                    var buffer = new byte[size + carry.Length];
                    lock (_gate)
                    {
                        stream.Position = position;
                        var read = 0;
                        while (read < size)
                        {
                            var got = stream.Read(buffer, read, size - read);
                            if (got <= 0) break;
                            read += got;
                        }
                        if (read < size) yield break;   // the file shrank under us
                    }
                    Array.Copy(carry, 0, buffer, size, carry.Length);
                    var end = buffer.Length;
                    for (var i = buffer.Length - 1; i >= 0; i--)
                    {
                        if (buffer[i] != (byte)'\n') continue;
                        if (end > i + 1) yield return Utf8.GetString(buffer, i + 1, end - i - 1);
                        end = i;
                    }
                    carry = new byte[end];
                    Array.Copy(buffer, carry, end);
                }
                if (carry.Length > 0) yield return Utf8.GetString(carry);
            }
        }

        private static HistoryEntry? ParseEntry(string line)
        {
            try
            {
                using var stream = new MemoryStream(Utf8.GetBytes(line));
                var entry = Serializer.ReadObject(stream) as HistoryEntry;
                return entry is null || entry.TimeUtc == default || string.IsNullOrEmpty(entry.Verdict) ? null : entry;
            }
            catch (Exception e) when (e is not OutOfMemoryException) { return null; }
        }

        private void Rotate()
        {
            var oldest = FilePath(KeptFiles - 1);
            if (File.Exists(oldest)) File.Delete(oldest);
            for (var i = KeptFiles - 2; i >= 0; i--)
                if (File.Exists(FilePath(i))) File.Move(FilePath(i), FilePath(i + 1));
        }

        private static IEnumerable<string> ReadLines(string path)
        {
            if (!File.Exists(path)) return Array.Empty<string>();
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Utf8);
            return reader.ReadToEnd().Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
        }

        private static string ToJson(EngineAlert a)
        {
            var line = new HistoryEntry
            {
                TimeUtc = a.TimeUtc,
                Verdict = a.Verdict.ToString(),
                Reason = a.Reason,
                Pid = a.Who?.Pid,
                ImagePath = a.Who?.ImagePath,
                Sha256 = a.Who?.Sha256,
                Signature = a.Who?.Signature.State.ToString(),
                Signer = a.Who?.Signature.Signer,
                Resource = a.Resource,
            };
            using var stream = new MemoryStream();
            Serializer.WriteObject(stream, line);
            return Utf8.GetString(stream.ToArray());
        }
    }

    /// <summary>One line of the history, as written by <see cref="History.Append"/>.</summary>
    [DataContract]
    public sealed class HistoryEntry
    {
        [DataMember(Name = "timeUtc", Order = 0)] public DateTime TimeUtc { get => _TimeUtc; set => _TimeUtc = UtcTime.Of(value); } private DateTime _TimeUtc = UtcTime.Min;
        [DataMember(Name = "verdict", Order = 1)] public string Verdict { get; set; } = "";
        [DataMember(Name = "reason", Order = 2)] public string Reason { get; set; } = "";
        [DataMember(Name = "pid", Order = 3, EmitDefaultValue = false)] public int? Pid { get; set; }
        [DataMember(Name = "imagePath", Order = 4, EmitDefaultValue = false)] public string? ImagePath { get; set; }
        [DataMember(Name = "sha256", Order = 5, EmitDefaultValue = false)] public string? Sha256 { get; set; }
        [DataMember(Name = "signature", Order = 6, EmitDefaultValue = false)] public string? Signature { get; set; }
        [DataMember(Name = "signer", Order = 7, EmitDefaultValue = false)] public string? Signer { get; set; }
        [DataMember(Name = "resource", Order = 8, EmitDefaultValue = false)] public string? Resource { get; set; }
    }
}
