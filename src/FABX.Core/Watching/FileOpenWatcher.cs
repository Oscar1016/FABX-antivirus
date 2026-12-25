using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Kernel;
using Microsoft.Diagnostics.Tracing.Session;

using Fabx.Core.Localization;

namespace Fabx.Core.Watching
{
    /// <param name="Pid">The process that opened the file.</param>
    /// <param name="Path">The watched path, as passed to <see cref="FileOpenWatcher.SetWatched"/> (full form).</param>
    /// <param name="ReceivedUtc">When FABX received the event.</param>
    public sealed record FileOpenEvent(int Pid, string Path, DateTime ReceivedUtc);

    /// <summary>
    /// Private real-time ETW session with the kernel's file-create events: reports which process opened
    /// one of the watched files, about 35 ms after the open (docs/viabilidad.md). Needs administrator
    /// rights. FABX's own opens (its oplock guards) are dropped.
    /// </summary>
    public sealed class FileOpenWatcher : IDisposable
    {
        public const string DefaultSessionName = "FABX-FileOpen";
        private static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(20);
        private static readonly int OwnPid = Process.GetCurrentProcess().Id;

        private readonly string _sessionName;
        private readonly object _gate = new();
        private volatile WatchedPaths _watched = new();
        private TraceEventSession? _session;
        private Thread? _thread;
        private Timer? _flusher;
        private volatile bool _alive;

        /// <param name="sessionName">ETW session name. Tests use their own, so they never take over the service's session.</param>
        public FileOpenWatcher(string sessionName = DefaultSessionName)
        {
            _sessionName = sessionName;
        }

        public string SessionName => _sessionName;

        /// <summary>True from <see cref="Start"/> until the session stops (stopped from outside, error) or <see cref="Dispose"/>.</summary>
        public bool IsAlive => _alive;

        /// <summary>Events ETW dropped since <see cref="Start"/> because they were not read in time; 0 when not running.</summary>
        internal int EventsLost
        {
            get { lock (_gate) return _session?.EventsLost ?? 0; }
        }

        public event Action<FileOpenEvent>? FileOpened;

        /// <summary>The session ended without <see cref="Dispose"/> (stopped from outside, error): this watcher hears nothing more.</summary>
        public event Action? Stopped;

        /// <summary>Errors from the session or from a subscriber; the watcher keeps running when it can.</summary>
        public event Action<Exception>? Error;

        /// <summary>
        /// Replaces the set of watched files, and of folders whose files (directly inside, including files
        /// created later) are all reported. Paths that are not valid are skipped. Thread-safe.
        /// </summary>
        public void SetWatched(IEnumerable<string> paths, IEnumerable<string>? folders = null)
        {
            var watched = new WatchedPaths();
            foreach (var path in paths)
            {
                var full = TryFullPath(path);
                if (full is not null) watched.Files[full] = full;
            }
            foreach (var folder in folders ?? Array.Empty<string>())
            {
                var full = TryFullPath(folder)?.TrimEnd('\\');
                if (full is null) continue;
                watched.Folders.Add(full);
                watched.FolderLengths.Add(full.Length);
            }
            _watched = watched;
        }

        internal bool IsWatched(string path) => Lookup(path) is not null;

        public void Start()
        {
            lock (_gate)
            {
                if (_session is not null) return;
                if (TraceEventSession.IsElevated() != true)
                    throw new UnauthorizedAccessException("Watching file opens needs administrator rights");

                // Creating a session with the same name replaces an orphan left by a crashed run.
                var session = new TraceEventSession(_sessionName) { StopOnDispose = true };
                try
                {
                    // The kernel provider must be enabled before touching session.Source.
                    session.EnableKernelProvider(KernelTraceEventParser.Keywords.FileIOInit);
                    session.Source.Kernel.FileIOCreate += OnCreate;
                }
                catch
                {
                    session.Dispose();
                    throw;
                }
                _session = session;
                _thread = new Thread(() => Pump(session)) { IsBackground = true, Name = "FABX ETW file watcher" };
                _alive = true;
                _thread.Start();
                _flusher = new Timer(_ => Flush(), null, FlushInterval, FlushInterval);
            }
        }

        /// <summary>Idempotent.</summary>
        public void Dispose()
        {
            Timer? flusher; TraceEventSession? session; Thread? thread;
            lock (_gate)
            {
                flusher = _flusher; session = _session; thread = _thread;
                _flusher = null; _session = null; _thread = null;
                _alive = false;
            }
            flusher?.Dispose();
            try { session?.Dispose(); } catch (Exception e) when (e is not OutOfMemoryException) { Report(e); }
            thread?.Join(TimeSpan.FromSeconds(2));
        }

