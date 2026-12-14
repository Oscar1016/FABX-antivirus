using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Fabx.Core.Engine;
using Fabx.Core.Ipc;

namespace Fabx.Service
{
    /// <summary>
    /// Turns each pipe operation into a call on the engine. The pipe server has already refused unknown clients and the operations
    /// their level does not allow. Only the <c>status</c> long poll waits for changes (it ends early when the service is stopping);
    /// a decision can take seconds (ending programs, moving a file, firewall rules), which is acceptable.
    /// A tray-level client sees and decides only what is in its own Windows session; the elevated helper sees everything.
    /// </summary>
    internal static class PipeHandler
    {
        public static readonly TimeSpan LongPoll = TimeSpan.FromSeconds(25);
        private const string NotFound = "no encontrado";
        private const string Failed = "no se pudo";
        private const string BadRequest = "petición no válida";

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
                    return new PipeResponse { Ok = true, History = new List<HistoryEntry>(history.ReadLastEntries(Math.Min(500, Math.Max(1, r.Count)))) };

                case Ops.CloseGroup:
                    if (!SeesGroup(engine, session, r.Id!)) return PipeResponse.Fail(NotFound);
                    return Outcome(engine, session, engine.Close(r.Id!));

                case Ops.ReleaseGroup:
                    // What lets something pass names what the user was shown: without it, nothing is decided.
                    if (string.IsNullOrEmpty(r.ExpectedPath)) return PipeResponse.Fail(BadRequest);
                    if (!SeesGroup(engine, session, r.Id!)) return PipeResponse.Fail(NotFound);
                    return Outcome(engine, session, engine.Release(r.Id!, r.ExpectedPath));

                case Ops.KeepBlocked:
                    if (!SeesNotice(engine, session, r.Id!)) return PipeResponse.Fail(NotFound);
                    return KeepBlocked(engine, session, r.Id!);

                case Ops.AllowNetwork:
                    if (string.IsNullOrEmpty(r.ExpectedPath)) return PipeResponse.Fail(BadRequest);
                    if (!SeesNotice(engine, session, r.Id!)) return PipeResponse.Fail(NotFound);
                    return engine.AllowNetwork(r.Id!, r.WholeFolder, r.ExpectedPath) switch
                    {
                        AllowOutcome.Done => Fresh(engine, session),
                        AllowOutcome.Changed => PipeResponse.Fail(Ops.ChangedError),
                        AllowOutcome.RuleLeft => PipeResponse.Fail(Ops.RuleLeftError),
                        _ => PipeResponse.Fail(Failed),
                    };

                case Ops.CloseProgram:
                    if (!SeesNotice(engine, session, r.Id!)) return PipeResponse.Fail(NotFound);
                    return Outcome(engine, session, engine.CloseProgram(r.Id!, session), failure: NotFound);

                case Ops.RemoveApproval:
                    return Outcome(engine, session, engine.RemoveApproval(r.Id!), failure: NotFound);

                case Ops.EnableFreezing:
                    engine.EnableFreezing();
                    return Fresh(engine, session);

                default:
                    return PipeResponse.Fail("operación desconocida");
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

        /// <summary>Keeping a notice blocked twice is not an error: it is already as asked.</summary>
        private static PipeResponse KeepBlocked(FabxEngine engine, int? session, string id)
        {
            if (engine.KeepBlocked(id, session)) return Fresh(engine, session);
            var notice = engine.Status(session, capped: false).WithoutInternet.FirstOrDefault(n => n.Id == id);
            if (notice == null) return PipeResponse.Fail(NotFound);
            return notice.Dismissed ? Fresh(engine, session) : PipeResponse.Fail(Failed);
        }

        private static PipeResponse Fresh(FabxEngine engine, int? session) => new PipeResponse { Ok = true, Status = engine.Status(session) };

        private static PipeResponse Outcome(FabxEngine engine, int? session, bool done, string failure = Failed) =>
            done ? Fresh(engine, session) : PipeResponse.Fail(failure);

        private static PipeResponse Outcome(FabxEngine engine, int? session, GroupOutcome outcome) =>
            outcome == GroupOutcome.Done ? Fresh(engine, session) : PipeResponse.Fail(outcome == GroupOutcome.Changed ? Ops.ChangedError : NotFound);

        // Not capped: an item the tray's list left out is still the client's to decide.
        private static bool SeesGroup(FabxEngine engine, int? session, string id) => engine.Status(session, capped: false).Frozen.Any(g => g.Group == id);

        private static bool SeesNotice(FabxEngine engine, int? session, string id) => engine.Status(session, capped: false).WithoutInternet.Any(n => n.Id == id);
    }
}
