using System.Collections.Generic;
using System.Linq;
using System.Text;
using Fabx.Core.Engine;
using Fabx.Core.State;

namespace Fabx.Ui
{
    /// <summary>
    /// What the big alert for a frozen group shows (diseno 5.4 and 5.6): which program, what it did, and three facts to recognise it by.
    /// Pure: no windows. <see cref="Allow"/> is null when the group's subject is gone: there is no program to let go on, so only "Cerrar"
    /// is offered.
    /// </summary>
    public sealed record FreezeAlertView(
        string GroupId,
        FreezeKind Kind,
        string Title,
        string Message,
        IReadOnlyList<Cell[]> Facts,
        string? Warning,
        ViewAction Block,
        ViewAction? Allow,
        string Details)
    {
        public static FreezeAlertView From(FrozenGroupView g, Texts t)
        {
            var name = Fmt.FileName(g.Culprit?.ImagePath);
            // The program to judge: the launcher of a browser driven through debugging (the browser is the victim), the program without
            // internet that started a shell, else the culprit. One rule with the confirmation (ConfirmView.SubjectOf).
            var subject = g.Kind == FreezeKind.QuarantinedChild && g.Parent != null ? g.Parent : ConfirmView.SubjectOf(g);
            var known = !string.IsNullOrWhiteSpace(subject.ImagePath);
            string message;
            string? warning = null;
            string blockText, allowText;
            var closeOrQuarantine = g.QuarantinesFile ? t.CloseAndQuarantine : t.Close;
            switch (g.Kind)
            {
                case FreezeKind.AdminRun:
                    message = "";
                    warning = t.AdminWarning;
                    blockText = t.CloseIt;
                    allowText = t.Trust;
                    break;
                case FreezeKind.QuarantinedChild:
                    message = t.QuarantinedChild(Fmt.FileName(g.Parent?.ImagePath), name);
                    // "Cerrar" ends the shells and the program without internet that controls them; the button says so.
                    blockText = g.Parent != null ? t.CloseParent(Fmt.FileName(g.Parent.ImagePath)) : t.Close;
                    allowText = t.LetItRun;
                    break;
                case FreezeKind.BrowserDebug:
                    message = t.BrowserDebug(Fmt.FileName(g.Launcher?.ImagePath), name);
                    blockText = closeOrQuarantine;
                    allowText = t.ItsMineDeveloperTool;
                    break;
                default:
                    message = string.IsNullOrWhiteSpace(g.ResourceLabel) ? "" : t.TriedToOpen(Fmt.Visible(g.ResourceLabel), g.Kind == FreezeKind.Decoy);
                    blockText = closeOrQuarantine;
                    allowText = t.ItsMine;
                    break;
            }
            if (g.SubjectMissing) message = message.Length == 0 ? t.AlertSubjectGone : message + " " + t.AlertSubjectGone;
            var facts = new List<Cell[]>
            {
                Fact(t.LabelPath, Fmt.OrDash(subject.ImagePath)),
                Fact(t.LabelSigner, Fmt.Signer(subject, t)),
            };
            if (Fmt.IsSet(g.FrozenUtc)) facts.Add(Fact(t.LabelTime, Fmt.LocalTime(g.FrozenUtc)));
            return new FreezeAlertView(
                g.Group, g.Kind, known ? t.AlertTitleOf(Fmt.FileName(subject.ImagePath)) : t.AlertTitle, message, facts, warning,
                new ViewAction(Actions.Close, blockText, NeedsUac: false),
                g.SubjectMissing ? null : new ViewAction(Actions.Allow, allowText, NeedsUac: true),
                DetailsOf(g, t));
        }

        internal static Cell[] Fact(string label, string value) => new[] { new Cell(label, Tone.Muted), new Cell(value) };

        /// <summary>All of it in one text, for screen readers.</summary>
        public string Spoken() => string.Join(" ", new[] { Message, Warning ?? "" }.Where(text => text.Length > 0).Concat(Facts.Select(f => f[0].Text + ": " + f[1].Text + ".")));

        private static string DetailsOf(FrozenGroupView g, Texts t)
        {
            var sb = new StringBuilder();
            sb.Append(t.ReasonLabel).Append(": ").Append(Fmt.OrDash(t.Reason(g.Code, g.Args, g.Reason))).Append("\r\n");
            if (g.Parent != null)
            {
                sb.Append("\r\n").Append(t.ParentLabel).Append(":\r\n");
                AppendMember(sb, g.Parent, t, withRole: false);
            }
            // The engine's Members already holds the culprit and the launcher: listing them again would show them twice. Only a view
            // without members (an older or partial one) falls back to the culprit.
            var members = g.Members.Count > 0 ? g.Members : g.Culprit != null ? new List<MemberView> { g.Culprit } : new List<MemberView>();
            sb.Append("\r\n").Append(t.MembersLabel).Append(":\r\n");
            foreach (var m in members) AppendMember(sb, m, t, withRole: true);
            if (g.OmittedMembers > 0) sb.Append("- ").Append(t.MoreMembers(g.OmittedMembers)).Append("\r\n");
            return sb.ToString();
        }

        private static void AppendMember(StringBuilder sb, MemberView m, Texts t, bool withRole)
        {
            sb.Append("- ").Append(Fmt.FileName(m.ImagePath)).Append("  (PID ").Append(m.Pid);
            if (withRole) sb.Append(", ").Append(t.Role(m.Role));
            sb.Append(")\r\n");
            sb.Append("    ").Append(t.LabelPath).Append(": ").Append(Fmt.OrDash(m.ImagePath)).Append("\r\n");
            sb.Append("    ").Append(t.LabelSigner).Append(": ").Append(Fmt.Signer(m, t)).Append("\r\n");
            sb.Append("    ").Append(t.LabelHash).Append(": ").Append(Fmt.OrDash(m.Sha256)).Append("\r\n");
            if (!string.IsNullOrWhiteSpace(m.Reason)) sb.Append("    ").Append(t.ReasonLabel).Append(": ").Append(Fmt.Visible(t.Reason(m.Code, m.Args, m.Reason))).Append("\r\n");
        }
    }
}
