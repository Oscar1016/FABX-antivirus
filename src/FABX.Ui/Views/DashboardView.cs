using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Fabx.Core.Engine;

namespace Fabx.Ui
{
    public enum DashboardLevel { Protected, Attention, Offline }

    /// <summary>The ids the main window hands back through <c>Chosen</c> (and <see cref="Actions.RemoveApproval"/>).</summary>
    public static class DashboardActions
    {
        public const string Review = "review";
        public const string Update = Actions.Update;
        /// <summary>The user pressed the box of the notices about new versions.</summary>
        public const string Notices = "notices";
    }

    /// <summary>What the main window shows, except the lists of the history and the approvals. Pure data; no WinForms.</summary>
    public sealed class DashboardView
    {
        public const int MaxRecent = 5;

        public DashboardLevel Level { get; private init; }
        public string Headline { get; private init; } = "";
        public string Detail { get; private init; } = "";
        public string? ActionText { get; private init; }
        public string? ActionId { get; private init; }
        /// <summary>What FABX watches: name, what it is, how many.</summary>
        public IReadOnlyList<Cell[]> Watched { get; private init; } = Array.Empty<Cell[]>();
        /// <summary>The latest alerts, newest first: when, which program, what it did, what FABX did.</summary>
        public IReadOnlyList<Cell[]> Recent { get; private init; } = Array.Empty<Cell[]>();
        /// <summary>What to say when there are none.</summary>
        public string RecentEmpty { get; private init; } = "";
        public string Version { get; private init; } = "";
        /// <summary>The strip about a new version; null when there is none.</summary>
        public UpdateView? Update { get; private init; }
        /// <summary>Whether the user wants to hear about new versions; null while the service cannot say so.</summary>
        public bool? UpdateNotices { get; private init; }
        /// <summary>Why there is no service to ask for anything; null when there is one.</summary>
        public string? OfflineReason { get; private init; }

        /// <param name="history">The history, oldest first; null while it is not known: the alerts of the status stand in for it.</param>
        public static DashboardView From(EngineStatus? status, bool online, string offlineText, IReadOnlyList<HistoryEntry>? history, Texts t, DateTime nowUtc, string version, UpdateView? update = null)
        {
            if (!online) status = null;
            var frozen = status?.Frozen.Count ?? 0;
            var today = nowUtc.ToLocalTime().Date;
            var known = history ?? (status == null ? null : AlertsOf(status));
            Cell Count(string text) => status == null ? new Cell(t.NoData, Tone.Muted) : new Cell(text);
            return new DashboardView
            {
                Level = status == null ? DashboardLevel.Offline : frozen > 0 ? DashboardLevel.Attention : DashboardLevel.Protected,
                Headline = status == null ? t.DashOfflineHeadline : frozen > 0 ? t.DashFrozen(frozen) : t.DashProtectedHeadline,
                Detail = status != null ? frozen > 0 ? t.DashWaiting(frozen) : t.DashProtectedDetail
                    // The tray's reason, unless it only repeats the headline (the service is simply not running).
                    : offlineText.Length == 0 || offlineText == t.DashOfflineHeadline || offlineText == t.NotRunning ? t.DashOfflineDetail : offlineText,
                ActionText = frozen > 0 ? t.DashReview : null,
                ActionId = frozen > 0 ? DashboardActions.Review : null,
                Watched = new[]
                {
                    new[] { new Cell(t.WatchFiles), new Cell(t.WatchFilesDetail, Tone.Muted), Count(t.WatchFilesCount(status?.GuardedFiles ?? 0)) },
                    new[] { new Cell(t.WatchDecoys), new Cell(t.WatchDecoysDetail, Tone.Muted), Count(t.WatchDecoysCount(status?.Decoys ?? 0)) },
                    new[] { new Cell(t.WatchBrowsers), new Cell(t.WatchBrowsersDetail, Tone.Muted), Count(t.WatchBrowsersValue) },
                },
                Recent = known == null ? Array.Empty<Cell[]>() : known.Reverse().Where(HistoryRows.IsAlert).Take(MaxRecent).Select(e => Row(e, today, t)).ToList(),
                RecentEmpty = known == null ? t.NoData : t.RecentEmpty,
                Version = version,
                Update = update,
                UpdateNotices = status == null ? null : !status.UpdateNoticesOff,
                OfflineReason = status != null ? null : offlineText.Length == 0 ? t.NotRunning : offlineText,
            };
        }

        /// <summary>What a status says about the latest alerts: what is frozen now and what only warned, oldest first.</summary>
        private static IReadOnlyList<HistoryEntry> AlertsOf(EngineStatus status) =>
            status.Frozen.Select(g => new HistoryEntry { TimeUtc = g.FrozenUtc, Verdict = nameof(Verdict.Freeze), Reason = g.Reason, Code = g.Code, Args = g.Args, ImagePath = g.Culprit?.ImagePath })
                .Concat(status.RecentAlerts.Select(a => new HistoryEntry { TimeUtc = a.TimeUtc, Verdict = nameof(Verdict.AlertOnly), Reason = a.Reason, Code = a.Code, Args = a.Args, ImagePath = a.ImagePath }))
                .OrderBy(e => e.TimeUtc).ToList();

        private static Cell[] Row(HistoryEntry e, DateTime today, Texts t)
        {
            var local = e.TimeUtc.ToLocalTime();
            return new[]
            {
                new Cell(local.ToString(local.Date == today ? "HH:mm" : "dd/MM HH:mm", CultureInfo.InvariantCulture), Tone.Muted),
                new Cell(HistoryRows.Program(e)), new Cell(HistoryRows.Short(e, t)), HistoryRows.Result(e, t),
            };
        }
    }
}
