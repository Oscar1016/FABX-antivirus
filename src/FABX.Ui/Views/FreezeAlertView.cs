using System.Collections.Generic;
using System.Text;
using Fabx.Core.Engine;
using Fabx.Core.State;

namespace Fabx.Ui
{
    /// <summary>What the big alert for a frozen group shows (diseno 5.4 and 5.6). Pure: no windows.</summary>
    public sealed record FreezeAlertView(
        string GroupId,
        FreezeKind Kind,
        string Title,
        IReadOnlyList<string> Lines,
        string? Warning,
        ViewAction Block,
        ViewAction Allow,
        string Details)
    {
        public static FreezeAlertView From(FrozenGroupView g, Texts t)
        {
            var culprit = g.Culprit ?? new MemberView();
            var name = Fmt.FileName(culprit.ImagePath);
            // A browser driven through debugging is the victim: the program to judge is the one that launched it.
            var subject = g.Kind == FreezeKind.BrowserDebug && g.Launcher != null ? g.Launcher : culprit;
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
                    lines.Add(t.QuarantinedChild(Fmt.FileName(g.Launcher?.ImagePath), name));
                    blockText = t.Close;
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
            if (Fmt.IsSet(g.FrozenUtc)) lines.Add(t.Time(Fmt.LocalTime(g.FrozenUtc)));
            return new FreezeAlertView(
                g.Group, g.Kind, t.AlertTitle, lines, warning,
                new ViewAction(Actions.Close, blockText, NeedsUac: false),
                new ViewAction(Actions.Allow, allowText, NeedsUac: true),
                DetailsOf(g, t));
        }

        private static string DetailsOf(FrozenGroupView g, Texts t)
        {
            var sb = new StringBuilder();
            sb.Append(t.ReasonLabel).Append(": ").Append(Fmt.OrDash(g.Reason)).Append("\r\n");
            var members = new List<MemberView>();
            if (g.Culprit != null) members.Add(g.Culprit);
            if (g.Launcher != null) members.Add(g.Launcher);
            foreach (var m in g.Members) members.Add(m);
            sb.Append("\r\n").Append(t.MembersLabel).Append(":\r\n");
            foreach (var m in members)
            {
                sb.Append("- ").Append(Fmt.FileName(m.ImagePath)).Append("  (PID ").Append(m.Pid).Append(", ").Append(m.Role).Append(")\r\n");
                sb.Append("    ").Append(t.LabelPath).Append(": ").Append(Fmt.OrDash(m.ImagePath)).Append("\r\n");
                sb.Append("    ").Append(t.LabelSigner).Append(": ").Append(Fmt.Signer(m, t)).Append("\r\n");
                sb.Append("    ").Append(t.LabelHash).Append(": ").Append(Fmt.OrDash(m.Sha256)).Append("\r\n");
                if (!string.IsNullOrWhiteSpace(m.Reason)) sb.Append("    ").Append(t.ReasonLabel).Append(": ").Append(Fmt.Visible(m.Reason)).Append("\r\n");
            }
            return sb.ToString();
        }
    }
}
