using System;
using System.Collections.Generic;
using System.Linq;
using Fabx.Core.Engine;
using Fabx.Core.Ipc;

namespace Fabx.Service
{
    /// <summary>
    /// Turns each pipe operation into a call on the engine. The pipe server has already refused unknown clients and the operations
    /// their level does not allow. Only <c>status</c> with a version may block (the long poll); every other operation returns at once.
    /// A tray-level client sees and decides only what is in its own Windows session; the elevated helper sees everything.
    /// </summary>
    internal static class PipeHandler
    {
        public static readonly TimeSpan LongPoll = TimeSpan.FromSeconds(25);
        private const string NotFound = "no encontrado";
        private const string Failed = "no se pudo";

        public static PipeResponse Handle(FabxEngine engine, History history, PipeRequest r, PeerInfo peer, PeerLevel level)
        {
            int? session = level == PeerLevel.Elevated ? null : peer.SessionId;
            switch (r.Op)
            {
                case Ops.Status:
                    if (r.AfterVersion >= 0) engine.WaitForChange(r.AfterVersion, LongPoll);
                    return Fresh(engine, session);

                case Ops.History:
                    return new PipeResponse { Ok = true, History = new List<HistoryEntry>(history.ReadLastEntries(Math.Min(500, Math.Max(1, r.Count)))) };

                case Ops.CloseGroup:
                    if (!SeesGroup(engine, session, r.Id!)) return PipeResponse.Fail(NotFound);
                    return Outcome(engine, session, engine.Close(r.Id!));

                case Ops.ReleaseGroup:
                    if (!SeesGroup(engine, session, r.Id!)) return PipeResponse.Fail(NotFound);
                    return Outcome(engine, session, engine.Release(r.Id!));

                case Ops.KeepBlocked:
                    if (!SeesNotice(engine, session, r.Id!)) return PipeResponse.Fail(NotFound);
                    return Outcome(engine, session, engine.KeepBlocked(r.Id!));

                case Ops.AllowNetwork:
                    if (!SeesNotice(engine, session, r.Id!)) return PipeResponse.Fail(NotFound);
                    return Outcome(engine, session, engine.AllowNetwork(r.Id!, r.WholeFolder));

                case Ops.CloseProgram:
                    if (!SeesNotice(engine, session, r.Id!)) return PipeResponse.Fail(NotFound);
                    return Outcome(engine, session, engine.CloseProgram(r.Id!, session));

                case Ops.RemoveApproval:
                    return Outcome(engine, session, engine.RemoveApproval(r.Id!), failure: NotFound);

                case Ops.EnableFreezing:
                    engine.EnableFreezing();
                    return Fresh(engine, session);

                default:
                    return PipeResponse.Fail("operación desconocida");
            }
        }

        private static PipeResponse Fresh(FabxEngine engine, int? session) => new PipeResponse { Ok = true, Status = engine.Status(session) };

        private static PipeResponse Outcome(FabxEngine engine, int? session, bool done, string failure = Failed) =>
            done ? Fresh(engine, session) : PipeResponse.Fail(failure);

        private static PipeResponse Outcome(FabxEngine engine, int? session, GroupOutcome outcome) =>
            outcome == GroupOutcome.Done ? Fresh(engine, session) : PipeResponse.Fail(NotFound);

        private static bool SeesGroup(FabxEngine engine, int? session, string id) => engine.Status(session).Frozen.Any(g => g.Group == id);

        private static bool SeesNotice(FabxEngine engine, int? session, string id) => engine.Status(session).WithoutInternet.Any(n => n.Id == id);
    }
}
