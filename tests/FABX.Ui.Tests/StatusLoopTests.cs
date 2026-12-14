using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Fabx.Core.Engine;
using Fabx.Core.Ipc;
using Xunit;

namespace Fabx.Ui.Tests
{
    public class StatusLoopTests
    {
        private sealed class Rig : IDisposable
        {
            private readonly Queue<Func<PipeRequest, PipeResponse>> _script = new();
            private readonly ManualResetEventSlim _release = new(false);
            public readonly ManualResetEventSlim Exhausted = new(false);
            public readonly List<EngineStatus?> Statuses = new();
            public readonly List<OfflineReason> Reasons = new();   // the reason at each delivery
            public readonly List<TimeSpan> Sleeps = new();
            public readonly List<long> Asked = new();
            public readonly List<string> Logs = new();
            public StatusLoop Loop;

            public Rig()
            {
                Loop = new StatusLoop(Send, s => { lock (Statuses) { Statuses.Add(s); Reasons.Add(Loop!.Reason); } }, Sleep, m => { lock (Logs) Logs.Add(m); });
            }

            public Rig Then(Func<PipeRequest, PipeResponse> step) { _script.Enqueue(step); return this; }
            public Rig Throws(Exception e) => Then(_ => throw e);
            public Rig Answers(long version) => Then(_ => new PipeResponse { Ok = true, Status = new EngineStatus { Version = version, EngineId = "e" } });

            private PipeResponse Send(PipeRequest request)
            {
                lock (Asked) Asked.Add(request.AfterVersion);
                Func<PipeRequest, PipeResponse>? step = null;
                lock (_script) if (_script.Count > 0) step = _script.Dequeue();
                if (step != null) return step(request);
                Exhausted.Set();
                _release.Wait();   // the service "takes its time" for good
                throw new TimeoutException();
            }

            private bool Sleep(TimeSpan span)
            {
                lock (Sleeps) Sleeps.Add(span);
                return Loop.IsStopped;
            }

            public void RunToEnd()
            {
                Loop.Start();
                Assert.True(Exhausted.Wait(TimeSpan.FromSeconds(10)), "the script did not finish");
            }

            public void Dispose() { Loop.Stop(); _release.Set(); }
        }

        [Fact]
        public void Backs_off_while_the_service_is_away_and_recovers()
        {
            using var rig = new Rig();
            rig.Throws(new TimeoutException()).Throws(new IOException()).Throws(new TimeoutException()).Throws(new IOException()).Throws(new TimeoutException())
               .Throws(new TimeoutException()).Throws(new TimeoutException())
               .Answers(5);
            rig.RunToEnd();

            // Offline is reported once for the whole outage, then the status.
            Assert.Equal(2, rig.Statuses.Count);
            Assert.Null(rig.Statuses[0]);
            Assert.Equal(5, rig.Statuses[1]!.Version);
            Assert.Equal(new[] { 2.0, 4.0, 8.0, 16.0, 30.0, 30.0, 30.0 }, rig.Sleeps.ConvertAll(s => s.TotalSeconds).ToArray());
            // Every question during the outage is immediate; after the first status the next one waits for a newer version.
            Assert.Equal(new long[] { -1, -1, -1, -1, -1, -1, -1, -1, 5 }, rig.Asked.ToArray());
        }

        [Fact]
        public void Untrusted_server_counts_as_offline()
        {
            using var rig = new Rig();
            rig.Throws(new UntrustedServerException("otro programa")).Throws(new UntrustedServerException("otro programa")).Answers(1);
            rig.RunToEnd();

            Assert.Equal(2, rig.Statuses.Count);
            Assert.Null(rig.Statuses[0]);
            Assert.NotNull(rig.Statuses[1]);
            Assert.Single(rig.Logs);   // logged once per outage
            Assert.Equal(new[] { 2.0, 4.0 }, rig.Sleeps.ConvertAll(s => s.TotalSeconds).GetRange(0, 2).ToArray());
        }

