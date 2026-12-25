using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Fabx.Core.Identity;
using Fabx.Core.Watching;
using static Fabx.Core.Engine.EngineText;

namespace Fabx.Core.Engine
{
    /// <summary>
    /// Takes what the watchers report. A program that must stop until it is known is frozen here, on the watcher's thread, and identified and decided on by a
    /// small pool; ordinary starts go to one thread, in order.
    /// </summary>
    internal sealed class EventIntake : EnginePart
    {
        private const int FilePoolSize = 4;
        private readonly DecoyKeeper _decoys;
        private readonly RealFileKeeper _realFiles;
        private readonly ProcessInspector _inspector;
        private readonly HoldRules _holds;
        private readonly Action<SecurityEvent, ProcessSnapshot?, HeldProcess?> _handle;
        private readonly BlockingCollection<QueuedEvent> _fileQueue = new();
        private readonly BlockingCollection<QueuedEvent> _processQueue = new();
        private readonly BlockingCollection<QueuedEvent> _heldQueue = new();
        private readonly List<Thread> _filePool = new();
        private Thread? _worker;
        // Lock order: _heldGate, then _gate. Guards the two fields below and each HeldProcess.Later.
        private readonly object _heldGate = new();
        // Processes with a held open or start queued or being handled: their further opens wait behind it, so one program is
        // pre-frozen once (a suspend count cannot pass 127) and occupies one thread of the pool, however many files it opens.
        private readonly Dictionary<(int Pid, DateTime Start), HeldProcess> _heldProcesses = new();
        private bool _heldStopped;

        public EventIntake(EngineCore core, DecoyKeeper decoys, RealFileKeeper realFiles, ProcessInspector inspector, HoldRules holds, Action<SecurityEvent, ProcessSnapshot?, HeldProcess?> handle) : base(core)
        {
            _decoys = decoys;
            _realFiles = realFiles;
            _inspector = inspector;
            _holds = holds;
            _handle = handle;
        }

        /// <summary>A program started: on the watcher's process thread.</summary>
        internal void OnProcessStarted(ProcessStarted e, string imageFileName)
        {
            // A program with an owner's exe name lets go of that application's files at once. If it must be held (it may be an
            // impostor), it is frozen before they are, and identified on the pool: the engine's thread may be hashing a big one.
            void LetFilesGo() => _realFiles.OnOwnerMaybeStarted(e.Pid, imageFileName);
            if (!string.IsNullOrEmpty(imageFileName) && _realFiles.OwnerSpecs(ExeNameOf(imageFileName)).Count > 0 && e.Pid != OwnPid && _inspector.InScope(e.Pid)
                && ProcessIdentity.Peek(e.Pid) is { } live && live.StartTimeUtc <= e.TimeUtc && _holds.ShouldHoldWhileIdentifying(e, live)
                && QueueHeld(e, live, LetFilesGo))
                return;
            LetFilesGo();
            Enqueue(_processQueue, new QueuedEvent(e, null));
        }

        internal void OnFileOpened(FileOpenEvent e)
        {
            if (_decoys.Planted.TryGetValue(e.Path, out var planted))
            {
                OnHeldOpen(new DecoyOpened(e.Pid, e.ReceivedUtc, e.Path, planted.Spec.Label, planted.Spec));
                return;
            }
            var spec = _realFiles.Guarded.Match(e.Path);
            if (spec is null) return;
            if (_realFiles.IsRealFileHeld(e.Path))
            {
                // Held by its oplock while its application is closed: decided at once, like a decoy, and frozen
                // while it is identified unless it has the name of the file's own application (which must not wait).
                OnHeldOpen(new GuardedFileOpened(e.Pid, e.ReceivedUtc, e.Path, spec, Held: true));
                return;
            }
            OnUnheldOpen(new GuardedFileOpened(e.Pid, e.ReceivedUtc, e.Path, spec));
        }

        /// <summary>
        /// A decoy or a held real file was opened. On the watcher's thread, so only what is quick: the checks that need no
        /// identity, and the freeze. Its oplock hold ends once the pool has handled it (or here, when there is nothing to do).
        /// </summary>
        internal void OnHeldOpen(SecurityEvent e)
        {
            var path = ResourceOf(e)!;
            var queued = false;
            _core.HoldSignals.Opened(path, e.TimeUtc);
            try
            {
                if (e.Pid == OwnPid || !_inspector.InScope(e.Pid)) return;
                ProcessSnapshot? live = null;
                // The real application took over: nobody is frozen, the pool retires the decoy.
                if (e is not DecoyOpened || !_decoys.RealAppTookOver(path))
                {
                    live = ProcessIdentity.Peek(e.Pid);
                    if (live is not null && live.StartTimeUtc <= e.TimeUtc && IsDecidedFrozen(live)) return;
                }
                queued = QueueHeld(e, live);
            }
            finally { if (!queued) _core.HoldSignals.Handled(path, e.TimeUtc); }
        }

