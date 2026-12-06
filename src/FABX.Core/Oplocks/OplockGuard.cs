using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using static Fabx.Core.Native.NativeMethods;

namespace Fabx.Core.Oplocks
{
    public enum OplockGuardState
    {
        /// <summary>Not armed yet.</summary>
        Idle,
        /// <summary>Holding the oplock: the next reader will be held.</summary>
        Armed,
        /// <summary>A reader is being held while the decision runs.</summary>
        Holding,
        /// <summary>Temporarily cannot hold the oplock (another handle is open); retrying with backoff.</summary>
        Retrying,
        /// <summary>The file no longer exists. Not retrying.</summary>
        Gone,
        /// <summary>The volume does not support oplocks, or Windows refused for good. Not retrying.</summary>
        Unsupported,
        Disposed,
    }

    /// <summary>
    /// Holds an exclusive (read-handle-write caching) oplock on a decoy file. When another process
    /// opens the file to read its data, Windows breaks the oplock and makes that open wait until
    /// we let go. The guard calls <c>onBreak</c> in that window, waits for it at most
    /// <c>holdTimeout</c>, then always releases (closes its handle) and re-arms — so a reader is
    /// never held longer than the timeout, whatever <c>onBreak</c> does.
    /// </summary>
    /// <remarks>
    /// Memory safety: each request's NativeOverlapped and pinned buffers belong to an
    /// <see cref="Attempt"/> and are freed only when Windows has completed that request (in the
    /// completion callback), or immediately when the request failed synchronously (no completion
    /// is queued then). Closing the handle is how a pending request is ended.
    /// Arming opens with FILE_FLAG_OPEN_REQUIRING_OPLOCK, so it never blocks on (or breaks)
    /// another process's oplock.
    /// </remarks>
    public sealed class OplockGuard : IDisposable
    {
        public static readonly TimeSpan MaxHoldTimeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan FirstRetry = TimeSpan.FromMilliseconds(100);
        private static readonly TimeSpan MaxRetry = TimeSpan.FromSeconds(2);
        // How long Arm() waits for the arming thread before returning (it keeps trying in the background).
        private static readonly TimeSpan RequestLimit = TimeSpan.FromSeconds(1);

        private readonly string _path;
        private readonly TimeSpan _holdTimeout;
        private readonly Func<string, CancellationToken, Task> _onBreak;
        private readonly object _gate = new();
        private readonly Timer _retryTimer;

        private Attempt? _current;
        private TimeSpan _nextRetry = FirstRetry;
        private volatile OplockGuardState _state = OplockGuardState.Idle;
        private bool _disposed;
        private bool _arming;

        public OplockGuard(string path, TimeSpan holdTimeout, Func<string, CancellationToken, Task> onBreak)
        {
            if (holdTimeout <= TimeSpan.Zero || holdTimeout > MaxHoldTimeout)
                throw new ArgumentOutOfRangeException(nameof(holdTimeout), holdTimeout, "Must be greater than zero and at most 30 s");
            _path = path ?? throw new ArgumentNullException(nameof(path));
            _holdTimeout = holdTimeout;
            _onBreak = onBreak ?? throw new ArgumentNullException(nameof(onBreak));
            _retryTimer = new Timer(_ => Arm(), null, Timeout.Infinite, Timeout.Infinite);
        }

        public OplockGuardState State => _state;

        public bool IsArmed => _state == OplockGuardState.Armed;

