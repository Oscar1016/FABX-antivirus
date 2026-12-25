using System;
using System.Threading;
using Fabx.Core.Identity;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

using Fabx.Core.Localization;

namespace Fabx.Core.Processes
{
    /// <param name="Pid">The new process.</param>
    /// <param name="ParentPid">The process that created it.</param>
    /// <param name="ImageFileName">Image path as the kernel reports it (may be an NT device path like \Device\HarddiskVolume3\...).</param>
    /// <param name="StartedUtc">When the process was created.</param>
    /// <param name="ReceivedUtc">When FABX received the event.</param>
    public sealed record ProcessStartEvent(int Pid, int ParentPid, string ImageFileName, DateTime StartedUtc, DateTime ReceivedUtc);

    /// <param name="Pid">The process that ended.</param>
    /// <param name="ReceivedUtc">When FABX received the event.</param>
    public sealed record ProcessStopEvent(int Pid, DateTime ReceivedUtc);

    /// <summary>
    /// Real-time ETW session on Microsoft-Windows-Kernel-Process that reports every process that starts or ends.
    /// Needs administrator rights. The session's buffers are flushed every few milliseconds so
    /// events arrive quickly even when few processes start.
    /// </summary>
    public sealed class ProcessStartWatcher : IDisposable
    {
        public const string DefaultSessionName = "FABX-ProcessStart";
        private const string Provider = "Microsoft-Windows-Kernel-Process";
        private const ulong ProcessKeyword = 0x10; // WINEVENT_KEYWORD_PROCESS
        private const int ProcessStartEventId = 1;
        private const int ProcessStopEventId = 2;
        private static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(20);

        private readonly string _sessionName;
        private readonly object _gate = new();
        private TraceEventSession? _session;
        private Thread? _thread;
        private Timer? _flusher;
        private volatile bool _alive;

        /// <param name="sessionName">ETW session name. Tests use their own, so they never take over the service's session.</param>
        public ProcessStartWatcher(string sessionName = DefaultSessionName)
        {
            _sessionName = sessionName;
        }

        public string SessionName => _sessionName;

        /// <summary>True from <see cref="Start"/> until the session stops (stopped from outside, error) or <see cref="Dispose"/>.</summary>
        public bool IsAlive => _alive;

        public event Action<ProcessStartEvent>? ProcessStarted;

        public event Action<ProcessStopEvent>? ProcessStopped;

        /// <summary>The session ended without <see cref="Dispose"/> (stopped from outside, error): this watcher hears nothing more.</summary>
        public event Action? Stopped;

        /// <summary>Errors from the session or from a subscriber; the watcher keeps running when it can.</summary>
        public event Action<Exception>? Error;

        public void Start()
        {
            if (_session is not null) return;
            if (TraceEventSession.IsElevated() != true)
                throw new UnauthorizedAccessException("Watching new processes needs administrator rights");

            // Creating a session with the same name replaces an orphan left by a crashed run.
            _session = new TraceEventSession(_sessionName) { StopOnDispose = true };
            _session.Source.Dynamic.All += OnEvent;
            _session.EnableProvider(Provider, TraceEventLevel.Informational, ProcessKeyword);

            // Read the session into a local: Dispose may clear the field before the thread runs, and an
            // exception on this thread would end the whole service.
            var session = _session;
            _thread = new Thread(() =>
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
            })
            { IsBackground = true, Name = "FABX ETW process watcher" };
            _alive = true;
            _thread.Start();
            _flusher = new Timer(_ => Flush(), null, FlushInterval, FlushInterval);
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
            try { Error?.Invoke(e); } catch (Exception) { /* a faulty error handler must not crash the timer */ }
        }

        private void Ended(TraceEventSession session)
        {
            _alive = false;
            lock (_gate) if (!ReferenceEquals(_session, session)) return;   // disposed: on purpose
            try { Stopped?.Invoke(); } catch (Exception) { /* a faulty handler must not crash the thread */ }
        }

        private void OnEvent(TraceEvent data)
        {
            if (data.ProviderName != Provider) return;
            var id = (int)data.ID;
            if (id != ProcessStartEventId && id != ProcessStopEventId) return;
            try
            {
                if (id == ProcessStopEventId)
                {
                    ProcessStopped?.Invoke(new ProcessStopEvent(Convert.ToInt32(data.PayloadByName("ProcessID")), DateTime.UtcNow));
                    return;
                }
                var received = DateTime.UtcNow;
                var pid = Convert.ToInt32(data.PayloadByName("ProcessID"));
                var image = data.PayloadStringByName("ImageName");
                if (string.IsNullOrEmpty(image)) image = ProcessIdentity.ImagePathOf(pid) ?? string.Empty;
                ProcessStarted?.Invoke(new ProcessStartEvent(
                    pid,
                    Convert.ToInt32(data.PayloadByName("ParentProcessID")),
                    image,
                    data.TimeStamp.ToUniversalTime(),
                    received));
            }
            catch (Exception e) when (e is not OutOfMemoryException) { Report(e); }
        }
    }
}
