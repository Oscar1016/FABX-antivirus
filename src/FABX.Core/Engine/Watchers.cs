using System;
using System.Linq;
using Fabx.Core.Localization;
using Fabx.Core.Watching;
using Fabx.Core.Processes;

namespace Fabx.Core.Engine
{
    /// <summary>
    /// The two ETW watchers (program starts and file opens): started, told what to watch, and replaced when their session stops.
    /// </summary>
    internal sealed class Watchers : EnginePart
    {
        private readonly DecoyKeeper _decoys;
        private readonly RealFileKeeper _realFiles;
        private readonly ProcessInspector _inspector;
        private readonly EventIntake _intake;
        private volatile ProcessStartWatcher? _processes;
        private volatile FileOpenWatcher? _files;
        private readonly LostEvents _lost = new();

        public Watchers(EngineCore core, DecoyKeeper decoys, RealFileKeeper realFiles, ProcessInspector inspector, EventIntake intake) : base(core)
        {
            _decoys = decoys;
            _realFiles = realFiles;
            _inspector = inspector;
            _intake = intake;
            FileEventsLost = () => _files?.EventsLost ?? 0;
        }

        /// <summary>The session of one of them ended on its own: FABX is deaf to it until <see cref="RestartDeadWatchers"/>.</summary>
        internal event Action? Stopped;

        /// <summary>How many notices of opened files Windows has dropped in the session of now.</summary>
        internal Func<int> FileEventsLost { get; set; }

        /// <summary>
        /// A dropped notice may have been the one of a secret. It is only written down: a busy PC is by far the usual reason, and nobody can
        /// say which file it was.
        /// </summary>
        internal void TellLostEvents()
        {
            int total;
            try { total = FileEventsLost(); }
            catch (Exception e) when (e is not OutOfMemoryException) { return; }   // the session has just stopped: it is replaced
            if (_lost.Take(total, DateTime.UtcNow) is > 0 and var lost)
                SafeAlert(new EngineAlert(Verdict.LogOnly, Reasons.FileEventsLost.With(lost), null, null, DateTime.UtcNow));
        }

        private static ReasonText ProcessWatcherName => Reasons.ProcessWatcher.With();
        private static ReasonText FileWatcherName => Reasons.FileWatcher.With();

        /// <summary>A watcher whose ETW session stopped (or never started) is replaced by a new one with the same session.</summary>
        internal void RestartDeadWatchers()
        {
            if (_processes is { IsAlive: false } deadProcesses)
            {
                // The old one first: disposing it stops the session by name, which would be the new one's.
                deadProcesses.Dispose();
                var fresh = NewProcessWatcher();
                if (TryStart(fresh.Start, ProcessWatcherName))
                    SafeAlert(new EngineAlert(Verdict.LogOnly, Reasons.WatcherRestarted.With(ProcessWatcherName), null, null, DateTime.UtcNow));
                _processes = fresh;
            }
            if (_files is { IsAlive: false } deadFiles)
            {
                deadFiles.Dispose();
                var fresh = NewFileWatcher();
                var ok = TryStart(fresh.Start, FileWatcherName);
                _files = fresh;
                if (ok)
                {
                    lock (_gate) _core.FilesStarted = true;
                    _decoys.GuardDecoys();
                    SafeAlert(new EngineAlert(Verdict.LogOnly, Reasons.WatcherRestarted.With(FileWatcherName), null, null, DateTime.UtcNow));
                }
            }
        }

        private bool TryStart(Action start, ReasonText what)
        {
            try
            {
                start();
                return true;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                SafeAlert(new EngineAlert(Verdict.AlertOnly, Reasons.WatcherNotStarted.With(what, Reasons.ArgOf(e)), null, null, DateTime.UtcNow));
                return false;
            }
        }

        /// <summary>Each on its own: if one cannot start (ETW session limit...), the other still protects.</summary>
        /// <returns>Whether any started.</returns>
        internal bool Start()
        {
            var processes = _processes = NewProcessWatcher();
            var files = _files = NewFileWatcher();
            var processesStarted = TryStart(processes.Start, ProcessWatcherName);
            var filesStarted = TryStart(files.Start, FileWatcherName);
            // Without the file watcher nobody would identify the reader, so the oplocks would only delay it.
            lock (_gate) _core.FilesStarted = filesStarted;
            return processesStarted || filesStarted;
        }

        private ProcessStartWatcher NewProcessWatcher()
        {
            var watcher = new ProcessStartWatcher(_options.ProcessSessionName);
            watcher.ProcessStarted += e =>
            {
                _core.Tree.Started(e.Pid, e.ParentPid, e.StartedUtc);
                _intake.OnProcessStarted(new ProcessStarted(e.Pid, e.ReceivedUtc, e.ParentPid), e.ImageFileName);
            };
            watcher.ProcessStopped += e =>
            {
                _core.Tree.Stopped(e.Pid);
                _inspector.Forget(e.Pid);
                _realFiles.OnOwnerMaybeStopped(e.Pid);
            };
            watcher.Error += _core.OnError;
            watcher.Stopped += () => Stopped?.Invoke();
            return watcher;
        }

        private FileOpenWatcher NewFileWatcher()
        {
            var watcher = new FileOpenWatcher(_options.FileSessionName);
            watcher.SetWatched(_decoys.Planted.Keys.Concat(_realFiles.Guarded.Paths), _realFiles.Guarded.Folders);
            watcher.FileOpened += _intake.OnFileOpened;
            watcher.Error += _core.OnError;
            watcher.Stopped += () => Stopped?.Invoke();
            return watcher;
        }

        /// <summary>The decoys or the guarded files are others now.</summary>
        internal void WatchAgain() => _files?.SetWatched(_decoys.Planted.Keys.Concat(_realFiles.Guarded.Paths), _realFiles.Guarded.Folders);

        internal void Dispose()
        {
            _files?.Dispose();
            _processes?.Dispose();
        }
    }
}
