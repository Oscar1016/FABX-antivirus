using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace Fabx.Core.State
{
    /// <summary>
    /// Puts the state on disk without making anybody wait for the disk: under the engine's lock only the bytes are made and left here
    /// (<see cref="Post"/>); a thread of the pool writes them, always the newest. Whoever needs to know that it is saved asks for it, outside
    /// that lock (<see cref="Flush"/>).
    /// </summary>
    internal sealed class StateWriter
    {
        private readonly Action<byte[]> _write;
        private readonly Action<Exception> _failed;
        private readonly object _waiting = new();
        // Lock order: _disk, then _waiting. Held while writing: one writer at a time, and never an older state over a newer one.
        private readonly object _disk = new();
        private byte[]? _next;
        private byte[]? _written;

        /// <param name="failed">The disk failed; it is told outside every lock of this class but the one of the disk.</param>
        public StateWriter(Action<byte[]> write, Action<Exception> failed)
        {
            _write = write;
            _failed = failed;
        }

        /// <summary>This is the state now. Quick: it can be called under the engine's lock.</summary>
        public void Post(byte[] state)
        {
            lock (_waiting)
            {
                var asked = _next is not null;
                _next = state;
                if (asked) return;   // whoever is on its way takes this one
            }
            ThreadPool.UnsafeQueueUserWorkItem(_ => Flush(), null);
        }

        /// <summary>When it returns, what was posted before the call is on disk, or its failure was told. Never call it under the engine's lock.</summary>
        public void Flush()
        {
            lock (_disk)
            {
                byte[]? state;
                lock (_waiting)
                {
                    state = _next;
                    _next = null;
                }
                // The self-check saves every few minutes: nothing changed, nothing to wear the disk with.
                if (state is null || (_written is not null && state.SequenceEqual(_written))) return;
                try
                {
                    _write(state);
                    _written = state;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    _written = null;
                    _failed(e);
                }
            }
        }
    }
}
