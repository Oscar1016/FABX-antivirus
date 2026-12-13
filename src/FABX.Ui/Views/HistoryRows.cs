using Fabx.Core.Engine;
using Fabx.Core.State;

namespace Fabx.Ui
{
    /// <summary>The cells of each list in the history window.</summary>
    public static class HistoryRows
    {
        /// <summary>Date, what happened, program, resource.</summary>
        public static string[] Entry(HistoryEntry e) => new[]
        {
            Fmt.LocalDateTime(e.TimeUtc),
            Fmt.OrDash(string.IsNullOrWhiteSpace(e.Reason) ? e.Verdict : e.Reason),
            Fmt.OrDash(e.ImagePath),
            Fmt.OrDash(e.Resource),
        };

        /// <summary>Type, detail, date.</summary>
        public static string[] Approval(ApprovalView a, Texts t)
        {
            var kind = a.Kind switch { ApprovalKind.Network => t.ApprovalNetwork, ApprovalKind.AdminRun => t.ApprovalAdminRun, _ => t.ApprovalResource };
            string detail;
            if (!string.IsNullOrWhiteSpace(a.Folder)) detail = t.FolderTag + " " + a.Folder;
            else if (!string.IsNullOrWhiteSpace(a.ExeName)) detail = string.IsNullOrWhiteSpace(a.Signer) ? a.ExeName! : a.ExeName + " (" + a.Signer + ")";
            else if (!string.IsNullOrWhiteSpace(a.Sha256)) detail = t.LabelHash + " " + a.Sha256;
            else detail = Texts.Dash;
            if (!string.IsNullOrWhiteSpace(a.Resource)) detail += " → " + a.Resource;
            return new[] { kind, detail, Fmt.IsSet(a.CreatedUtc) ? Fmt.LocalDateTime(a.CreatedUtc) : Texts.Dash };
        }

        /// <summary>Program, state, date.</summary>
        public static string[] Notice(NetworkNoticeView n, Texts t) => new[]
        {
            Fmt.OrDash(n.ImagePath),
            n.Enforced ? t.BlockedTag : t.StillHasInternetTag,
            Fmt.IsSet(n.TimeUtc) ? Fmt.LocalDateTime(n.TimeUtc) : Texts.Dash,
        };
    }
}
