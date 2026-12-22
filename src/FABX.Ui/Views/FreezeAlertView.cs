using System.Collections.Generic;
using System.Text;
using Fabx.Core.Engine;
using Fabx.Core.State;

namespace Fabx.Ui
{
    /// <summary>
    /// What the big alert for a frozen group shows (diseno 5.4 and 5.6). Pure: no windows. <see cref="Allow"/> is null when the group's
    /// subject is gone: there is no program to let go on, so only "Cerrar" is offered.
    /// </summary>
    public sealed record FreezeAlertView(
        string GroupId,
        FreezeKind Kind,
        string Title,
        IReadOnlyList<string> Lines,
        string? Warning,
        ViewAction Block,
        ViewAction? Allow,
        string Details)
    {
        public static FreezeAlertView From(FrozenGroupView g, Texts t)
        {
            var culprit = g.Culprit ?? new MemberView();
            var name = Fmt.FileName(culprit.ImagePath);
            // The program to judge: the launcher of a browser driven through debugging (the browser is the victim), the program without
            // internet that started a shell, else the culprit. One rule with the confirmation (ConfirmView.SubjectOf).
            var subject = g.Kind == FreezeKind.QuarantinedChild && g.Parent != null ? g.Parent : ConfirmView.SubjectOf(g);
            var lines = new List<string>
            {
                $"{Fmt.FileName(subject.ImagePath)}   ({Fmt.Signer(subject, t)})",
                Fmt.OrDash(subject.ImagePath),
            };
            string? warning = null;
            string blockText, allowText;
            var closeOrQuarantine = g.QuarantinesFile ? t.CloseAndQuarantine : t.Close;
            switch (g.Kind)
            {
                case FreezeKind.AdminRun:
                    warning = t.AdminWarning;
                    blockText = t.CloseIt;
                    allowText = t.Trust;
                    break;
                case FreezeKind.QuarantinedChild:
                    lines.Add(t.QuarantinedChild(Fmt.FileName(g.Parent?.ImagePath), name));
                    // "Cerrar" ends the shells and the program without internet that controls them; the button says so.
                    blockText = g.Parent != null ? t.CloseParent(Fmt.FileName(g.Parent.ImagePath)) : t.Close;
                    allowText = t.LetItRun;
                    break;
                case FreezeKind.BrowserDebug:
                    lines.Add(t.BrowserDebug(Fmt.FileName(g.Launcher?.ImagePath), name));
                    blockText = closeOrQuarantine;
                    allowText = t.ItsMineDeveloperTool;
                    break;
                default:
                    if (!string.IsNullOrWhiteSpace(g.ResourceLabel)) lines.Add(t.TriedToOpen(Fmt.Visible(g.ResourceLabel)));
                    blockText = closeOrQuarantine;
                    allowText = t.ItsMine;
                    break;
            }
            if (g.SubjectMissing) lines.Add(t.AlertSubjectGone);
            if (Fmt.IsSet(g.FrozenUtc)) lines.Add(t.Time(Fmt.LocalTime(g.FrozenUtc)));
            return new FreezeAlertView(
                g.Group, g.Kind, t.AlertTitle, lines, warning,
                new ViewAction(Actions.Close, blockText, NeedsUac: false),
                g.SubjectMissing ? null : new ViewAction(Actions.Allow, allowText, NeedsUac: true),
                DetailsOf(g, t));
        }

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
