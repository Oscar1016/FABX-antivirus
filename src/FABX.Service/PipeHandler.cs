using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Fabx.Core.Engine;
using Fabx.Core.Ipc;
using Fabx.Core.Localization;

namespace Fabx.Service
{
    /// <summary>
    /// Turns each pipe operation into a call on the engine. The pipe server has already refused unknown clients and the operations
    /// their level does not allow. Only the <c>status</c> long poll waits for changes (it ends early when the service is stopping);
    /// a decision can take seconds (ending programs, moving a file), which is acceptable.
    /// A tray-level client sees and decides only what is in its own Windows session; the elevated helper sees everything.
    /// </summary>
    internal static class PipeHandler
    {
        public static readonly TimeSpan LongPoll = TimeSpan.FromSeconds(25);
        // An answer over the channel's limit is refused whole: better the newest lines than none.
        private const int MaxHistoryBytes = PipeFraming.MaxMessageBytes - 4096;

        private const string NotFound = Reasons.NotFoundEs;
        private const string Failed = Reasons.FailedEs;
        private const string BadRequest = Reasons.BadRequestEs;

        /// <summary>A long poll looks at the stop signal this often.</summary>
        private static readonly TimeSpan PollSlice = TimeSpan.FromMilliseconds(250);

        /// <param name="stop">Set when the service is stopping: a long poll then answers with the current status at once.</param>
        public static PipeResponse Handle(FabxEngine engine, History history, PipeRequest r, PeerInfo peer, PeerLevel level, CancellationToken stop = default)
        {
            int? session = level == PeerLevel.Elevated ? null : peer.SessionId;
            switch (r.Op)
            {
                case Ops.Status:
                    if (r.AfterVersion >= 0) WaitForChange(engine, r.AfterVersion, stop);
                    return Fresh(engine, session);

                case Ops.History:
                    return new PipeResponse { Ok = true, History = new List<HistoryEntry>(history.ReadLastEntries(Math.Min(500, Math.Max(1, r.Count)), MaxHistoryBytes)) };

                case Ops.CloseGroup:
                    if (!SeesGroup(engine, session, r.Id!)) return PipeResponse.Fail(NotFound);
                    return Outcome(engine, session, engine.Close(r.Id!));

                case Ops.ReleaseGroup:
                    // What lets something pass names what the user was shown: without it, nothing is decided.
                    if (string.IsNullOrEmpty(r.ExpectedPath)) return PipeResponse.Fail(BadRequest);
                    if (!SeesGroup(engine, session, r.Id!)) return PipeResponse.Fail(NotFound);
                    return Outcome(engine, session, engine.Release(r.Id!, r.ExpectedPath));

                case Ops.ReturnNetwork:
                    return Outcome(engine, session, engine.ReturnNetwork(r.Id!), failure: NotFound);

                case Ops.RemoveApproval:
                    return Outcome(engine, session, engine.RemoveApproval(r.Id!), failure: NotFound);

                case Ops.UpdateNotices:
                    if (r.Id is not (Ops.On or Ops.Off)) return PipeResponse.Fail(BadRequest);
                    engine.SetUpdateNotices(r.Id == Ops.On);
                    return Fresh(engine, session);

                default:
                    return PipeResponse.Fail(Reasons.UnknownOperationEs);
            }
        }

        /// <summary>Waits up to <see cref="LongPoll"/> for a newer version, in short slices so a stop is noticed.</summary>
        private static void WaitForChange(FabxEngine engine, long afterVersion, CancellationToken stop)
        {
            var watch = Stopwatch.StartNew();
            while (!stop.IsCancellationRequested)
            {
                var left = LongPoll - watch.Elapsed;
                if (left <= TimeSpan.Zero) return;
                if (engine.WaitForChange(afterVersion, left < PollSlice ? left : PollSlice)) return;
                if (engine.IsDisposed) return;   // the engine answers false at once from now on: looping would only spin
            }
        }

        private static PipeResponse Fresh(FabxEngine engine, int? session) => new PipeResponse { Ok = true, Status = engine.Status(session) };

        private static PipeResponse Outcome(FabxEngine engine, int? session, bool done, string failure = Failed) =>
            done ? Fresh(engine, session) : PipeResponse.Fail(failure);

        private static PipeResponse Outcome(FabxEngine engine, int? session, GroupOutcome outcome) =>
            outcome == GroupOutcome.Done ? Fresh(engine, session) : PipeResponse.Fail(outcome == GroupOutcome.Changed ? Ops.ChangedError : NotFound);

        // Not capped: an item the tray's list left out is still the client's to decide.
        private static bool SeesGroup(FabxEngine engine, int? session, string id) => engine.Status(session, capped: false).Frozen.Any(g => g.Group == id);
    }
}
