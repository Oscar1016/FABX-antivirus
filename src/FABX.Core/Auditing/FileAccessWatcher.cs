using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Linq;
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
    /// Real-time subscription to the Security log for file-access audit events (4656/4663),
    /// reporting only the paths it watches. Needs administrator rights and the File System
    /// audit subcategory enabled for success (see <see cref="AuditPolicy"/>).
    /// </summary>
    public sealed class FileAccessWatcher : IDisposable
    {
        private const string Query = "*[System[(EventID=4656 or EventID=4663)]]";
        private static readonly XNamespace Ns = "http://schemas.microsoft.com/win/2004/08/events/event";

        private readonly EventLogWatcher _watcher;
        private volatile HashSet<string> _paths;

        public event Action<FileAccessEvent>? FileAccessed;

        public FileAccessWatcher(IEnumerable<string> watchedPaths)
        {
            _paths = ToSet(watchedPaths);
            _watcher = new EventLogWatcher(new EventLogQuery("Security", PathType.LogName, Query));
            _watcher.EventRecordWritten += OnRecord;
        }

        public void Start()
        {
            if (!Privileges.Enable("SeSecurityPrivilege"))
                throw new UnauthorizedAccessException("SeSecurityPrivilege is required to read the Security log (run as administrator)");
            _watcher.Enabled = true;
        }

        public void SetWatchedPaths(IEnumerable<string> paths) => _paths = ToSet(paths);

        public void Dispose()
        {
            _watcher.Enabled = false;
            _watcher.Dispose();
        }

        private void OnRecord(object? sender, EventRecordWrittenEventArgs args)
        {
            var received = DateTime.UtcNow;
            using var record = args.EventRecord;
            if (record is null) return;
            var parsed = Parse(record, received);
            if (parsed is not null && _paths.Contains(Normalize(parsed.ObjectPath)))
                FileAccessed?.Invoke(parsed);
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
