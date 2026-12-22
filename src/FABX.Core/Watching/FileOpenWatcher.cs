using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Kernel;
using Microsoft.Diagnostics.Tracing.Session;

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
        private volatile Dictionary<string, string> _watched = new(StringComparer.OrdinalIgnoreCase);
        private volatile HashSet<string> _folders = new(StringComparer.OrdinalIgnoreCase);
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

        /// <summary>Errors from the session or from a subscriber; the watcher keeps running when it can.</summary>
        public event Action<Exception>? Error;

        /// <summary>
        /// Replaces the set of watched files, and of folders whose files (directly inside, including files
        /// created later) are all reported. Paths that are not valid are skipped. Thread-safe.
        /// </summary>
        public void SetWatched(IEnumerable<string> paths, IEnumerable<string>? folders = null)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in paths)
            {
                var full = TryFullPath(path);
                if (full is not null) map[full] = full;
            }
            var folderSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var folder in folders ?? Array.Empty<string>())
            {
                var full = TryFullPath(folder);
                if (full is not null) folderSet.Add(full.TrimEnd('\\'));
            }
            _watched = map;
            _folders = folderSet;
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
                if (!stopping) Report(new InvalidOperationException($"La sesión ETW {_sessionName} se detuvo."));
            }
            catch (Exception e) when (e is not OutOfMemoryException) { Report(e); }
            finally { _alive = false; }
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

        private string? Lookup(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            var watched = _watched;
            if (watched.TryGetValue(path, out var hit)) return hit;   // fast path: the kernel already gives a full path
            var full = TryFullPath(path);
            if (full is null) return null;
            if (watched.TryGetValue(full, out hit)) return hit;
            var folders = _folders;
            if (folders.Count == 0) return null;
            var folder = System.IO.Path.GetDirectoryName(full);
            return folder is not null && folders.Contains(folder) ? full : null;
        }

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

        private static string? TryFullPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            try { return System.IO.Path.GetFullPath(path); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException) { return null; }
        }
    }
}