        private void Pump(TraceEventSession session)
        {
            try
            {
                session.Source.Process();
                // Process() returns when the session stops: fine on Dispose, a problem otherwise.
                bool stopping;
                lock (_gate) stopping = !ReferenceEquals(_session, session);
                if (!stopping) Report(Reasons.Attach(new InvalidOperationException(Reasons.EtwStopped.With(_sessionName).Es), Reasons.EtwStopped.With(_sessionName)));
            }
            catch (Exception e) when (e is not OutOfMemoryException) { Report(e); }
            finally { Ended(session); }
        }

        private void Ended(TraceEventSession session)
        {
            _alive = false;
            lock (_gate) if (!ReferenceEquals(_session, session)) return;   // disposed: on purpose
            try { Stopped?.Invoke(); } catch (Exception) { /* a faulty handler must not crash the thread */ }
        }

        private void OnCreate(FileIOCreateTraceData data)
        {
            try
            {
                if (data.ProcessID == OwnPid) return;
                var watched = Lookup(data.FileName);
                if (watched is null) return;
                FileOpened?.Invoke(new FileOpenEvent(data.ProcessID, watched, DateTime.UtcNow));
            }
            catch (Exception e) when (e is not OutOfMemoryException) { Report(e); }
        }

        /// <summary>
        /// The watched path that <paramref name="path"/> names, or null. Runs for every file any program of the PC opens, so what is not
        /// watched (nearly everything) has to leave quickly: no path is expanded unless it has something to expand.
        /// </summary>
        /// <remarks>
        /// Windows reports the path as the program wrote it, with the drive already resolved. Symbolic links, junctions, "subst" drives,
        /// opens by file number and names relative to a folder arrive as the plain path too, and making a hard link opens the file by its
        /// own path (all measured: FileOpenWatcherTests). What is left are 8.3 short names and the stream names of NTFS.
        /// </remarks>
        internal string? Lookup(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            var watched = _watched;
            if (watched.Files.TryGetValue(path, out var hit)) return hit;
            var full = WithoutStreamNames(path);
            if (full is null) return null;
            if (NeedsExpanding(full)) full = TryFullPath(full);
            if (full is null) return null;
            if (!ReferenceEquals(full, path) && watched.Files.TryGetValue(full, out hit)) return hit;
            var end = full.LastIndexOf('\\');
            if (end < 0 || !watched.FolderLengths.Contains(end)) return null;
            return watched.Folders.Contains(full.Substring(0, end)) ? full : null;
        }

        /// <summary>
        /// NTFS accepts the stream in a path: "file::$DATA" is the file's contents, and "folder::$INDEX_ALLOCATION\file" or
        /// "folder:$I30:$INDEX_ALLOCATION\file" is the file in that folder. Gives the plain path; null for another stream of a file
        /// ("file:Zone.Identifier"), which is not its contents.
        /// </summary>
        private static string? WithoutStreamNames(string path)
        {
            const int afterDrive = 2;   // "C:"
            if (path.Length <= afterDrive || path.IndexOf(':', afterDrive) < 0) return path;
            var parts = path.Split('\\');
            for (var i = 1; i < parts.Length; i++)
            {
                var colon = parts[i].IndexOf(':');
                if (colon < 0) continue;
                // The last name may be a file: only its unnamed stream ("::") is its contents. The others can only be folders.
                var isLast = i == parts.Length - 1;
                if (isLast && string.CompareOrdinal(parts[i], colon, "::", 0, 2) != 0) return null;
                parts[i] = parts[i].Substring(0, colon);
            }
            return string.Join("\\", parts);
        }

        /// <summary>A short name ("PROGRA~1"), "." or ".." or a separator Windows would have tidied. A name that starts with a dot is expanded too: harmless.</summary>
        private static bool NeedsExpanding(string path) =>
            path.IndexOf('~') >= 0 || path.IndexOf('/') >= 0
            || path.IndexOf("\\.", StringComparison.Ordinal) >= 0 || path.IndexOf("\\\\", StringComparison.Ordinal) >= 0;

        private void Flush()
        {
            TraceEventSession? session;
            lock (_gate) session = _session;
            // A stopped session (logman stop, another instance, shutdown) throws COMException from ControlTrace.
            try { session?.Flush(); }
            catch (Exception e) when (e is not OutOfMemoryException) { Report(e); }
        }

        private void Report(Exception e)
        {
            try { Error?.Invoke(e); } catch (Exception) { /* a faulty error handler must not crash the watcher */ }
        }

        /// <summary>What is watched, replaced as a whole.</summary>
        private sealed class WatchedPaths
        {
            public readonly Dictionary<string, string> Files = new(StringComparer.OrdinalIgnoreCase);
            public readonly HashSet<string> Folders = new(StringComparer.OrdinalIgnoreCase);
            /// <summary>So that the folder of an unwatched file is not even cut out of its path.</summary>
            public readonly HashSet<int> FolderLengths = new();
        }

        private static string? TryFullPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            try { return System.IO.Path.GetFullPath(path); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException) { return null; }
        }
    }
}
