using System;
using System.IO;
using System.Linq;
using Fabx.Core.Engine;
using Fabx.Core.Ipc;

namespace Fabx.Ui
{
    /// <summary>
    /// What <c>FABX.Approve.exe</c> does, apart from the windows and the pipe (both are injected): read the arguments, find the item
    /// in the service's status, make the user confirm it and only then send the decision. There is no argument that skips the
    /// confirmation: the only way to a request is <paramref name="askUser"/> returning true.
    /// </summary>
    /// <remarks>Exit codes: 0 done, 1 cancelled, 2 bad arguments or the service's error, 3 no longer pending.</remarks>
    public sealed class ConfirmFlow
    {
        public const int Done = 0;
        public const int Cancelled = 1;
        public const int Failed = 2;
        public const int NotPending = 3;

        private readonly Func<PipeRequest, PipeResponse> _send;
        private readonly Func<ConfirmView, bool> _askUser;
        private readonly Action<string> _notify;
        private readonly Texts _t;

        /// <param name="send">One request, one response; it throws when the pipe fails.</param>
        /// <param name="askUser">Shows the confirmation; true only for the user's explicit yes.</param>
        /// <param name="notify">Shows a short message (a themed window); defaults to nothing.</param>
        public ConfirmFlow(Func<PipeRequest, PipeResponse> send, Func<ConfirmView, bool> askUser, Action<string>? notify = null, Texts? texts = null)
        {
            _send = send;
            _askUser = askUser;
            _notify = notify ?? (_ => { });
            _t = texts ?? Texts.Current;
        }

        public int Run(string[] args)
        {
            // release <id> | allow-network <id> | allow-network <id> --folder; anything else does nothing.
            string verb;
            string id;
            var folder = false;
            if (args.Length == 2 && args[0] == "release") { verb = Ops.ReleaseGroup; id = args[1]; }
            else if (args.Length == 2 && args[0] == "allow-network") { verb = Ops.AllowNetwork; id = args[1]; }
            else if (args.Length == 3 && args[0] == "allow-network" && args[2] == "--folder") { verb = Ops.AllowNetwork; id = args[1]; folder = true; }
            else return BadArguments();
            if (!TrayLogic.IsSafeId(id)) return BadArguments();

            EngineStatus status;
            try
            {
                var answer = _send(new PipeRequest { Op = Ops.Status });
                if (!answer.Ok || answer.Status == null) return Fail(answer.Error ?? "?");
                status = answer.Status;
            }
            catch (Exception e) when (IsTransportError(e)) { return Fail(e.Message); }

            ConfirmView view;
            string? shownPath = null;
            if (verb == Ops.ReleaseGroup)
            {
                var group = status.Frozen.FirstOrDefault(g => g.Group == id);
                if (group == null) return Missing();
                var subjectPath = ConfirmView.SubjectOf(group).ImagePath;
                if (group.SubjectMissing || string.IsNullOrWhiteSpace(subjectPath)) { _notify(_t.ApproveSubjectGone); return Failed; }
                view = ConfirmView.ForRelease(group, _t);
                shownPath = subjectPath;
            }
            else
            {
                var notice = status.WithoutInternet.FirstOrDefault(n => n.Id == id);
                if (notice == null) return Missing();
                // The service is told which path was shown: a notice without one cannot be named.
                if (string.IsNullOrWhiteSpace(notice.ImagePath)) { _notify(_t.ApproveSubjectGone); return Failed; }
                if (folder && !notice.FolderApprovable) { _notify(_t.ApproveFolderNotApprovable); return Failed; }
                if (!folder && !notice.ProgramApprovable) { _notify(_t.ApproveNotApprovable); return Failed; }
                view = ConfirmView.ForNetwork(notice, folder, _t);
                shownPath = notice.ImagePath;   // what the window shows; the service refuses if the notice is another path by then
            }

            if (!_askUser(view)) return Cancelled;

            PipeResponse decision;
            try { decision = _send(new PipeRequest { Op = verb, Id = id, WholeFolder = folder, ExpectedPath = shownPath }); }
            catch (AnswerLostException e)
            {
                // The request was written completely and may have been carried out; only the answer is missing.
                _notify(_t.ApproveMaybeDone(e.Message));
                return Failed;
            }
            catch (Exception e) when (IsTransportError(e)) { return Fail(e.Message); }   // it never got there
            if (decision.Ok) return Done;
            if (decision.Error == Ops.ChangedError) { _notify(_t.ApproveChanged); return Failed; }
            // Approved and saved; only the firewall rule could not go now, the service's next check removes it.
            if (decision.Error == Ops.RuleLeftError) { _notify(_t.ApproveRuleLater); return Done; }
            return Fail(decision.Error ?? "?");
        }

        private int BadArguments() { _notify(_t.ApproveBadArguments); return Failed; }
        private int Missing() { _notify(_t.ApproveNotPending); return NotPending; }
        private int Fail(string reason) { _notify(_t.ApproveFailed(reason)); return Failed; }

        private static bool IsTransportError(Exception e) =>
            e is TimeoutException || e is IOException || e is InvalidDataException || e is UntrustedServerException || e is UnauthorizedAccessException || e is InvalidOperationException;
    }
}
