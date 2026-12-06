using System;
using System.Threading;
using Fabx.Core.Identity;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace Fabx.Core.Processes
{
    /// <param name="Pid">The new process.</param>
    /// <param name="ParentPid">The process that created it.</param>
    /// <param name="ImageFileName">Image path as the kernel reports it (may be an NT device path like \Device\HarddiskVolume3\...).</param>
    /// <param name="StartedUtc">When the process was created.</param>
    /// <param name="ReceivedUtc">When FABX received the event.</param>
    public sealed record ProcessStartEvent(int Pid, int ParentPid, string ImageFileName, DateTime StartedUtc, DateTime ReceivedUtc);

    /// <summary>
    /// Real-time ETW session on Microsoft-Windows-Kernel-Process that reports every new process.
    /// Needs administrator rights. The session's buffers are flushed every few milliseconds so
    /// events arrive quickly even when few processes start.
    /// </summary>
    public sealed class ProcessStartWatcher : IDisposable
    {
        public const string SessionName = "FABX-ProcessStart";
        private const string Provider = "Microsoft-Windows-Kernel-Process";
        private const ulong ProcessKeyword = 0x10; // WINEVENT_KEYWORD_PROCESS
        private const int ProcessStartEventId = 1;
        private static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(20);

        private TraceEventSession? _session;
        private Thread? _thread;
        private Timer? _flusher;

        public event Action<ProcessStartEvent>? ProcessStarted;

        public void Start()
        {
            if (_session is not null) return;
            if (TraceEventSession.IsElevated() != true)
                throw new UnauthorizedAccessException("Watching new processes needs administrator rights");

            // Creating a session with the same name replaces an orphan left by a crashed run.
            _session = new TraceEventSession(SessionName) { StopOnDispose = true };
            _session.Source.Dynamic.All += OnEvent;
            _session.EnableProvider(Provider, TraceEventLevel.Informational, ProcessKeyword);

            _thread = new Thread(() => _session.Source.Process()) { IsBackground = true, Name = "FABX ETW process watcher" };
            _thread.Start();
            _flusher = new Timer(_ => Flush(), null, FlushInterval, FlushInterval);
        }

        public void Dispose()
        {
            _flusher?.Dispose();
            _flusher = null;
            _session?.Dispose();
            _session = null;
            _thread?.Join(TimeSpan.FromSeconds(2));
            _thread = null;
        }

        private void Flush()
        {
            try { _session?.Flush(); }
            catch (InvalidOperationException) { } // includes ObjectDisposedException during shutdown
        }

        private void OnEvent(TraceEvent data)
        {
            if ((int)data.ID != ProcessStartEventId || data.ProviderName != Provider) return;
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
    }
}
