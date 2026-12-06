using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using static Fabx.Core.Native.NativeMethods;

namespace Fabx.Core.Oplocks
{
    /// <summary>
    /// Holds an exclusive (read-handle-write caching) oplock on a decoy file. When another process
    /// opens the file to read its data, Windows breaks the oplock and makes that open wait until
    /// we let go. The guard calls <c>onBreak</c> in that window, waits for it at most
    /// <c>holdTimeout</c>, then always releases (closes its handle) and re-arms — so a reader is
    /// never held longer than the timeout, whatever <c>onBreak</c> does.
    /// </summary>
    public sealed class OplockGuard : IDisposable
    {
        private readonly string _path;
        private readonly TimeSpan _holdTimeout;
        private readonly Func<string, CancellationToken, Task> _onBreak;
        private readonly object _gate = new();

        private SafeFileHandle? _handle;
        private ThreadPoolBoundHandle? _bound;
        private unsafe NativeOverlapped* _overlapped;
        private volatile bool _armed;
        private volatile bool _disposed;
        private Timer? _retry;
        private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(100);

        public OplockGuard(string path, TimeSpan holdTimeout, Func<string, CancellationToken, Task> onBreak)
        {
            _path = path;
            _holdTimeout = holdTimeout;
            _onBreak = onBreak;
        }

        public bool IsArmed => _armed;

        /// <summary>
        /// Opens the file and requests the oplock. If the file is gone, IsArmed stays false. If Windows
        /// refuses the oplock because another handle is still open (e.g. the reader we just released),
        /// it retries every 100 ms until granted, the file disappears, or the guard is disposed.
        /// </summary>
        public unsafe void Arm()
        {
            lock (_gate)
            {
                if (_disposed || _armed) return;
                var handle = CreateFile(_path, GENERIC_READ, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
                if (handle.IsInvalid) { handle.Dispose(); return; }

                var input = new REQUEST_OPLOCK_INPUT_BUFFER
                {
                    StructureVersion = REQUEST_OPLOCK_CURRENT_VERSION,
                    StructureLength = (ushort)Marshal.SizeOf<REQUEST_OPLOCK_INPUT_BUFFER>(),
                    RequestedOplockLevel = OPLOCK_LEVEL_CACHE_READ | OPLOCK_LEVEL_CACHE_HANDLE | OPLOCK_LEVEL_CACHE_WRITE,
                    Flags = REQUEST_OPLOCK_INPUT_FLAG_REQUEST,
                };
                var buffers = new Buffers(input);
                var bound = ThreadPoolBoundHandle.BindHandle(handle);
                var overlapped = bound.AllocateNativeOverlapped(OnCompleted, this, buffers.Pinned);

                fixed (byte* pIn = buffers.Input)
                fixed (byte* pOut = buffers.Output)
                {
                    var ok = DeviceIoControl(handle, FSCTL_REQUEST_OPLOCK, pIn, buffers.Input.Length, pOut, buffers.Output.Length, IntPtr.Zero, overlapped);
                    var error = Marshal.GetLastWin32Error();
                    if (ok || error != ERROR_IO_PENDING)
                    {
                        // Granted-and-broken at once, or refused while another handle is open: try again soon.
                        bound.FreeNativeOverlapped(overlapped);
                        bound.Dispose();
                        handle.Dispose();
                        ScheduleRetry();
                        return;
                    }
                }

                _handle = handle;
                _bound = bound;
                _overlapped = overlapped;
                _armed = true;
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _disposed = true;
                _retry?.Dispose();
                _retry = null;
                Release();
            }
        }

        // Caller holds _gate.
        private void ScheduleRetry()
        {
            _retry ??= new Timer(_ => Arm(), null, Timeout.Infinite, Timeout.Infinite);
            _retry.Change(RetryInterval, Timeout.InfiniteTimeSpan);
        }

        private static unsafe void OnCompleted(uint errorCode, uint numBytes, NativeOverlapped* overlapped)
        {
            var guard = (OplockGuard)ThreadPoolBoundHandle.GetNativeOverlappedState(overlapped)!;
            guard.OnBreak();
        }

        private void OnBreak()
        {
            if (_disposed) { lock (_gate) Release(); return; }

            using (var cts = new CancellationTokenSource(_holdTimeout))
            {
                try
                {
                    var decision = Task.Run(() => _onBreak(_path, cts.Token));
                    Task.WhenAny(decision, Task.Delay(_holdTimeout)).Wait();
                }
                catch (AggregateException) { }
                cts.Cancel();
            }

            lock (_gate)
            {
                Release();           // lets the waiting reader continue
                if (!_disposed) Arm();
            }
        }

        // Caller holds _gate.
        private unsafe void Release()
        {
            _armed = false;
            if (_bound is not null && _overlapped is not null) _bound.FreeNativeOverlapped(_overlapped);
            _overlapped = null;
            _handle?.Dispose();
            _bound?.Dispose();
            _handle = null;
            _bound = null;
        }

        /// <summary>Input/output buffers kept pinned while the request is outstanding.</summary>
        private sealed class Buffers
        {
            public readonly byte[] Input;
            public readonly byte[] Output;
            public readonly object[] Pinned;

            public Buffers(REQUEST_OPLOCK_INPUT_BUFFER input)
            {
                Input = ToBytes(input);
                var output = new REQUEST_OPLOCK_OUTPUT_BUFFER
                {
                    StructureVersion = REQUEST_OPLOCK_CURRENT_VERSION,
                    StructureLength = (ushort)Marshal.SizeOf<REQUEST_OPLOCK_OUTPUT_BUFFER>(),
                };
                Output = ToBytes(output);
                Pinned = new object[] { Input, Output };
            }

            private static byte[] ToBytes<T>(T value) where T : struct
            {
                var bytes = new byte[Marshal.SizeOf<T>()];
                var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                try { Marshal.StructureToPtr(value, handle.AddrOfPinnedObject(), false); }
                finally { handle.Free(); }
                return bytes;
            }
        }
    }
}
