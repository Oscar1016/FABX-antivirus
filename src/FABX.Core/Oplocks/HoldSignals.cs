using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;

namespace Fabx.Core.Oplocks
{
    /// <summary>
    /// Lets an oplock hold wait until FABX has handled the open that broke it (and frozen the reader if it had to).
    /// <para>
    /// FABX cannot ask Windows who broke an oplock: it learns it from the ETW event of that open. So the hold waits for a
    /// handled open of the same file that FABX received no earlier than <see cref="Skew"/> before the break. An open
    /// received well before the break was someone else's (a program that looked at the file a moment earlier): handling it
    /// must not let the real opener go. Found on CI with 0.3.0, where a signed test host looked at a decoy just before the
    /// unsigned helper opened it, and the helper read the file and left before FABX could freeze it.
    /// </para>
    /// <para>
    /// Opens are handled on several threads, so a later one can finish first: while an open that could be the opener's is
    /// still being handled, the hold goes on.
    /// </para>
    /// </summary>
    internal sealed class HoldSignals
    {
        /// <summary>
        /// How much earlier than the break the opener's own event may reach FABX. ETW usually delivers it after the break
        /// (the open is held, and real-time sessions buffer); a few milliseconds earlier is possible.
        /// </summary>
        internal static readonly TimeSpan Skew = TimeSpan.FromMilliseconds(50);

        private readonly ConcurrentDictionary<string, Signal> _signals = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Creates the signal of a watched file ahead of its first break.</summary>
        public void Watch(string path) => _signals.GetOrAdd(path, _ => new Signal());

        /// <summary>FABX received an open of <paramref name="path"/> that it will handle.</summary>
        public void Opened(string path, DateTime receivedUtc)
        {
            var signal = _signals.GetOrAdd(path, _ => new Signal());
            lock (signal) signal.Unhandled.Add(receivedUtc.Ticks);
        }

        /// <summary>FABX handled an open of <paramref name="path"/> that it received at <paramref name="receivedUtc"/>.</summary>
        public void Handled(string path, DateTime receivedUtc)
        {
            // Created if needed: the opener's event may be handled a moment before its hold starts waiting.
            var signal = _signals.GetOrAdd(path, _ => new Signal());
            lock (signal)
            {
                signal.Unhandled.Remove(receivedUtc.Ticks);
                if (receivedUtc.Ticks > signal.NewestHandledTicks) signal.NewestHandledTicks = receivedUtc.Ticks;
                Monitor.PulseAll(signal);
            }
        }

        /// <summary>
        /// Waits until an open received at or after <paramref name="breakUtc"/> minus <see cref="Skew"/> was handled (and none
        /// received since then is still being handled), or until
        /// <paramref name="waitMs"/> passes, or <paramref name="cancel"/>.
        /// </summary>
        public void WaitForOpener(string path, DateTime breakUtc, int waitMs, CancellationToken cancel)
        {
            var signal = _signals.GetOrAdd(path, _ => new Signal());
            var needed = breakUtc.Ticks - Skew.Ticks;
            var deadline = Environment.TickCount + waitMs;
            lock (signal)
            {
                while ((signal.NewestHandledTicks < needed || signal.Unhandled.Exists(t => t >= needed)) && !cancel.IsCancellationRequested)
                {
                    var remaining = deadline - Environment.TickCount;
                    if (remaining <= 0) break;
                    Monitor.Wait(signal, Math.Min(remaining, 50));
                }
            }
        }

        private sealed class Signal
        {
            /// <summary>When FABX received the newest open of this file it has finished handling.</summary>
            public long NewestHandledTicks;
            /// <summary>When FABX received each open it has not finished handling.</summary>
            public readonly List<long> Unhandled = new();
        }
    }
}
