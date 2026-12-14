using System;
using System.Diagnostics;
using System.Threading;
using Fabx.Core.Engine;
using Fabx.Core.Ipc;

namespace Fabx.Ui
{
    /// <summary>Why the tray has no status (<see cref="StatusLoop.Reason"/>): the texts differ, so a fix can be found.</summary>
    public enum OfflineReason
    {
        /// <summary>Nobody answers (the service is stopped or starting).</summary>
        NotRunning,
        /// <summary>The service answered but does not accept this program: it was not installed in an admin-only folder.</summary>
        NotRecognized,
        /// <summary>Another program holds FABX's channel: nothing was sent to it.</summary>
        ChannelTaken,
    }

    /// <summary>
    /// The tray's connection to the service: a thread that long-polls <c>status</c> and hands every status to <c>onStatus</c>
    /// (null once per outage). Failures back off 2, 4, 8... s up to 30 s; an untrusted server counts as an outage and is logged once.
    /// <c>onStatus</c> runs on the loop's thread: the owner marshals it to the UI thread.
    /// </summary>
    public sealed class StatusLoop
    {
        public static readonly TimeSpan FirstBackoff = TimeSpan.FromSeconds(2);
        public static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(30);
        /// <summary>Waited when the service answers at once with the version already seen (its long-poll cap): never a tight loop.</summary>
        public static readonly TimeSpan SameVersionPause = TimeSpan.FromSeconds(2);
        public const string TooManyConnections = "demasiadas conexiones";

        private volatile OfflineReason _reason = OfflineReason.NotRunning;

        /// <summary>Why the status is missing, set before each <c>onStatus(null)</c>; meaningful while offline.</summary>
        public OfflineReason Reason => _reason;

        private readonly Func<PipeRequest, PipeResponse> _send;
        private readonly Action<EngineStatus?> _onStatus;
        private readonly Func<TimeSpan, bool> _sleep;
        private readonly Action<string> _log;
        private readonly ManualResetEventSlim _stop = new(false);
        private Thread? _thread;

        /// <param name="sleep">Waits for the time; true when the loop was stopped meanwhile (tests replace it).</param>
        /// <param name="log">Where the untrusted-server note goes (default: <see cref="Trace"/>).</param>
        public StatusLoop(Func<PipeRequest, PipeResponse> send, Action<EngineStatus?> onStatus, Func<TimeSpan, bool>? sleep = null, Action<string>? log = null)
        {
            _send = send;
            _onStatus = onStatus;
            _sleep = sleep ?? (span => _stop.Wait(span));
            _log = log ?? (message => Trace.WriteLine(message));
        }

        public bool IsStopped => _stop.IsSet;

        public void Start()
        {
            if (_thread != null) throw new InvalidOperationException("ya está en marcha");
            _thread = new Thread(Run) { IsBackground = true, Name = "FABX status loop" };
            _thread.Start();
        }

        /// <summary>Ends the loop at once; a request in flight may finish in the background and its answer is dropped.</summary>
        public void Stop() => _stop.Set();

        private void Run()
        {
            long lastVersion = -1;
            var failures = 0;
            OfflineReason? reported = null;   // what the last "offline" told: a new cause is told again
            var loggedUntrusted = false;
            while (!_stop.IsSet)
            {
                PipeResponse? response = null;
                Exception? failure = null;
                try { response = _send(new PipeRequest { Op = Ops.Status, AfterVersion = lastVersion }); }
                catch (Exception e) { failure = e; }
                if (_stop.IsSet) return;

                if (failure == null && response != null && response.Ok && response.Status != null)
                {
                    failures = 0;
                    reported = null;
                    loggedUntrusted = false;
                    var sameVersion = lastVersion >= 0 && response.Status.Version == lastVersion;
                    lastVersion = response.Status.Version;
                    Deliver(response.Status);
                    if (sameVersion && _sleep(SameVersionPause)) return;
                    continue;
                }

                // A new service starts its versions again, so the next question must not wait for a number it will never reach.
                lastVersion = -1;
                var busy = failure == null && response != null && !response.Ok && response.Error == TooManyConnections;
                var reason = failure is UntrustedServerException ? OfflineReason.ChannelTaken
                    : failure == null && response != null && !response.Ok && response.Error == Ops.NotRecognizedError ? OfflineReason.NotRecognized
                    : OfflineReason.NotRunning;
                if (!busy && reported != reason)
                {
                    reported = reason;
                    _reason = reason;
                    Deliver(null);
                }
                if (failure is UntrustedServerException && !loggedUntrusted)
                {
                    loggedUntrusted = true;
                    _log("FABX tray: " + failure.Message);
                }
                var delay = Backoff(++failures);
                if (_sleep(delay)) return;
            }
        }

        /// <summary>2, 4, 8, 16, then 30 s.</summary>
        public static TimeSpan Backoff(int failures)
        {
            var seconds = FirstBackoff.TotalSeconds * Math.Pow(2, Math.Min(failures, 10) - 1);
            return TimeSpan.FromSeconds(Math.Min(seconds, MaxBackoff.TotalSeconds));
        }

        private void Deliver(EngineStatus? status)
        {
            try { _onStatus(status); }
            catch (Exception e) { _log("FABX tray: " + e.Message); }
        }
    }
}
