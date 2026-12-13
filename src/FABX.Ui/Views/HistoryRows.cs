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

        /// <summary>A row of a list: the cells shown and the tooltip (the full path of the program, when it has one).</summary>
        public sealed record ListRow(string[] Cells, string? ToolTip);

        /// <summary>The history list shows the program's file name; the whole path is the tooltip. The export keeps the whole path (<see cref="Entry"/>).</summary>
        public static ListRow EntryForList(HistoryEntry e)
        {
            var cells = Entry(e);
            cells[2] = Fmt.FileName(e.ImagePath);
            return new ListRow(cells, string.IsNullOrWhiteSpace(e.ImagePath) ? null : Fmt.Visible(e.ImagePath));
        }

        /// <summary>Type, detail, date.</summary>
        public static string[] Approval(ApprovalView a, Texts t)
        {
            var kind = a.Kind switch { ApprovalKind.Network => t.ApprovalNetwork, ApprovalKind.AdminRun => t.ApprovalAdminRun, _ => t.ApprovalResource };
            string detail;
            if (!string.IsNullOrWhiteSpace(a.Folder)) detail = t.FolderTag + " " + Fmt.Visible(a.Folder);
            else if (!string.IsNullOrWhiteSpace(a.ExeName)) detail = string.IsNullOrWhiteSpace(a.Signer) ? Fmt.Visible(a.ExeName) : Fmt.Visible(a.ExeName) + " (" + Fmt.Visible(a.Signer) + ")";
            else if (!string.IsNullOrWhiteSpace(a.Sha256)) detail = t.LabelHash + " " + Fmt.Visible(a.Sha256);
            else detail = Texts.Dash;
            if (!string.IsNullOrWhiteSpace(a.Resource)) detail += " → " + Fmt.Visible(a.Resource);
            return new[] { kind, detail, Fmt.IsSet(a.CreatedUtc) ? Fmt.LocalDateTime(a.CreatedUtc) : Texts.Dash };
        }

        /// <summary>Program (file name), state, date.</summary>
        public static string[] Notice(NetworkNoticeView n, Texts t) => new[]
        {
            Fmt.FileName(n.ImagePath),
            n.Enforced ? t.BlockedTag : t.StillHasInternetTag,
            Fmt.IsSet(n.TimeUtc) ? Fmt.LocalDateTime(n.TimeUtc) : Texts.Dash,
        };
    }
}
