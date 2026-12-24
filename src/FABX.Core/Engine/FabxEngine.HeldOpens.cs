using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Fabx.Core.Identity;
using Fabx.Core.Watching;

namespace Fabx.Core.Engine
{
    // Opens held by an oplock, and opens and starts whose program must stop until it is known: frozen on the watcher's thread, identified and decided on a small pool.
    public sealed partial class FabxEngine
    {
        private const int FilePoolSize = 4;
        private readonly BlockingCollection<QueuedEvent> _heldQueue = new();
        private readonly List<Thread> _filePool = new();
        // Lock order: _heldGate, then _gate. Guards the two fields below and each HeldProcess.Later.
        private readonly object _heldGate = new();
        // Processes with a held open or start queued or being handled: their further opens wait behind it, so one program is
        // pre-frozen once (a suspend count cannot pass 127) and occupies one thread of the pool, however many files it opens.
        private readonly Dictionary<(int Pid, DateTime Start), HeldProcess> _heldProcesses = new();
        private bool _heldStopped;

        /// <summary>Tests only: how a live process is identified (hashed and its signature checked).</summary>
        internal Func<int, DateTime, ProcessIdentity?> Capture { get; set; } = (pid, eventTimeUtc) => ProcessIdentity.Capture(pid, notStartedAfterUtc: eventTimeUtc);

        /// <summary>Tests only: hold the guarded files as <see cref="Start"/> would, without the watchers.</summary>
        internal void GuardRealFilesWithoutStart()
        {
            _guarded = ResolveGuarded(_config, _options.Profiles, _decoys.Keys);
            lock (_gate) _filesStarted = true;
            UpdateRealGuards();
        }

        internal bool IsRealFileHeld(string path) => _realGuards?.IsGuarded(path) == true;

        /// <summary>A program started: on the watcher's process thread.</summary>
        internal void OnProcessStarted(ProcessStarted e, string imageFileName)
        {
            // A program with an owner's exe name lets go of that application's files at once. If it must be held (it may be an
            // impostor), it is frozen before they are, and identified on the pool: the engine's thread may be hashing a big one.
            void LetFilesGo() => OnOwnerMaybeStarted(e.Pid, imageFileName);
            if (!string.IsNullOrEmpty(imageFileName) && OwnerSpecs(ExeNameOf(imageFileName)).Count > 0 && e.Pid != OwnPid && InScope(e.Pid)
                && ProcessIdentity.Peek(e.Pid) is { } live && live.StartTimeUtc <= e.TimeUtc && ShouldHoldWhileIdentifying(e, live)
                && QueueHeld(e, live, LetFilesGo))
                return;
            LetFilesGo();
            Enqueue(_processQueue, new QueuedEvent(e, null));
        }

        internal void StartFilePool()
        {
            for (var i = 1; i <= FilePoolSize; i++)
            {
                var thread = new Thread(WorkFiles) { IsBackground = true, Name = "FABX held files " + i };
                _filePool.Add(thread);
                thread.Start();
            }
        }

        /// <summary>
        /// A decoy or a held real file was opened. On the watcher's thread, so only what is quick: the checks that need no
        /// identity, and the freeze. Its oplock hold ends once the pool has handled it (or here, when there is nothing to do).
        /// </summary>
        internal void OnHeldOpen(SecurityEvent e)
        {
            var path = ResourceOf(e)!;
            var queued = false;
            _holdSignals.Opened(path, e.TimeUtc);
            try
            {
                if (e.Pid == OwnPid || !InScope(e.Pid)) return;
                ProcessSnapshot? live = null;
                // The real application took over: nobody is frozen, the pool retires the decoy.
                if (e is not DecoyOpened || !RealAppTookOver(path))
                {
                    live = ProcessIdentity.Peek(e.Pid);
                    if (live is not null && live.StartTimeUtc <= e.TimeUtc && IsDecidedFrozen(live)) return;
                }
                queued = QueueHeld(e, live);
            }
            finally { if (!queued) _holdSignals.Handled(path, e.TimeUtc); }
        }

        /// <summary>
        /// A guarded file that no oplock holds was opened: its application is open, and the reader goes on reading. On the watcher's thread: one
        /// that may be a thief is frozen here, before it is identified (hashing a padded 1 GB program takes seconds, enough to read the
        /// cookies and send them). The others are identified and decided on by the pool while they run.
        /// </summary>
        private void OnUnheldOpen(GuardedFileOpened e)
        {
            var live = ProcessIdentity.Peek(e.Pid);
            if (live is not null && live.StartTimeUtc <= e.TimeUtc && e.Pid != OwnPid && InScope(e.Pid) && !IsDecidedFrozen(live)
                && ShouldHoldWhileIdentifying(e, live) && QueueHeld(e, live))
                return;
            Enqueue(_fileQueue, new QueuedEvent(e, live));
        }