        /// <summary>
        /// A guarded file that no oplock holds was opened: its application is open, and the reader goes on reading. On the watcher's thread: one
        /// that may be a thief is frozen here, before it is identified (hashing a padded 1 GB program takes seconds, enough to read the
        /// cookies and send them). The others are identified and decided on by the pool while they run.
        /// </summary>
        private void OnUnheldOpen(GuardedFileOpened e)
        {
            var live = ProcessIdentity.Peek(e.Pid);
            if (live is not null && live.StartTimeUtc <= e.TimeUtc && e.Pid != OwnPid && _inspector.InScope(e.Pid) && !IsDecidedFrozen(live)
                && _holds.ShouldHoldWhileIdentifying(e, live) && QueueHeld(e, live))
                return;
            Enqueue(_fileQueue, new QueuedEvent(e, live));
        }

        private bool IsDecidedFrozen(ProcessSnapshot live)
        {
            lock (_gate) return _known.RankOf((live.Pid, live.StartTimeUtc)) >= FreezeRank;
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
                if (same && !held && _holds.ShouldHoldWhileIdentifying(e, live!) && _act.Freeze(live!.Pid, live.StartTimeUtc)) process.Hold();
                try { frozen?.Invoke(); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { _core.OnError(ex); }   // still queued: never left frozen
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

        private void Enqueue(BlockingCollection<QueuedEvent> queue, QueuedEvent item)
        {
            if (_core.Stop.IsCancellationRequested) return;
            try { queue.Add(item); }
            catch (InvalidOperationException) { /* stopping */ }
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

        private void Work()
        {
            while (!_core.Stop.IsCancellationRequested)
            {
                try
                {
                    var item = _processQueue.Take(_core.Stop.Token);
                    _handle(item.Event, item.Snapshot, null);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) when (ex is not OutOfMemoryException) { _core.OnError(ex); }
            }
        }

        private void WorkFiles()
        {
            // TakeFromAny tries the queues in order: held opens before the other guarded files.
            var queues = new[] { _heldQueue, _fileQueue };
            while (!_core.Stop.IsCancellationRequested)
            {
                try
                {
                    BlockingCollection<QueuedEvent>.TakeFromAny(queues, out var item, _core.Stop.Token);
                    if (item.Held is null) _handle(item.Event, item.Snapshot, null);
                    else HandleHeld(item);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) when (ex is not OutOfMemoryException) { _core.OnError(ex); }
            }
        }

        /// <summary>One process's held opens, in the order they came.</summary>
        private void HandleHeld(QueuedEvent item)
        {
            var process = item.Held!;
            while (true)
            {
                try { _handle(item.Event, item.Snapshot, process); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { _core.OnError(ex); }
                finally
                {
                    // A start holds no file, and neither does an open of a file that was not held.
                    if (item.Event is not GuardedFileOpened { Held: false } && ResourceOf(item.Event) is { } path) _core.HoldSignals.Handled(path, item.Event.TimeUtc);
                }
                lock (_heldGate)
                {
                    if (_core.Stop.IsCancellationRequested) return;   // StopFilePool sees to what is left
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
                if (_known.IsFrozen(process.Key)) return;
            _act.Resume(process.Key.Pid);
        }

        /// <summary>Waits (a bounded time) for the pool, then thaws the programs still waiting to be identified.</summary>
        internal void StopFilePool()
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

        internal void Start()
        {
            _worker = new Thread(Work) { IsBackground = true, Name = "FABX engine" };
            _worker.Start();
            StartFilePool();
        }

        internal void StopAll()
        {
            _worker?.Join(TimeSpan.FromSeconds(2));
            StopFilePool();
        }
    }

    /// <summary>A process with held opens to handle, and FABX's pre-freeze of it until a decision takes it over.</summary>
    internal sealed class HeldProcess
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

    /// <param name="Held">A held open: its reader, and the further opens of that process waiting behind this one.</param>
    internal sealed record QueuedEvent(SecurityEvent Event, ProcessSnapshot? Snapshot, HeldProcess? Held = null);
}
