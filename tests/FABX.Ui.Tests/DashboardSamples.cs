using System;
using System.Collections.Generic;
using System.Linq;
using Fabx.Core.Engine;

namespace Fabx.Ui.Tests
{
    /// <summary>Invented statuses for the main window's tests and gallery.</summary>
    internal static class DashboardSamples
    {
        public static readonly DateTime Now = new(2026, 12, 8, 18, 0, 0, DateTimeKind.Utc);

        public static readonly string[] Names = { "protected", "attention", "offline" };

        public static List<AlertView> Alerts(int count) => Enumerable.Range(0, count).Select(i => new AlertView
        {
            Seq = i + 1,
            TimeUtc = Now.AddMinutes(-(count - i) * 7),
            Reason = i % 2 == 0 ? "Un programa firmado (Acme Backup) leyó contraseñas de Chrome; no se congela." : "Un programa firmado (Acme Backup) abrió un cebo: cartera Exodus; no se congela.",
        }).ToList();

        public static EngineStatus Status(string name)
        {
            var status = new EngineStatus
            {
                Decoys = 9, GuardedFiles = 14, FreezingEnabled = true, RecentAlerts = Alerts(4),
            };
            status.WithoutInternet.Add(new NetworkNoticeView { Id = "n0", ImagePath = @"C:\Users\ana\Downloads\Tool.exe", Enforced = true });
            switch (name)
            {
                case "attention":
                    status.Frozen.Add(new FrozenGroupView { Group = "g1", Culprit = new MemberView { ImagePath = @"C:\Users\ana\Downloads\Hack.exe" } });
                    break;
                case "protected":
                    status.WithoutInternet[0].Dismissed = true;
                    break;
            }
            if (name == "attention") status.WithoutInternet[0].Dismissed = false;
            return status;
        }

        /// <summary>The version being built (the gallery's footer follows it).</summary>
        private static string Version => typeof(DashboardSamples).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>().Single(a => a.Key == "ExpectedVersion").Value ?? "";

        public static DashboardView View(string name, Texts t) => name == "offline"
            ? DashboardView.From(null, false, t.NotRunning, t, Now, Version)
            : DashboardView.From(Status(name), true, t.NotRunning, t, Now, Version);
    }
}