        private bool IsDecidedFrozen(ProcessSnapshot live)
        {
            lock (_gate) return _acted.TryGetValue((live.Pid, live.StartTimeUtc), out var done) && done >= FreezeRank;
        }

        /// <param name="frozen">Run once the process is frozen and before any pool thread can decide on it.</param>
        private bool QueueHeld(SecurityEvent e, ProcessSnapshot? live, Action? frozen = null)
        {
            var same = live is not null && live.StartTimeUtc <= e.TimeUtc;
            lock (_heldGate)
            {
                if (_heldStopped) return false;
                HeldProcess? process = null;
                var waiting = same && _heldProcesses.TryGetValue((live!.Pid, live.StartTimeUtc), out process);
                process ??= new HeldProcess(e.Pid, live?.StartTimeUtc ?? default);
                // Opens: once per process. A start lets files go, so it is held even if an earlier pre-freeze was already used up.
                var held = e is ProcessStarted ? process.IsHeld : process.WasHeld;
                if (same && !held && ShouldHoldWhileIdentifying(e, live!) && SafeFreeze(live!.Pid, live.StartTimeUtc)) process.Hold();
                try { frozen?.Invoke(); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { OnWatcherError(ex); }   // still queued: never left frozen
                var item = new QueuedEvent(e, live, process);
                if (waiting) process.Later.Enqueue(item);
                else
                {
                    if (same) _heldProcesses[process.Key] = process;
                    _heldQueue.Add(item);
                }
                return true;
            }
        }

        private void WorkFiles()
        {
            // TakeFromAny tries the queues in order: held opens before the other guarded files.
            var queues = new[] { _heldQueue, _fileQueue };
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    BlockingCollection<QueuedEvent>.TakeFromAny(queues, out var item, _stop.Token);
                    if (item.Held is null) Handle(item.Event, null, item.Snapshot);
                    else HandleHeld(item);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) when (ex is not OutOfMemoryException) { OnWatcherError(ex); }
            }
        }

        /// <summary>One process's held opens, in the order they came.</summary>
        private void HandleHeld(QueuedEvent item)
        {
            var process = item.Held!;
            while (true)
            {
                try { Handle(item.Event, null, item.Snapshot, process); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { OnWatcherError(ex); }
                finally
                {
                    // A start holds no file, and neither does an open of a file that was not held.
                    if (item.Event is not GuardedFileOpened { Held: false } && ResourceOf(item.Event) is { } path) _holdSignals.Handled(path, item.Event.TimeUtc);
                }
                lock (_heldGate)
                {
                    if (_stop.IsCancellationRequested) return;   // StopFilePool sees to what is left
                    if (process.Later.Count > 0)
                    {
                        item = process.Later.Dequeue();
                        continue;
                    }
                    if (_heldProcesses.TryGetValue(process.Key, out var current) && current == process) _heldProcesses.Remove(process.Key);
                    UndoPreFreeze(process);   // nothing was decided: it failed, or there was nothing left to identify
                    return;
                }
            }
        }

        /// <summary>Lets a pre-frozen process go, unless a decision froze it. Does nothing if the pre-freeze was already used.</summary>
        private void UndoPreFreeze(HeldProcess process)
        {
            if (!process.Take()) return;
            lock (_gate)
                if (_frozen.Contains(process.Key)) return;
            SafeResume(process.Key.Pid);
        }

        /// <summary>Waits (a bounded time) for the pool, then thaws the programs still waiting to be identified.</summary>
        private void StopFilePool()
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
            foreach (var thread in _filePool)
            {
                var left = deadline - DateTime.UtcNow;
                thread.Join(left > TimeSpan.Zero ? left : TimeSpan.Zero);
            }
            List<HeldProcess> waiting;
            lock (_heldGate)
            {
                _heldStopped = true;
                waiting = _heldProcesses.Values.ToList();
                _heldProcesses.Clear();
            }
            foreach (var process in waiting) UndoPreFreeze(process);
        }

        /// <summary>A process with held opens to handle, and FABX's pre-freeze of it until a decision takes it over.</summary>
        private sealed class HeldProcess
        {
            private int _held;

            public HeldProcess(int pid, DateTime start) => Key = (pid, start);

            public (int Pid, DateTime Start) Key { get; }
            public Queue<QueuedEvent> Later { get; } = new();   // under _heldGate
            public bool WasHeld { get; private set; }
            public bool IsHeld => Volatile.Read(ref _held) == 1;

            public void Hold()
            {
                WasHeld = true;
                Interlocked.Exchange(ref _held, 1);
            }

            /// <summary>True once per <see cref="Hold"/>: whoever takes it is the one to keep or undo the suspension.</summary>
            public bool Take() => Interlocked.Exchange(ref _held, 0) == 1;
        }
    }
}
