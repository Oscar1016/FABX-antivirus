using System;
using System.Collections.Generic;
using System.Linq;
using Fabx.Core.Engine;
using EngineAlert = Fabx.Core.Engine.AlertView;

namespace Fabx.Ui
{
    public enum TrayIconState { Normal, Attention, Offline }

    /// <summary>What changed between two statuses: the icon, and which items are new (open a window, show a toast).</summary>
    public sealed class TrayUpdate
    {
        public TrayIconState Icon { get; init; }
        public IReadOnlyList<FrozenGroupView> NewGroups { get; init; } = Array.Empty<FrozenGroupView>();
        public IReadOnlyList<NetworkNoticeView> NewNotices { get; init; } = Array.Empty<NetworkNoticeView>();
        public IReadOnlyList<EngineAlert> NewAlerts { get; init; } = Array.Empty<EngineAlert>();
        /// <summary>The learning period just ended and freezing is not on: ask the user once.</summary>
        public bool ProposeFreezing { get; init; }
        /// <summary>The proposal is pending and not snoozed (a level, not an edge): the tray asks again when a snooze runs out.</summary>
        public bool ProposalActive { get; init; }
    }

    /// <summary>The tray's decisions without windows, so they can be tested.</summary>
    public static class TrayState
    {
        /// <summary>
        /// <paramref name="previous"/> is the last status that was seen (null before the first one); <paramref name="current"/> is null
        /// when the service cannot be reached. Items are new by id (groups; notices that are not dismissed) and alerts by
        /// <see cref="EngineAlert.Seq"/> above the last seen one. On the first status, pending groups and notices count as new
        /// (they wait for a decision) but old alerts do not. A notice that turns dismissed is never new again. With a
        /// <paramref name="sessionId"/>, items of another Windows session are left to that session's tray (items of unknown
        /// session, -1, are shown everywhere). A new <see cref="EngineStatus.EngineId"/> means the service restarted: its alert
        /// numbers start again, so every alert it lists is new. While <paramref name="freezingProposalSnoozed"/> ("Más tarde"), the
        /// proposal to turn freezing on does not by itself turn the icon to attention.
        /// </summary>
        public static TrayUpdate Next(EngineStatus? previous, EngineStatus? current, int sessionId = -1, bool freezingProposalSnoozed = false)
        {
            if (current == null) return new TrayUpdate { Icon = TrayIconState.Offline };

            // Another engine (the service restarted): what it lists is new to this tray even if an id was seen before (a closed alert reopens).
            var seen = previous != null && previous.EngineId == current.EngineId ? previous : null;
            var knownGroups = new HashSet<string>(seen?.Frozen.Select(g => g.Group) ?? Enumerable.Empty<string>());
            var knownNotices = new HashSet<string>(seen?.WithoutInternet.Select(n => n.Id) ?? Enumerable.Empty<string>());
            var attention = current.Frozen.Count > 0 || current.WithoutInternet.Any(n => !n.Dismissed) || (current.ProposeFreezing && !freezingProposalSnoozed);

            return new TrayUpdate
            {
                Icon = attention ? TrayIconState.Attention : TrayIconState.Normal,
                NewGroups = current.Frozen.Where(g => !knownGroups.Contains(g.Group) && Mine(g.SessionId, sessionId)).ToList(),
                NewNotices = current.WithoutInternet.Where(n => !n.Dismissed && !knownNotices.Contains(n.Id) && Mine(n.SessionId, sessionId)).ToList(),
                NewAlerts = NewAlertsOf(previous, current).Where(a => Mine(a.SessionId, sessionId)).ToList(),
                ProposeFreezing = current.ProposeFreezing && !freezingProposalSnoozed && !(previous?.ProposeFreezing ?? false),
                ProposalActive = current.ProposeFreezing && !freezingProposalSnoozed,
            };
        }

        private static IEnumerable<EngineAlert> NewAlertsOf(EngineStatus? previous, EngineStatus current)
        {
            if (previous == null) return Enumerable.Empty<EngineAlert>();
            // Another engine (the service restarted): its numbers start again, so everything it lists happened after we last looked.
            if (previous.EngineId != current.EngineId) return current.RecentAlerts;
            var lastSeen = previous.RecentAlerts.Count == 0 ? long.MinValue : previous.RecentAlerts.Max(a => a.Seq);
            return current.RecentAlerts.Where(a => a.Seq > lastSeen);
        }

        private static bool Mine(int itemSession, int mySession) => mySession < 0 || itemSession < 0 || itemSession == mySession;
    }

    /// <summary>One toast for the alerts of a window of time: the first one, plus "y N avisos más".</summary>
    public sealed class AlertBatch
    {
        public AlertBatch(EngineAlert alert, int more) { Alert = alert; More = more; }
        public EngineAlert Alert { get; }
        public int More { get; }

        public string Text(Texts t) => More > 0 ? Fmt.Visible(Alert.Reason) + "\n" + t.MoreAlerts(More) : Fmt.Visible(Alert.Reason);

        /// <summary>The file name of the program that did it (safe to show); empty when the alert has none.</summary>
        public string ProgramName => string.IsNullOrWhiteSpace(Alert.ImagePath) ? "" : Fmt.FileName(Alert.ImagePath);
    }

    /// <summary>At most one alert toast every 10 seconds; what arrives meanwhile is counted. Not thread-safe: use it from the UI thread.</summary>
    public sealed class AlertBatcher
    {
        public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(10);

        private readonly TimeSpan _interval;
        private readonly List<EngineAlert> _pending = new();
        private DateTime? _lastShownUtc;

        public AlertBatcher(TimeSpan? interval = null) { _interval = interval ?? DefaultInterval; }

        public void Add(EngineAlert alert) => _pending.Add(alert);

        /// <summary>When the next toast may appear (null when nothing waits); a past value means "now".</summary>
        public DateTime? NextDueUtc => _pending.Count == 0 ? null : _lastShownUtc is { } last ? last + _interval : DateTime.MinValue;

        /// <summary>The toast to show now, or null.</summary>
        public AlertBatch? Poll(DateTime nowUtc)
        {
            if (_pending.Count == 0) return null;
            if (_lastShownUtc is { } last && nowUtc < last + _interval) return null;
            var batch = new AlertBatch(_pending[0], _pending.Count - 1);
            _pending.Clear();
            _lastShownUtc = nowUtc;
            return batch;
        }
    }
}
