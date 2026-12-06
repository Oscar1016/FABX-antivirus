using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using Fabx.Core.Native;

namespace Fabx.Core.Auditing
{
    /// <param name="EventId">4656 (handle requested) or 4663 (object accessed).</param>
    /// <param name="ObjectPath">Full path of the file that was opened.</param>
    /// <param name="Pid">Process that opened it.</param>
    /// <param name="ProcessName">Full image path of that process, as Windows logged it.</param>
    /// <param name="AccessMask">Access that was requested / used.</param>
    /// <param name="LoggedUtc">When Windows logged the event.</param>
    /// <param name="ReceivedUtc">When FABX received it.</param>
    public sealed record FileAccessEvent(
        int EventId,
        string ObjectPath,
        int Pid,
        string ProcessName,
        uint AccessMask,
        DateTime LoggedUtc,
        DateTime ReceivedUtc);

    /// <summary>
    /// Reads file-access audit events (4656/4663) from the Security log as they are written,
    /// reporting only the paths it watches. Needs administrator rights and the File System
    /// audit subcategory enabled for success (see <see cref="AuditPolicy"/>).
    /// </summary>
    /// <remarks>
    /// Measured on Windows 11: Windows logs the event within ~1 ms, but an EventLogWatcher
    /// subscription delivers it ~1 s later. So this polls the log from a bookmark every
    /// <see cref="PollInterval"/> instead; reading from a bookmark seeks, it does not rescan.
    /// </remarks>
    public sealed class FileAccessWatcher : IDisposable
    {
        public static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(15);
        private const string Query = "*[System[(EventID=4656 or EventID=4663)]]";
        private static readonly XNamespace Ns = "http://schemas.microsoft.com/win/2004/08/events/event";

        private volatile HashSet<string> _paths;
        private readonly ManualResetEventSlim _stop = new(false);
        private Thread? _thread;
        private EventBookmark? _bookmark;
        private int _disposed;

        public event Action<FileAccessEvent>? FileAccessed;

        /// <summary>Errors from reading the log or from a subscriber; the watcher keeps running.</summary>
        public event Action<Exception>? Error;

        public FileAccessWatcher(IEnumerable<string> watchedPaths)
        {
            _paths = ToSet(watchedPaths);
        }

        public void Start()
        {
            if (_thread is not null) return;
            if (!Privileges.Enable("SeSecurityPrivilege"))
                throw new UnauthorizedAccessException("SeSecurityPrivilege is required to read the Security log (run as administrator)");
            _bookmark = LatestBookmark(); // only events written from now on
            _thread = new Thread(Loop) { IsBackground = true, Name = "FABX audit reader" };
            _thread.Start();
        }

        public void SetWatchedPaths(IEnumerable<string> paths) => _paths = ToSet(paths);

        /// <summary>Idempotent. The stop signal is never disposed, so a reader thread that outlives the join cannot fault on it.</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
            _stop.Set();
            _thread?.Join(TimeSpan.FromSeconds(2));
        }

        private void Loop()
        {
            while (!_stop.Wait(PollInterval))
            {
                try { ReadNew(); }
                catch (Exception e) when (e is not OutOfMemoryException) { Report(e); } // log cleared or busy: try again next tick
            }
        }

        private void Report(Exception e)
        {
            try { Error?.Invoke(e); } catch (Exception) { /* a faulty error handler must not stop the watcher */ }
        }

        private void ReadNew()
        {
            var query = new EventLogQuery("Security", PathType.LogName, Query);
            using var reader = _bookmark is null ? new EventLogReader(query) : new EventLogReader(query, _bookmark);
            for (var record = reader.ReadEvent(); record is not null; record = reader.ReadEvent())
            {
                using (record)
                {
                    _bookmark = record.Bookmark;
                    var parsed = Parse(record, DateTime.UtcNow);
                    if (parsed is not null && _paths.Contains(Normalize(parsed.ObjectPath)))
                    {
                        try { FileAccessed?.Invoke(parsed); }
                        catch (Exception e) when (e is not OutOfMemoryException) { Report(e); }
                    }
                }
            }
        }

        private static EventBookmark? LatestBookmark()
        {
            var query = new EventLogQuery("Security", PathType.LogName, Query) { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            using var latest = reader.ReadEvent();
            return latest?.Bookmark;
        }

        private static FileAccessEvent? Parse(EventRecord record, DateTime received)
        {
            var data = XDocument.Parse(record.ToXml())
                .Descendants(Ns + "Data")
                .Where(d => d.Attribute("Name") is not null)
                .GroupBy(d => (string)d.Attribute("Name")!)
                .ToDictionary(g => g.Key, g => g.First().Value);

            if (!data.TryGetValue("ObjectType", out var type) || type != "File") return null;
            if (!data.TryGetValue("ObjectName", out var objectName)) return null;

            return new FileAccessEvent(
                record.Id,
                objectName,
                (int)ParseHex(data.TryGetValue("ProcessId", out var pid) ? pid : "0"),
                data.TryGetValue("ProcessName", out var name) ? name : string.Empty,
                (uint)ParseHex(data.TryGetValue("AccessMask", out var mask) ? mask : "0"),
                record.TimeCreated?.ToUniversalTime() ?? received,
                received);
        }

        // Windows logs these values as "0x1a2c".
        private static long ParseHex(string value)
        {
            var text = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value.Substring(2) : value;
            return long.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var n) ? n : 0;
        }

        private static HashSet<string> ToSet(IEnumerable<string> paths) =>
            new(paths.Select(Normalize), StringComparer.OrdinalIgnoreCase);

        private static string Normalize(string path)
        {
            try { return Path.GetFullPath(path).TrimEnd('\\'); }
            catch (ArgumentException) { return path; }
            catch (NotSupportedException) { return path; }
        }
    }
}
