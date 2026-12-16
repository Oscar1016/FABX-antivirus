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

        public static readonly string[] Names = { "protected", "learning", "attention", "propose", "offline" };

        public static List<AlertView> Alerts(int count) => Enumerable.Range(0, count).Select(i => new AlertView
        {
            Seq = i + 1,
            TimeUtc = Now.AddMinutes(-(count - i) * 7),
            Reason = i % 2 == 0 ? "Abrió el cebo de contraseñas de Chrome." : "Programa nuevo sin firmar: sin internet (Updater.exe).",
        }).ToList();

        public static EngineStatus Status(string name)
        {
            var status = new EngineStatus
            {
                Decoys = 9, GuardedFiles = 14, FreezingEnabled = true, Learning = false,
                LearningEndsUtc = Now.AddDays(-3), RecentAlerts = Alerts(4),
            };
            status.WithoutInternet.Add(new NetworkNoticeView { Id = "n0", ImagePath = @"C:\Users\ana\Downloads\Tool.exe", Enforced = true });
            switch (name)
            {
                case "learning":
                    status.Learning = true; status.FreezingEnabled = false; status.LearningEndsUtc = Now.AddDays(1.4);
                    status.WithoutInternet[0].Dismissed = true;
                    break;
                case "attention":
                    status.Frozen.Add(new FrozenGroupView { Group = "g1", Culprit = new MemberView { ImagePath = @"C:\Users\ana\Downloads\Hack.exe" } });
                    break;
                case "propose":
                    status.FreezingEnabled = false; status.ProposeFreezing = true;
                    status.WithoutInternet[0].Dismissed = true;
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
