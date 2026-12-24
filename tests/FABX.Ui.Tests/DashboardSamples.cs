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
            "offline" => DashboardView.From(null, false, t.NotRunning, t, Now, Version),
            "update" => DashboardView.From(Status("protected"), true, t.NotRunning, t, Now, Version, Update(t, _ => { })),
            // The longest there is: something frozen and an update that did not go in.
            "update-failed" => DashboardView.From(Status("attention"), true, t.NotRunning, t, Now, Version, Update(t, w => { w.Begin(); w.Failed(UpdateFailure.Install, 1603); })),
            _ => DashboardView.From(Status(name), true, t.NotRunning, t, Now, Version),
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