        [Fact] // M3: "not installed in a protected folder" and "another program holds the channel" are not "FABX is not running"
        public void The_offline_reason_tells_the_three_causes_apart_and_reports_a_change()
        {
            using var rig = new Rig();
            rig.Throws(new TimeoutException())                                                    // nobody there: not running
               .Throws(new TimeoutException())                                                    // still the same: not reported again
               .Then(_ => PipeResponse.Fail(Ops.NotRecognizedError))                              // the service does not accept this client
               .Throws(new UntrustedServerException("otro programa"))                             // another program serves the channel
               .Answers(1);
            rig.RunToEnd();

            Assert.Equal(new[] { OfflineReason.NotRunning, OfflineReason.NotRecognized, OfflineReason.ChannelTaken },
                rig.Reasons.Take(3).ToArray());
            Assert.Equal(4, rig.Statuses.Count);   // three offline reports, then the status
            Assert.Null(rig.Statuses[2]);
            Assert.NotNull(rig.Statuses[3]);
        }

        [Fact]
        public void Too_many_connections_backs_off_without_reporting_offline()
        {
            using var rig = new Rig();
            rig.Then(_ => PipeResponse.Fail("demasiadas conexiones")).Then(_ => PipeResponse.Fail("demasiadas conexiones")).Answers(1);
            rig.RunToEnd();

            Assert.Single(rig.Statuses);
            Assert.NotNull(rig.Statuses[0]);
            Assert.Equal(new[] { 2.0, 4.0 }, rig.Sleeps.ConvertAll(s => s.TotalSeconds).GetRange(0, 2).ToArray());
        }

        [Fact]
        public void An_unexpected_error_answer_is_an_outage()
        {
            using var rig = new Rig();
            rig.Then(_ => PipeResponse.Fail("operación desconocida")).Answers(1);
            rig.RunToEnd();

            Assert.Null(rig.Statuses[0]);
            Assert.NotNull(rig.Statuses[1]);
        }

        [Fact]
        public void The_same_version_again_waits_before_asking_again()
        {
            using var rig = new Rig();
            rig.Answers(3).Answers(3).Answers(4);
            rig.RunToEnd();

            Assert.Equal(3, rig.Statuses.Count);   // every status is passed on
            Assert.Equal(new[] { 2.0 }, rig.Sleeps.ConvertAll(s => s.TotalSeconds).GetRange(0, 1).ToArray());
            Assert.Equal(new long[] { -1, 3, 3, 4 }, rig.Asked.ToArray());
        }

        [Fact]
        public void Stop_ends_the_loop_promptly_and_drops_the_late_answer()
        {
            var inFlight = new ManualResetEventSlim(false);
            var release = new ManualResetEventSlim(false);
            var delivered = 0;
            var loop = new StatusLoop(_ => { inFlight.Set(); release.Wait(); return new PipeResponse { Ok = true, Status = new EngineStatus { Version = 1 } }; },
                _ => Interlocked.Increment(ref delivered));
            loop.Start();
            Assert.True(inFlight.Wait(TimeSpan.FromSeconds(10)));
            var watch = System.Diagnostics.Stopwatch.StartNew();
            loop.Stop();
            Assert.True(watch.ElapsedMilliseconds < 1000);
            release.Set();
            Thread.Sleep(200);
            Assert.Equal(0, delivered);
        }

        [Theory]
        [InlineData(1, 2)]
        [InlineData(2, 4)]
        [InlineData(3, 8)]
        [InlineData(4, 16)]
        [InlineData(5, 30)]
        [InlineData(500, 30)]
        public void Backoff_doubles_up_to_thirty_seconds(int failures, int seconds)
        {
            Assert.Equal(TimeSpan.FromSeconds(seconds), StatusLoop.Backoff(failures));
        }
    }
}
