using System;
using System.Collections.Generic;
using System.Linq;
using Fabx.Core.Engine;
using Fabx.Core.Localization;

namespace Fabx.Ui.Tests
{
    /// <summary>Invented statuses for the main window's tests and gallery.</summary>
    internal static class DashboardSamples
    {
        public static readonly DateTime Now = new(2026, 12, 8, 18, 0, 0, DateTimeKind.Utc);

        public static readonly string[] Names = { "protected", "attention", "offline", "update", "update-failed" };

        /// <summary>A few days of history, oldest first: a thief caught, two warnings and what FABX writes down for itself.</summary>
        public static List<HistoryEntry> History() => new()
        {
            Entry(-3000, Verdict.LogOnly, Reasons.DecoyCreated.With("cartera Exodus"), null),
            Entry(-2990, Verdict.LogOnly, Reasons.UpdateNoticesOn.With(), null),
            Entry(-1500, Verdict.AlertOnly, Reasons.SignedDecoy.With("Acme Software", "cartera Exodus"), @"C:\Program Files\Acme\Backup.exe"),
            Entry(-600, Verdict.LogOnly, Reasons.FileEventsLost.With(1240), null),
            Entry(-40, Verdict.LogOnly, Reasons.UnsignedStart.With(), @"C:\Users\ana\Downloads\Hack Launcher.exe"),
            Entry(-18, Verdict.Freeze, Reasons.DecoyOpened.With("contraseñas de Chromium"), @"C:\Users\ana\Downloads\Hack Launcher.exe", @"C:\Users\ana\AppData\Local\Chromium\User Data\Default\Login Data"),
            Entry(-18, Verdict.Freeze, Reasons.ChildOfFrozen.With(), @"C:\Windows\System32\conhost.exe"),
            Entry(-7, Verdict.AlertOnly, Reasons.SignedGuarded.With("Acme Software", "contraseñas de Chrome"), @"C:\Program Files\Acme\Backup.exe", @"C:\Users\ana\AppData\Local\Google\Chrome\User Data\Default\Login Data"),
        };

        private static HistoryEntry Entry(int minutes, Verdict verdict, ReasonText reason, string? path, string? resource = null) =>
            new() { TimeUtc = Now.AddMinutes(minutes), Verdict = verdict.ToString(), Reason = reason.Es, Code = reason.Code, Args = reason.Args, ImagePath = path, Resource = resource };

        public static List<ApprovalView> Approvals() => new()
        {
            new ApprovalView { Id = "a1", Kind = Fabx.Core.State.ApprovalKind.Resource, ExeName = "Tool.exe", Signer = "Acme Software", Resource = "contraseñas de Chrome", CreatedUtc = Now.AddDays(-1) },
            new ApprovalView { Id = "a2", Kind = Fabx.Core.State.ApprovalKind.Resource, Sha256 = "9F2C41D7A0B35E86C1D4F7A92B6E03C85A17D4E9B2F60C38A1D5E7F94B20C6A3", CreatedUtc = Now.AddDays(-2) },
        };

        public static List<BlockedProgramView> Blocked() => new()
        {
            new BlockedProgramView { ImagePath = @"C:\Users\ana\Downloads\Hack Launcher.exe", Sha256 = "9F2C41D7A0B35E86C1D4F7A92B6E03C85A17D4E9B2F60C38A1D5E7F94B20C6A3", SinceUtc = Now.AddMinutes(-17) },
        };

        public static List<AlertView> Alerts(int count) => Enumerable.Range(0, count).Select(i =>
        {
            var reason = i % 2 == 0
                ? Reasons.SignedGuarded.With("Acme Backup", "contraseñas de Chrome")
                : Reasons.SignedDecoy.With("Acme Backup", "cartera Exodus");
            return new AlertView { Seq = i + 1, TimeUtc = Now.AddMinutes(-(count - i) * 7), Reason = reason.Es, Code = reason.Code, Args = reason.Args };
        }).ToList();

        public static EngineStatus Status(string name)
        {
            var status = new EngineStatus
            {
                Decoys = 9,
                GuardedFiles = 14,
                FreezingEnabled = true,
                RecentAlerts = Alerts(4),
            };
            if (name == "attention")
                status.Frozen.Add(new FrozenGroupView { Group = "g1", Culprit = new MemberView { ImagePath = @"C:\Users\ana\Downloads\Hack.exe" } });
            return status;
        }

        /// <summary>The version being built (the gallery's footer follows it).</summary>
        private static string Version => typeof(DashboardSamples).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>().Single(a => a.Key == "ExpectedVersion").Value ?? "";

        public static DashboardView View(string name, Texts t) => name switch
        {
            "offline" => DashboardView.From(null, false, t.NotRunning, null, t, Now, Version),
            "update" => DashboardView.From(Status("protected"), true, t.NotRunning, History(), t, Now, Version, Update(t, _ => { })),
            // The longest there is: something frozen and an update that did not go in.
            "update-failed" => DashboardView.From(Status("attention"), true, t.NotRunning, History(), t, Now, Version, Update(t, w => { w.Begin(); w.Failed(UpdateFailure.Install, 1603); })),
            _ => DashboardView.From(Status(name), true, t.NotRunning, History(), t, Now, Version),
        };

        public static UpdateView Update(Texts t, Action<UpdateWatch> then)
        {
            var watch = new UpdateWatch("1.2.3", Now);
            watch.Answered(new Version(1, 3, 0), Now);
            then(watch);
            return UpdateView.From(watch, t)!;
        }
    }
}
