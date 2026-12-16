using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Fabx.Core.Engine;

namespace Fabx.Ui
{
    public enum DashboardLevel { Protected, Learning, Attention, Offline }

    public enum DashboardCardKind { Decoys, RealFiles, Internet, Freezing }

    public enum ChipTone { Good, Warn, Muted }

    /// <summary>The ids the main window hands back through <c>Chosen</c>.</summary>
    public static class DashboardActions
    {
        public const string Review = "review";
        public const string EnableFreezing = "enable-freezing";
        public const string Notices = "notices";
        public const string History = "history";
    }

    public sealed record DashboardCard(DashboardCardKind Kind, string Title, string Value, string Detail, string Chip, ChipTone ChipTone, string? ActionText, string? ActionId);

    public sealed record RecentRow(string TimeText, string Text);

    /// <summary>What the main window shows: the status header, the four cards and the latest alerts. Pure data; no WinForms.</summary>
    public sealed class DashboardView
    {
        public const int MaxRecent = 6;

        public DashboardLevel Level { get; private init; }
        public string Headline { get; private init; } = "";
        public string Detail { get; private init; } = "";
        public string? ActionText { get; private init; }
        public string? ActionId { get; private init; }
        public IReadOnlyList<DashboardCard> Cards { get; private init; } = Array.Empty<DashboardCard>();
        public IReadOnlyList<RecentRow> Recent { get; private init; } = Array.Empty<RecentRow>();
        public string Footer { get; private init; } = "";

        public static DashboardView From(EngineStatus? status, bool online, string offlineText, Texts t, DateTime nowUtc, string version)
        {
            var footer = t.DashFooter(version);
            if (status == null || !online)
            {
                return new DashboardView
                {
                    Level = DashboardLevel.Offline,
                    Headline = t.DashOfflineHeadline,
                    // The tray's reason, unless it only repeats the headline (the service is simply not running).
                    Detail = offlineText.Length == 0 || offlineText == t.DashOfflineHeadline || offlineText == t.NotRunning ? t.DashOfflineDetail : offlineText,
                    Cards = new[]
                    {
                        Offline(DashboardCardKind.Decoys, t.CardDecoys, t.CardDecoysDetail, t),
                        Offline(DashboardCardKind.RealFiles, t.CardFiles, t.CardFilesDetail, t),
                        Offline(DashboardCardKind.Internet, t.CardInternet, t.CardInternetDetail, t),
                        Offline(DashboardCardKind.Freezing, t.CardFreezing, t.CardFreezingDetailOn, t),
                    },
                    Footer = footer,
                };
            }

            var frozen = status.Frozen.Count;
            var notices = status.WithoutInternet.Count(n => !n.Dismissed);
            DashboardLevel level;
            string headline, detail;
            string? actionText = null, actionId = null;
            if (frozen + notices > 0)
            {
                level = DashboardLevel.Attention;
                headline = t.DashAttentionHeadline;
                detail = t.DashAttentionDetail(frozen, notices);
                actionText = t.DashReview;
                actionId = DashboardActions.Review;
            }
            else if (status.ProposeFreezing)
            {
                level = DashboardLevel.Attention;
                headline = t.DashProposeHeadline;
                detail = t.DashProposeDetail;
                actionText = t.DashEnable;
                actionId = DashboardActions.EnableFreezing;
            }
            else if (status.Learning)
            {
                level = DashboardLevel.Learning;
                headline = t.DashLearningHeadline;
                detail = t.DashLearningDetail(DaysLeft(status, nowUtc));
            }
            else
            {
                level = DashboardLevel.Protected;
                headline = t.DashProtectedHeadline;
                detail = t.DashProtectedDetail;
            }

            var chip = status.Learning ? t.ChipWarnsOnly : t.ChipOn;
            var chipTone = status.Learning ? ChipTone.Warn : ChipTone.Good;
            var freezing = status.FreezingEnabled
                ? new DashboardCard(DashboardCardKind.Freezing, t.CardFreezing, t.CardFreezingOn, t.CardFreezingDetailOn, t.ChipOn, ChipTone.Good, null, null)
                : status.Learning
                    ? new DashboardCard(DashboardCardKind.Freezing, t.CardFreezing, t.CardFreezingLearning, t.DashFreezingLearningDetail(DaysLeft(status, nowUtc)), t.ChipLearning, ChipTone.Warn, null, null)
                    : new DashboardCard(DashboardCardKind.Freezing, t.CardFreezing, t.CardFreezingOff, t.CardFreezingDetailOff, t.ChipOff, ChipTone.Muted,
                        status.ProposeFreezing ? t.DashEnable : null, status.ProposeFreezing ? DashboardActions.EnableFreezing : null);

            var today = nowUtc.ToLocalTime().Date;
            var recent = status.RecentAlerts.AsEnumerable().Reverse().Take(MaxRecent)
                .Select(a => new RecentRow(TimeText(a.TimeUtc, today), Fmt.Visible(a.Reason)))
                .ToList();

            return new DashboardView
            {
                Level = level,
                Headline = headline,
                Detail = detail,
                ActionText = actionText,
                ActionId = actionId,
                Cards = new[]
                {
                    new DashboardCard(DashboardCardKind.Decoys, t.CardDecoys, t.CardDecoysValue(status.Decoys), t.CardDecoysDetail, chip, chipTone, null, null),
                    new DashboardCard(DashboardCardKind.RealFiles, t.CardFiles, t.CardFilesValue(status.GuardedFiles), t.CardFilesDetail, chip, chipTone, null, null),
                    new DashboardCard(DashboardCardKind.Internet, t.CardInternet, t.CardInternetValue(status.WithoutInternet.Count(w => w.Enforced)), t.CardInternetDetail,
                        t.ChipOn, ChipTone.Good, t.CardSee, DashboardActions.Notices),
                    freezing,
                },
                Recent = recent,
                Footer = footer,
            };
        }

        private static DashboardCard Offline(DashboardCardKind kind, string title, string detail, Texts t) =>
            new(kind, title, Texts.Dash, detail, t.ChipNoData, ChipTone.Muted, null, null);

        /// <summary>Whole days left of the learning period, at least 1 (the last day still counts).</summary>
        private static int DaysLeft(EngineStatus status, DateTime nowUtc) =>
            Math.Max(1, (int)Math.Ceiling((status.LearningEndsUtc - nowUtc).TotalDays));

        private static string TimeText(DateTime utc, DateTime localToday)
        {
            var local = utc.ToLocalTime();
            return local.ToString(local.Date == localToday ? "HH:mm" : "dd/MM HH:mm", CultureInfo.InvariantCulture);
        }
    }
}
