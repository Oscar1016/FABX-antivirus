using System.Linq;
using Fabx.Core.Engine;
using Fabx.Core.Localization;
using Fabx.Core.State;

namespace Fabx.Ui
{
    /// <summary>The cells of each list in the history window.</summary>
    public static class HistoryRows
    {
        /// <summary>For the export: date, what happened, program, resource.</summary>
        public static string[] Entry(HistoryEntry e, Texts t) => new[]
        {
            Fmt.LocalDateTime(e.TimeUtc),
            Fmt.OrDash(What(e, t)),
            Fmt.OrDash(e.ImagePath),
            Fmt.OrDash(e.Resource),
        };

        /// <summary>The reason in the user's language; the verdict when the line has none.</summary>
        internal static string What(HistoryEntry e, Texts t)
        {
            var reason = t.Reason(e.Code, e.Args, e.Reason);
            return string.IsNullOrWhiteSpace(reason) ? e.Verdict : reason;
        }

        /// <summary>A row of a list: the cells shown and the tooltip.</summary>
        public sealed record ListRow(Cell[] Cells, string? ToolTip);

        /// <summary>
        /// Date, program, what happened and what FABX did. The tooltip has the whole sentence, the program's path and the file it touched; the
        /// export too (<see cref="Entry"/>).
        /// </summary>
        public static ListRow EntryForList(HistoryEntry e, Texts t)
        {
            var whole = new[] { Fmt.Sentence(Fmt.Visible(What(e, t))), Fmt.Visible(e.ImagePath), Fmt.Visible(e.Resource) };
            return new ListRow(
                new[] { new Cell(Fmt.LocalDateTime(e.TimeUtc), Tone.Muted), new Cell(Program(e)), new Cell(Short(e, t)), Result(e, t) },
                string.Join("\n", whole.Where(text => !string.IsNullOrWhiteSpace(text))));
        }

        /// <summary>The file name of the program; FABX itself when the line is about its own work.</summary>
        internal static string Program(HistoryEntry e) => string.IsNullOrWhiteSpace(e.ImagePath) ? ThemedForm.Caption : Fmt.FileName(e.ImagePath);

        /// <summary>
        /// What happened in few words: who and what FABX did are said in the columns next to it, so the signer and "it is not frozen" are left
        /// out of the warnings about signed programs.
        /// </summary>
        internal static string Short(HistoryEntry e, Texts t)
        {
            var (code, args) = (e.Code, e.Args);
            if (args is { Length: 2 } && code == Reasons.SignedDecoy.Code) (code, args) = (Reasons.DecoyOpened.Code, new[] { args[1] });
            else if (args is { Length: 2 } && code == Reasons.SignedGuarded.Code) (code, args) = (Reasons.GuardedRead.Code, new[] { args[1] });
            var reason = t.Reason(code, args, e.Reason);
            return Fmt.OrDash(Fmt.Sentence(string.IsNullOrWhiteSpace(reason) ? e.Verdict : reason));
        }

        /// <summary>What FABX did about it; empty for what is only written down.</summary>
        internal static Cell Result(HistoryEntry e, Texts t) => e.Verdict switch
        {
            nameof(Verdict.Freeze) => new Cell(e.Code == Reasons.NotFrozen.Code ? t.ResultNotFrozen : t.ResultFrozen, Tone.Danger),
            nameof(Verdict.AlertOnly) => new Cell(e.Code == Reasons.ThiefWoken.Code || e.Code == Reasons.ThiefWokenQuarantined.Code ? t.ResultClosed : t.ResultOnlyWarned, Tone.Muted),
            _ => new Cell("", Tone.Muted),
        };

        /// <summary>Whether the user was told about it. The children frozen with a program are part of the same alert.</summary>
        internal static bool IsAlert(HistoryEntry e) =>
            e.Verdict is nameof(Verdict.Freeze) or nameof(Verdict.AlertOnly) && e.Code != Reasons.ChildOfFrozen.Code;

        /// <summary>A program without internet: name, path, since when.</summary>
        public static ListRow Blocked(BlockedProgramView b) => new(
            new[] { new Cell(Fmt.FileName(b.ImagePath)), new Cell(Fmt.OrDash(b.ImagePath)), new Cell(Fmt.IsSet(b.SinceUtc) ? Fmt.LocalDateTime(b.SinceUtc) : Texts.Dash, Tone.Muted) },
            Fmt.OrDash(b.ImagePath));

        /// <summary>Program and what for, kind, date.</summary>
        public static Cell[] Approval(ApprovalView a, Texts t)
        {
            var kind = a.Kind switch { ApprovalKind.Network => t.ApprovalNetwork, ApprovalKind.AdminRun => t.ApprovalAdminRun, _ => t.ApprovalResource };
            string detail;
            if (!string.IsNullOrWhiteSpace(a.Folder)) detail = t.FolderTag + " " + Fmt.Visible(a.Folder);
            else if (!string.IsNullOrWhiteSpace(a.ExeName)) detail = string.IsNullOrWhiteSpace(a.Signer) ? Fmt.Visible(a.ExeName) : Fmt.Visible(a.ExeName) + " (" + Fmt.Visible(a.Signer) + ")";
            else if (!string.IsNullOrWhiteSpace(a.Sha256)) detail = t.LabelHash + " " + Fmt.Visible(a.Sha256);
            else detail = Texts.Dash;
            if (!string.IsNullOrWhiteSpace(a.Resource)) detail += " → " + Fmt.Visible(a.Resource);
            return new[] { new Cell(detail), new Cell(kind), new Cell(Fmt.IsSet(a.CreatedUtc) ? Fmt.LocalDateTime(a.CreatedUtc) : Texts.Dash, Tone.Muted) };
        }

    }
}
