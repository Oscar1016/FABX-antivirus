using System;
using System.Diagnostics;
using System.Threading;
using Fabx.Core.Oplocks;
using Xunit;

namespace Fabx.Core.Tests
{
    /// <summary>
    /// The oplock holds whoever opened a decoy until FABX has handled that open. Found on CI with 0.3.0: a signed program
    /// looked at the decoy (an event received before the break), its handling finished during the hold of the next opener,
    /// and that released the hold, so the unsigned opener read the file and left before FABX could freeze it.
    /// </summary>
    public class HoldSignalsTests
    {
        private const string Decoy = @"C:\Users\ana\AppData\Roaming\Exodus\exodus.wallet\seed.seco";

        [Fact]
        public void An_open_received_well_before_the_break_does_not_release_the_hold()
        {
            var signals = new HoldSignals();
            var breakUtc = DateTime.UtcNow;
            var waiting = Waiting(signals, breakUtc, 1500);
            Thread.Sleep(50);
            // The earlier open (received 300 ms before the break) is handled while this hold waits.
            signals.Handled(Decoy, breakUtc - TimeSpan.FromMilliseconds(300));
            Assert.False(waiting.Wait(400), "the hold was released by an open that happened before it");
            // The opener's own event (received after the break) releases it.
            signals.Handled(Decoy, breakUtc + TimeSpan.FromMilliseconds(5));
            Assert.True(waiting.Wait(1000), "the hold was not released by the opener's own event");
        }

        [Fact]
        public void The_openers_event_received_just_before_the_break_releases_it()
        {
            // ETW may deliver the opener's event a moment before the oplock break reaches FABX.
            var signals = new HoldSignals();
            var breakUtc = DateTime.UtcNow;
            signals.Handled(Decoy, breakUtc - TimeSpan.FromMilliseconds(20));
            var sw = Stopwatch.StartNew();
            signals.WaitForOpener(Decoy, breakUtc, 1500, CancellationToken.None);
            Assert.True(sw.ElapsedMilliseconds < 500, $"{sw.ElapsedMilliseconds} ms");
        }

        [Fact]
        public void Without_any_event_the_hold_ends_at_its_time_limit()
        {
            var signals = new HoldSignals();
            var sw = Stopwatch.StartNew();
            signals.WaitForOpener(Decoy, DateTime.UtcNow, 300, CancellationToken.None);
            Assert.InRange(sw.ElapsedMilliseconds, 250, 1500);
        }

        [Fact]
        public void An_event_of_another_file_does_not_release_the_hold()
        {
            var signals = new HoldSignals();
            var breakUtc = DateTime.UtcNow;
            var waiting = Waiting(signals, breakUtc, 1000);
            Thread.Sleep(50);
            signals.Handled(@"C:\Users\ana\Desktop\contraseñas.txt", breakUtc + TimeSpan.FromMilliseconds(5));
            Assert.False(waiting.Wait(300));
        }

        /// <summary>The hold, waiting on a thread of its own; the event is set when it ends.</summary>
        private static ManualResetEventSlim Waiting(HoldSignals signals, DateTime breakUtc, int waitMs)
        {
            var done = new ManualResetEventSlim(false);
            new Thread(() => { signals.WaitForOpener(Decoy, breakUtc, waitMs, CancellationToken.None); done.Set(); }) { IsBackground = true }.Start();
            return done;
        }
    }
}