        /// <summary>
        /// Opens the file and requests the oplock, on a dedicated thread, and waits for the result at most
        /// ~1 s: requesting the oplock can wait for another holder to acknowledge a break, and Windows offers
        /// no way to cancel that wait, so it must never happen on a caller's (or a shared pool) thread.
        /// If the file is gone the state becomes <see cref="OplockGuardState.Gone"/>; if another handle is
        /// open it retries with backoff.
        /// </summary>
        public void Arm()
        {
            lock (_gate)
            {
                if (_disposed || _current is not null || _arming) return;
                _arming = true;
            }
            var attempt = Task.Factory.StartNew(ArmCore, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            if (!attempt.Wait(RequestLimit))
            {
                lock (_gate)
                {
                    if (!_disposed && _current is not null && _state != OplockGuardState.Armed) _state = OplockGuardState.Retrying;
                }
            }
        }

        private void ArmCore()
        {
            try
            {
                // With OPEN_REQUIRING_OPLOCK the open fails fast instead of breaking someone else's oplock.
                var handle = CreateFile(_path, GENERIC_READ, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING,
                    FILE_FLAG_OVERLAPPED | FILE_FLAG_OPEN_REQUIRING_OPLOCK, IntPtr.Zero);
                if (handle.IsInvalid)
                {
                    var openError = Marshal.GetLastWin32Error();
                    handle.Dispose();
                    lock (_gate) { if (!_disposed) ClassifyAndMaybeRetry(openError); }
                    return;
                }

                Attempt attempt;
                lock (_gate)
                {
                    if (_disposed || _current is not null) { handle.Dispose(); return; }
                    // Installed before the request is issued, so a completion that arrives at once finds it.
                    attempt = _current = new Attempt(this, handle);
                }

                var error = attempt.Request(); // may wait on another holder; never under the lock

                lock (_gate)
                {
                    if (error is null)
                    {
                        if (ReferenceEquals(_current, attempt) && !_disposed && _state != OplockGuardState.Holding)
                        {
                            _nextRetry = FirstRetry;
                            _state = OplockGuardState.Armed;
                        }
                        return;
                    }
                    if (ReferenceEquals(_current, attempt)) _current = null;
                    attempt.FreeAfterSynchronousFailure();
                    if (!_disposed) ClassifyAndMaybeRetry(error.Value);
                }
            }
            catch (Exception)
            {
                lock (_gate) { if (!_disposed) ClassifyAndMaybeRetry(0); }
            }
            finally
            {
                lock (_gate) _arming = false;
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _state = OplockGuardState.Disposed;
                _retryTimer.Dispose();
                // Closing the handle completes a pending request; its callback frees the overlapped.
                _current?.CloseHandle();
            }
        }

        // Caller holds _gate.
        private void ClassifyAndMaybeRetry(int error)
        {
            switch (error)
            {
                case ERROR_FILE_NOT_FOUND:
                case ERROR_PATH_NOT_FOUND:
                    _state = OplockGuardState.Gone;
                    return;
                case ERROR_NOT_SUPPORTED:
                case ERROR_INVALID_PARAMETER:
                    _state = OplockGuardState.Unsupported;
                    return;
                default:
                    // Sharing violation, delete pending (access denied), oplock not granted / cannot break:
                    // someone else has the file open right now. Try again later.
                    _state = OplockGuardState.Retrying;
                    _retryTimer.Change(_nextRetry, Timeout.InfiniteTimeSpan);
                    _nextRetry = TimeSpan.FromTicks(Math.Min(MaxRetry.Ticks, _nextRetry.Ticks * 2));
                    return;
            }
        }

        private void OnCompleted(Attempt attempt, uint errorCode)
        {
            bool isBreak;
            lock (_gate)
            {
                isBreak = ReferenceEquals(attempt, _current) && !_disposed && errorCode != ERROR_OPERATION_ABORTED;
                if (!isBreak)
                {
                    // Cancelled, disposed or stale: give the memory back, and if we are still meant to
                    // be guarding (e.g. a bounded request was cancelled late), try again.
                    var wasCurrent = ReferenceEquals(attempt, _current);
                    if (wasCurrent) _current = null;
                    attempt.FreeAfterCompletion();
                    if (wasCurrent && !_disposed) ClassifyAndMaybeRetry(ERROR_OPERATION_ABORTED);
                    return;
                }
                _state = OplockGuardState.Holding;
            }

            // Don't keep an I/O completion thread busy while the decision runs.
            ThreadPool.UnsafeQueueUserWorkItem(_ => HoldAndRelease(attempt), null);
        }

        private void HoldAndRelease(Attempt attempt)
        {
            var cts = new CancellationTokenSource();
            try
            {
                Task decision;
                try { decision = _onBreak(_path, cts.Token) ?? Task.CompletedTask; }
                catch (Exception) { decision = Task.CompletedTask; }
                try { decision.Wait(_holdTimeout); }
                catch (Exception) { /* a failing decision still releases */ }
            }
            finally
            {
                lock (_gate)
                {
                    if (ReferenceEquals(attempt, _current)) _current = null;
                    attempt.CloseHandle();          // lets the waiting reader continue
                    attempt.FreeAfterCompletion();  // the request already completed (that was the break)
                    if (!_disposed) _state = OplockGuardState.Idle;
                }
                // Cancel only after the reader is released: cancellation callbacks may run here, inline.
                try { cts.Cancel(); } catch (Exception) { }
                cts.Dispose();
            }
            Arm();
        }

        /// <summary>One oplock request: its handle, binding, overlapped and pinned buffers.</summary>
        private sealed unsafe class Attempt
        {
            private readonly OplockGuard _owner;
            private readonly SafeFileHandle _handle;
            private readonly ThreadPoolBoundHandle _bound;
            private readonly byte[] _input;
            private readonly byte[] _output;
            private NativeOverlapped* _overlapped;

            public Attempt(OplockGuard owner, SafeFileHandle handle)
            {
                _owner = owner;
                _handle = handle;
                _bound = ThreadPoolBoundHandle.BindHandle(handle);
                _input = ToBytes(new REQUEST_OPLOCK_INPUT_BUFFER
                {
                    StructureVersion = REQUEST_OPLOCK_CURRENT_VERSION,
                    StructureLength = (ushort)Marshal.SizeOf<REQUEST_OPLOCK_INPUT_BUFFER>(),
                    RequestedOplockLevel = OPLOCK_LEVEL_CACHE_READ | OPLOCK_LEVEL_CACHE_HANDLE | OPLOCK_LEVEL_CACHE_WRITE,
                    Flags = REQUEST_OPLOCK_INPUT_FLAG_REQUEST,
                });
                _output = ToBytes(new REQUEST_OPLOCK_OUTPUT_BUFFER
                {
                    StructureVersion = REQUEST_OPLOCK_CURRENT_VERSION,
                    StructureLength = (ushort)Marshal.SizeOf<REQUEST_OPLOCK_OUTPUT_BUFFER>(),
                });
            }

            /// <summary>Issues the request. Null = pending (a completion will arrive); otherwise the Win32 error (no completion is queued then).</summary>
            public int? Request()
            {
                _overlapped = _bound.AllocateNativeOverlapped(Completed, this, new object[] { _input, _output });
                fixed (byte* pIn = _input)
                fixed (byte* pOut = _output)
                {
                    var ok = DeviceIoControl(_handle, FSCTL_REQUEST_OPLOCK, pIn, _input.Length, pOut, _output.Length, IntPtr.Zero, _overlapped);
                    if (ok) return null; // synchronous success still queues a completion on a bound handle
                    var error = Marshal.GetLastWin32Error();
                    return error == ERROR_IO_PENDING ? null : error;
                }
            }

            public void CloseHandle() => _handle.Dispose();

            // No completion was queued for a synchronous failure, so the memory can go now.
            public void FreeAfterSynchronousFailure() => Free();

            public void FreeAfterCompletion() => Free();

            private void Free()
            {
                if (_overlapped is not null)
                {
                    _bound.FreeNativeOverlapped(_overlapped);
                    _overlapped = null;
                }
                _handle.Dispose();
                _bound.Dispose();
            }

            private static void Completed(uint errorCode, uint numBytes, NativeOverlapped* overlapped)
            {
                var attempt = (Attempt)ThreadPoolBoundHandle.GetNativeOverlappedState(overlapped)!;
                attempt._owner.OnCompleted(attempt, errorCode);
            }

            private static byte[] ToBytes<T>(T value) where T : struct
            {
                var bytes = new byte[Marshal.SizeOf<T>()];
                var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                try { Marshal.StructureToPtr(value, pin.AddrOfPinnedObject(), false); }
                finally { pin.Free(); }
                return bytes;
            }
        }
    }
}
