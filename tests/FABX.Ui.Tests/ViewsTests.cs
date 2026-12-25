using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Fabx.Core.Engine;
using Fabx.Core.State;
using Fabx.Core.Identity;
using Fabx.Core.Localization;
using Xunit;
using EngineAlert = Fabx.Core.Engine.AlertView;

namespace Fabx.Ui.Tests
{
    public class ViewsTests
    {
        private static readonly Texts Es = Texts.For(new CultureInfo("es"));
        private static readonly Texts En = Texts.For(new CultureInfo("en"));

        private static MemberView Member(string path, string? signer = null) => new() { Pid = 10, ImagePath = path, Signer = signer, Sha256 = "AB12", SignatureState = SignatureState.Unsigned };

        /// <summary>A group shaped like the engine's: <c>Members</c> holds every member, the culprit and the launcher included; a QuarantinedChild group has a Parent and no Launcher.</summary>
        private static FrozenGroupView Group(FreezeKind kind, string id = "g1", bool quarantines = true)
        {
            var g = new FrozenGroupView
            {
                Group = id,
                Kind = kind,
                Culprit = Member(@"C:\Users\Test\Downloads\Hack Launcher.exe"),
                Launcher = kind == FreezeKind.BrowserDebug ? Member(@"C:\Users\Test\Downloads\Parent.exe") : null,
                Parent = kind == FreezeKind.QuarantinedChild ? Member(@"C:\Users\Test\Downloads\Parent.exe") : null,
                Reason = "motivo del motor",
                ResourceLabel = "contraseñas de Chrome",
                FrozenUtc = new DateTime(2026, 12, 8, 17, 42, 7, DateTimeKind.Utc),
                QuarantinesFile = quarantines,
                CanRemember = true,
            };
            g.Culprit.Role = MemberRole.Culprit;
            g.Members.Add(g.Culprit);
            if (g.Launcher != null) { g.Launcher.Role = MemberRole.Launcher; g.Members.Add(g.Launcher); }
            return g;
        }

        private static string Fact(FreezeAlertView v, string name) => v.Facts.Single(f => f[0].Text == name)[1].Text;

        [Theory]
        [InlineData(FreezeKind.Decoy)]
        [InlineData(FreezeKind.GuardedFile)]
        [InlineData(FreezeKind.Other)]
        [InlineData(FreezeKind.BrowserDebug)]
        [InlineData(FreezeKind.AdminRun)]
        [InlineData(FreezeKind.QuarantinedChild)]
        public void Alert_view_per_kind_has_the_designed_buttons(FreezeKind kind)
        {
            var v = FreezeAlertView.From(Group(kind), Es);
            // The program to judge: the launcher of a browser, the program without internet that started a shell, else the culprit.
            var subject = kind is FreezeKind.BrowserDebug or FreezeKind.QuarantinedChild ? "Parent.exe" : "Hack Launcher.exe";
            Assert.Equal("He congelado " + subject, v.Title);
            Assert.Equal(@"C:\Users\Test\Downloads\" + subject, Fact(v, "Ruta"));
            Assert.Equal("Sin firmar", Fact(v, "Firma"));
            Assert.Equal("00:00:00".Length, Fact(v, "Hora").Length);
            Assert.Equal(Actions.Close, v.Block.Id);
            Assert.False(v.Block.NeedsUac);
            Assert.Equal(Actions.Allow, v.Allow!.Id);
            Assert.True(v.Allow.NeedsUac);
            var (block, allow) = kind switch
            {
                FreezeKind.BrowserDebug => ("Cerrar y poner en cuarentena", "Es mío (herramienta de programador)"),
                FreezeKind.AdminRun => ("Cerrarlo", "Confío"),
                FreezeKind.QuarantinedChild => ("Cerrar Parent.exe", "Dejarlo seguir"),
                _ => ("Cerrar y poner en cuarentena", "Es mío, dejarlo seguir"),
            };
            Assert.Equal(block, v.Block.Text);
            Assert.Equal(allow, v.Allow.Text);
            Assert.Equal(kind == FreezeKind.AdminRun ? Es.AdminWarning : null, v.Warning);
            Assert.Equal(kind == FreezeKind.BrowserDebug ? "Seguirán congelados hasta que decidas." : "Seguirá congelado hasta que decidas.", v.Message);
            Assert.StartsWith(kind switch
            {
                FreezeKind.Decoy => "Abrió un cebo: contraseñas de Chrome.",
                FreezeKind.GuardedFile => "Abrió un archivo tuyo: contraseñas de Chrome.",
                FreezeKind.AdminRun => "",
                FreezeKind.BrowserDebug => "Parent.exe abrió Hack Launcher.exe a escondidas",
                FreezeKind.QuarantinedChild => "Parent.exe (sin internet) intentó usar Hack Launcher.exe.",
                _ => "Motivo del motor",
            }, v.Why);
            foreach (var text in new[] { v.Message, v.Warning ?? "", v.Why, v.Wanted, subject, "Firma: Sin firmar." }) Assert.Contains(text, v.Spoken());
            Assert.Contains("motivo del motor", v.Details);
            Assert.Equal("g1", v.GroupId);
        }

        [Fact] // M1: the engine's Members already holds the culprit and the launcher
        public void Details_list_every_member_once()
        {
            foreach (var kind in new[] { FreezeKind.Decoy, FreezeKind.BrowserDebug, FreezeKind.QuarantinedChild })
            {
                var g = Group(kind);
                g.Members.Add(new MemberView { Pid = 77, ImagePath = @"C:\Windows\System32\conhost.exe", Role = MemberRole.Child });
                var details = FreezeAlertView.From(g, Es).Details;
                Assert.Equal(1, Count(details, "Hack Launcher.exe  (PID"));
                Assert.Equal(1, Count(details, "conhost.exe  (PID"));
                if (kind == FreezeKind.BrowserDebug) Assert.Equal(1, Count(details, "Parent.exe  (PID"));
                if (kind == FreezeKind.QuarantinedChild) Assert.Contains("Programa sin internet", details);   // the parent has its own section
            }
            static int Count(string text, string part) => (text.Length - text.Replace(part, "").Length) / part.Length;
        }

        [Fact] // I1: the alert names the program without internet, and never invents a launcher for it
        public void Quarantined_child_alert_without_a_known_parent_does_not_invent_one()
        {
            var g = Group(FreezeKind.QuarantinedChild);
            g.Parent = null;
            var v = FreezeAlertView.From(g, Es);
            Assert.Equal("He congelado Hack Launcher.exe", v.Title);
            Assert.DoesNotContain("Parent.exe", v.Spoken());
            Assert.Equal("Cerrar", v.Block.Text);
        }

        [Fact] // ledger T8: no "Es mío" and no UAC for a group whose subject is gone, and the alert says why
        public void A_group_whose_subject_is_gone_offers_only_close_and_says_why()
        {
            foreach (var kind in new[] { FreezeKind.Decoy, FreezeKind.AdminRun, FreezeKind.QuarantinedChild })
            {
                var g = Group(kind);
                g.SubjectMissing = true;
                var v = FreezeAlertView.From(g, Es);
                Assert.Null(v.Allow);
                Assert.Equal(Actions.Close, v.Block.Id);
                Assert.EndsWith(Es.AlertSubjectGone, v.Message);
                Assert.NotNull(FreezeAlertView.From(Group(kind), Es).Allow);
            }
        }

        [Fact]
        public void Close_without_file_quarantine_says_only_close()
        {
            foreach (var kind in new[] { FreezeKind.Decoy, FreezeKind.GuardedFile, FreezeKind.Other, FreezeKind.BrowserDebug })
            {
                Assert.Equal("Cerrar", FreezeAlertView.From(Group(kind, quarantines: false), Es).Block.Text);
                Assert.Equal("Close", FreezeAlertView.From(Group(kind, quarantines: false), En).Block.Text);
                Assert.Equal("Close and quarantine", FreezeAlertView.From(Group(kind, quarantines: true), En).Block.Text);
            }
        }

        [Fact]
        public void Alert_view_survives_empty_members()
        {
            var g = new FrozenGroupView { Group = "x", Kind = FreezeKind.Decoy, QuarantinesFile = true };
            g.Members.Add(new MemberView { Pid = 3, Role = MemberRole.Child });
            var v = FreezeAlertView.From(g, Es);
            Assert.Equal("He congelado un programa sospechoso", v.Title);   // no name to say
            Assert.Equal("—", Fact(v, "Ruta"));
            Assert.Contains("—", v.Details);
        }

        private static string Csv(IEnumerable<HistoryEntry> entries, string user = "lucia", string root = @"C:\Users", string? leaf = null, Func<string, string?>? shortName = null, string[]? others = null)
        {
            var writer = new StringWriter();
            HistoryExport.Write(entries, writer, user, root, Es, leaf, shortName, () => others ?? Array.Empty<string>());
            return writer.ToString();
        }

        [Fact]
        public void Export_redacts_names_with_format_characters_before_marking_them()
        {
            var user = "xia\u200C59";   // a zero-width non-joiner inside the account name
            var entries = new[]
            {
                new HistoryEntry { TimeUtc = DateTime.UtcNow, Verdict = "Freeze", Reason = @"Copia en D:\backup\" + user + @"\datos", ImagePath = @"D:\backup\" + user + @"\a.exe", Resource = @"C:\Users\" + user + @"\x" },
            };
            var csv = Csv(entries, user);
            Assert.DoesNotContain("xia", csv, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("U+200C", csv);
            Assert.Contains(@"D:\backup\%USERNAME%\datos", csv);
            // Other hidden characters that are not part of a name are still made visible.
            var other = Csv(new[] { new HistoryEntry { TimeUtc = DateTime.UtcNow, Verdict = "Freeze", Reason = "a\u202Eb", ImagePath = "" } });
            Assert.Contains("a[U+202E]b", other);
        }

        [Fact]
        public void Export_hides_the_user_name_and_keeps_the_root()
        {
            var entries = new[]
            {
                new HistoryEntry { TimeUtc = new DateTime(2026, 12, 8, 17, 42, 7, DateTimeKind.Utc), Verdict = "Freeze", Reason = @"Abrió C:\Users\LUCIA\AppData\x, \y y ""z""", ImagePath = @"c:\users\lucia\Downloads\Hack.exe", Resource = @"C:\Users\lucia\AppData\Local\Google\Chrome\Login Data" },
                new HistoryEntry { TimeUtc = new DateTime(2026, 12, 8, 18, 0, 0, DateTimeKind.Utc), Verdict = "AlertOnly", Reason = @"Copia en D:\backup\lucia\datos", ImagePath = @"D:\backup\lucia\a.exe" },
            };
            var csv = Csv(entries);
            Assert.DoesNotContain("lucia", csv, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(@"c:\users\%USERNAME%\Downloads\Hack.exe", csv);
            Assert.Contains(@"C:\Users\%USERNAME%\AppData\Local\Google", csv);
            Assert.Contains(@"D:\backup\%USERNAME%\datos", csv);
            Assert.Contains("\"Abrió C:\\Users\\%USERNAME%\\AppData\\x, \\y y \"\"z\"\"\"", csv);   // quoted: comma and quotes
            Assert.Equal(3, csv.TrimEnd().Split('\n').Length);
            var first = csv.Split('\n')[1];
            Assert.StartsWith(entries[0].TimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + ",", first);
        }

        [Fact] // deferred minor: a path written with forward slashes names the user just the same
        public void Export_hides_the_user_name_in_paths_with_forward_slashes()
        {
            var entries = new[]
            {
                new HistoryEntry { TimeUtc = DateTime.UtcNow, Verdict = "x", Reason = "Abrió C:/Users/lucia/AppData/x y c:\\users/LUCIA\\y", ImagePath = "C:/Users/lucia/Downloads/Hack.exe", Resource = "C:/Users/Bob/Documents/a.txt" },
            };
            var csv = Csv(entries, others: new[] { "Bob" });
            Assert.DoesNotContain("lucia", csv, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Bob", csv);
            Assert.Contains("C:/Users/%USERNAME%/Downloads/Hack.exe", csv);   // the text keeps the slashes it had
            Assert.Contains("C:/Users/%USERNAME%/AppData/x", csv);
            Assert.Contains(@"c:\users/%USERNAME%\y", csv);
        }

        [Fact]
        public void Export_hides_profile_folders_that_differ_from_the_user_name_and_other_users()
        {
            var entries = new[]
            {
                new HistoryEntry { TimeUtc = DateTime.UtcNow, Verdict = "x", Reason = @"Carpeta ana.PC creada por ana", ImagePath = @"C:\Users\ana.PC\Downloads\x.exe", Resource = @"C:\Users\Bob Smith\Documents\a.txt" },
                new HistoryEntry { TimeUtc = DateTime.UtcNow, Verdict = "x", Reason = @"C:\Users\carlos\y.exe y C:\Users\Public\z y C:\Users\Default\w", ImagePath = @"C:\Users\ANASTA~1\k.exe" },
            };
            var csv = Csv(entries, user: "ana", leaf: "ana.PC", shortName: n => n == "ana.PC" ? "ANASTA~1" : null, others: new[] { "Bob Smith", "Public" });
            Assert.Contains(@"C:\Users\%USERNAME%\Downloads\x.exe", csv);
            Assert.Contains(@"C:\Users\%USERNAME%\Documents\a.txt", csv);
            Assert.Contains(@"C:\Users\%USERNAME%\y.exe", csv);          // another user's profile (not in the list): the generic rule
            Assert.Contains(@"C:\Users\%USERNAME%\k.exe", csv);          // 8.3 form
            Assert.Contains(@"C:\Users\Public\z", csv);
            Assert.Contains(@"C:\Users\Default\w", csv);
            Assert.Contains("Carpeta %USERNAME% creada por %USERNAME%", csv);   // names inside a reason
            foreach (var leak in new[] { "ana", "Bob", "Smith", "carlos", "ANASTA" }) Assert.DoesNotContain(leak, csv, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Export_hides_the_short_form_inside_reasons_and_keeps_longer_words()
        {
            var csv = Csv(new[] { new HistoryEntry { TimeUtc = DateTime.UtcNow, Verdict = "x", Reason = "dir ANASTA~1 y anabel y ana's", ImagePath = @"C:\Program Files\ana1\a.exe" } },
                user: "ana", leaf: "Ana Long", shortName: n => n == "Ana Long" ? "ANASTA~1" : null);
            Assert.Contains("dir %USERNAME% y anabel y %USERNAME%'s", csv);
            Assert.Contains(@"C:\Program Files\ana1\a.exe", csv);
        }

        [Fact]
        public void Export_neutralizes_spreadsheet_formulas_and_keeps_names_inside_words()
        {
            var csv = Csv(new[] { new HistoryEntry { TimeUtc = DateTime.UtcNow, Verdict = "x", Reason = "=cmd|' /C calc'!A0", ImagePath = @"C:\Program Files\lucia0\a.exe" } });
            Assert.Contains(",'=cmd", csv);
            Assert.Contains(@"lucia0", csv);
        }

        [Fact]
        public void Export_writes_the_same_text_the_list_shows()
        {
            var entries = new[]
            {
                new HistoryEntry { TimeUtc = DateTime.UtcNow, Verdict = "LogOnly", Reason = "" },
                new HistoryEntry { TimeUtc = DateTime.UtcNow, Verdict = "Freeze", Reason = "motivo", ImagePath = @"C:\a.exe" },
            };
            var lines = Csv(entries).TrimEnd().Split(new[] { "\r\n" }, StringSplitOptions.None);
            foreach (var (entry, line) in entries.Zip(lines.Skip(1), (e, l) => (e, l)))
                Assert.Equal(string.Join(",", HistoryRows.Entry(entry, Es)), line);
            Assert.Contains("LogOnly", lines[1]);
        }

        private static EngineStatus Status(long version, FrozenGroupView[]? groups = null, EngineAlert[]? alerts = null, string engine = "e1")
        {
            var s = new EngineStatus { Version = version, EngineId = engine };
            if (groups != null) s.Frozen.AddRange(groups);
            if (alerts != null) s.RecentAlerts.AddRange(alerts);
            return s;
        }

        private static EngineAlert A(long seq, int session = -1) => new() { Seq = seq, Reason = "r" + seq, SessionId = session };

        [Fact]
        public void TrayState_reports_new_items_once_and_offline_when_status_is_null()
        {
            var offline = TrayState.Next(null, null);
            Assert.Equal(TrayIconState.Offline, offline.Icon);
            Assert.Empty(offline.NewGroups);

            var quiet = Status(1);
            Assert.Equal(TrayIconState.Normal, TrayState.Next(null, quiet).Icon);

            var g1 = Group(FreezeKind.Decoy, "g1");
            var s2 = Status(2, new[] { g1 }, new[] { A(1), A(2) });
            var first = TrayState.Next(quiet, s2);
            Assert.Equal(TrayIconState.Attention, first.Icon);
            Assert.Equal(new[] { "g1" }, first.NewGroups.Select(g => g.Group));
            Assert.Equal(new long[] { 1, 2 }, first.NewAlerts.Select(a => a.Seq));

            // The same items again: nothing is new.
            var again = TrayState.Next(s2, Status(3, new[] { g1 }, new[] { A(1), A(2) }));
            Assert.Empty(again.NewGroups); Assert.Empty(again.NewAlerts);
            Assert.Equal(TrayIconState.Attention, again.Icon);

            // Only the new group and the alerts after the last seen one.
            var g2 = Group(FreezeKind.Other, "g2");
            var s4 = Status(4, new[] { g1, g2 }, new[] { A(2), A(3) });
            var next = TrayState.Next(s2, s4);
            Assert.Equal(new[] { "g2" }, next.NewGroups.Select(g => g.Group));
            Assert.Equal(new long[] { 3 }, next.NewAlerts.Select(a => a.Seq));

            // Decided: nothing left, back to normal.
            Assert.Equal(TrayIconState.Normal, TrayState.Next(s4, Status(5, alerts: new[] { A(3) })).Icon);
        }

        [Fact]
        public void TrayState_first_status_shows_pending_items_but_not_old_alerts()
        {
            var r = TrayState.Next(null, Status(7, new[] { Group(FreezeKind.Decoy) }, new[] { A(1), A(2) }));
            Assert.Single(r.NewGroups);
            Assert.Empty(r.NewAlerts);
        }

        [Fact]
        public void A_session_0_item_is_shown_by_a_session_1_tray_and_by_every_other()
        {
            var group = Group(FreezeKind.Decoy, "svc-group"); group.SessionId = 0;
            foreach (var session in new[] { 1, 2, 7 })
            {
                var r = TrayState.Next(Status(1), Status(2, new[] { group }, new[] { A(1, 0) }), sessionId: session);
                Assert.Equal(new[] { "svc-group" }, r.NewGroups.Select(g => g.Group));
                Assert.Equal(new long[] { 1 }, r.NewAlerts.Select(a => a.Seq));
            }
            // An item of another real session is still left to that session's tray.
            var elsewhere = Group(FreezeKind.Decoy, "elsewhere"); elsewhere.SessionId = 3;
            Assert.Empty(TrayState.Next(Status(1), Status(2, new[] { elsewhere }), sessionId: 1).NewGroups);
        }

        [Fact]
        public void TrayState_filters_by_session_and_restarts_reset_alert_numbers()
        {
            var mine = Group(FreezeKind.Decoy, "mine"); mine.SessionId = 1;
            var other = Group(FreezeKind.Decoy, "other"); other.SessionId = 2;
            var unknown = Group(FreezeKind.Decoy, "unknown"); unknown.SessionId = -1;
            var services = Group(FreezeKind.Decoy, "services"); services.SessionId = 0;   // a service or SYSTEM (an installer's custom action): no tray of its own
            var r = TrayState.Next(Status(1), Status(2, new[] { mine, other, unknown, services }, alerts: new[] { A(1, 1), A(2, 2), A(3, -1), A(4, 0) }), sessionId: 1);
            Assert.Equal(new[] { "mine", "unknown", "services" }, r.NewGroups.Select(g => g.Group));
            Assert.Equal(new long[] { 1, 3, 4 }, r.NewAlerts.Select(a => a.Seq));
            Assert.Equal(TrayIconState.Attention, r.Icon);

            // Same engine, numbers going back are not a restart: nothing is new.
            Assert.Empty(TrayState.Next(Status(50, alerts: new[] { A(40), A(41) }), Status(51, alerts: new[] { A(1) })).NewAlerts);

            // A new engine id means the service restarted: its numbers start again, so everything it lists is new.
            var restarted = TrayState.Next(Status(50, alerts: new[] { A(40), A(41) }), Status(3, alerts: new[] { A(41), A(42) }, engine: "e2"));
            Assert.Equal(new long[] { 41, 42 }, restarted.NewAlerts.Select(a => a.Seq));
            // ...and the next status of that engine goes back to the usual rule.
            var after = TrayState.Next(Status(3, alerts: new[] { A(41), A(42) }, engine: "e2"), Status(4, alerts: new[] { A(41), A(42), A(43) }, engine: "e2"));
            Assert.Equal(new long[] { 43 }, after.NewAlerts.Select(a => a.Seq));
        }

        [Fact]
        public void Alerts_are_grouped_every_10_seconds()
        {
            var b = new AlertBatcher();
            var t0 = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);
            Assert.Null(b.Poll(t0));
            b.Add(A(1));
            var first = b.Poll(t0);
            Assert.NotNull(first);
            Assert.Equal(1, first!.Alert.Seq);
            Assert.Equal(0, first.More);
            Assert.Equal("r1", first.Text(Es).Split('\n')[0]);
            Assert.DoesNotContain("más", first.Text(Es));

            b.Add(A(2)); b.Add(A(3)); b.Add(A(4));
            Assert.Null(b.Poll(t0.AddSeconds(5)));
            Assert.Equal(t0.AddSeconds(10), b.NextDueUtc);
            var second = b.Poll(t0.AddSeconds(10));
            Assert.NotNull(second);
            Assert.Equal(2, second!.Alert.Seq);
            Assert.Equal(2, second.More);
            Assert.EndsWith("y 2 avisos más", second.Text(Es));
            Assert.EndsWith("and 2 more alerts", second.Text(En));
            Assert.Null(b.Poll(t0.AddSeconds(30)));
            Assert.Null(b.NextDueUtc);

            b.Add(A(5)); b.Add(A(6));
            var third = b.Poll(t0.AddSeconds(30));
            Assert.Equal(1, third!.More);
            Assert.EndsWith("y 1 aviso más", third.Text(Es));
        }

        [Fact]
        public void Confirm_view_for_release_per_kind()
        {
            var admin = ConfirmView.ForRelease(Group(FreezeKind.AdminRun), Es);
            Assert.Equal("Sí, confío", admin.YesText);
            Assert.Contains(Es.AdminWarning, admin.Consequence);
            Assert.Equal("Hack Launcher.exe", admin.ProgramName);
            Assert.Equal("Sin firmar", admin.Signer);
            Assert.Equal("AB12", admin.Sha256);

            var browser = ConfirmView.ForRelease(Group(FreezeKind.BrowserDebug), Es);
            Assert.Equal("Parent.exe", browser.ProgramName);
            Assert.Equal(@"C:\Users\Test\Downloads\Parent.exe", browser.ImagePath);

            var plain = ConfirmView.ForRelease(Group(FreezeKind.Decoy), En);
            Assert.Equal("Yes, let it run", plain.YesText);
            Assert.Equal("Hack Launcher.exe", plain.ProgramName);

            var child = ConfirmView.ForRelease(Group(FreezeKind.QuarantinedChild), Es);
            Assert.Equal("Hack Launcher.exe", child.ProgramName);   // what Release is told about is the shell, not the parent
            Assert.Contains("Parent.exe", child.Consequence);

            var noHash = ConfirmView.ForRelease(new FrozenGroupView { Kind = FreezeKind.Other }, Es);
            Assert.Equal("—", noHash.Sha256);
            Assert.Equal("—", noHash.ImagePath);
        }

        /// <summary>What <see cref="Fabx.Core.Engine.FabxEngine.Release(string)"/> really does for each kind, as the words the confirmation must contain (Spanish and English).</summary>
        public static IEnumerable<object[]> ReleaseEffects() => new[]
        {
            new object[] { FreezeKind.Decoy, "retira este cebo", "removes this decoy", "No se recuerda nada más", "Nothing else is remembered" },
            new object[] { FreezeKind.GuardedFile, "permitido para este archivo", "allowed for this file", "se recuerda", "remembered" },
            new object[] { FreezeKind.BrowserDebug, "navegadores en modo depuración", "browsers in debugging mode", "Parent.exe", "Parent.exe" },
            new object[] { FreezeKind.AdminRun, "ejecutarse como administrador", "run as administrator", "permisos de administrador", "administrator rights" },
            new object[] { FreezeKind.QuarantinedChild, "CON internet", "WITH internet", "No se recuerda nada.", "Nothing is remembered." },
            new object[] { FreezeKind.Other, "No se recuerda nada", "Nothing is remembered", "volverá a avisarte", "warn you again" },
        };

        [Theory] // I2: the text says exactly what saying yes does, for every kind
        [MemberData(nameof(ReleaseEffects))]
        public void The_confirmation_says_what_release_does_for_each_kind(FreezeKind kind, string es1, string en1, string es2, string en2)
        {
            Assert.Contains(es1, ConfirmView.ForRelease(Group(kind), Es).Consequence);
            Assert.Contains(es2, ConfirmView.ForRelease(Group(kind), Es).Consequence);
            Assert.Contains(en1, ConfirmView.ForRelease(Group(kind), En).Consequence);
            Assert.Contains(en2, ConfirmView.ForRelease(Group(kind), En).Consequence);
        }

        [Fact] // N6: GuardedFile and BrowserDebug say "remembered" only when the service can remember
        public void The_confirmation_does_not_promise_to_remember_what_cannot_be_remembered()
        {
            foreach (var kind in new[] { FreezeKind.GuardedFile, FreezeKind.BrowserDebug, FreezeKind.AdminRun })
            {
                var g = Group(kind);
                g.CanRemember = false;
                foreach (var t in new[] { Es, En })
                {
                    var text = ConfirmView.ForRelease(g, t).Consequence;
                    Assert.DoesNotContain(t == Es ? "se recuerda" : "is remembered", text.Replace("No se recuerda", "").Replace("not remembered", ""), StringComparison.OrdinalIgnoreCase);
                    Assert.Contains(t == Es ? "no puede recordarlo" : "cannot remember it", text);
                }
            }
        }

        [Fact] // nits: a missing parent is named in words, and several shells are counted
        public void The_quarantined_child_confirmation_names_the_parent_in_words_and_counts_the_shells()
        {
            var g = Group(FreezeKind.QuarantinedChild);
            g.Parent = null;
            var text = ConfirmView.ForRelease(g, Es).Consequence;
            Assert.Contains("un programa sin internet", text);
            Assert.DoesNotContain("—", text);
            Assert.DoesNotContain("procesos de este grupo", text);   // one process: nothing to count
            Assert.Contains("a program without internet", ConfirmView.ForRelease(g, En).Consequence);

            var many = Group(FreezeKind.QuarantinedChild);
            many.Members.Add(new MemberView { Pid = 11, ImagePath = @"C:\Windows\System32\cmd.exe", Role = MemberRole.Child });
            many.Members.Add(new MemberView { Pid = 12, ImagePath = @"C:\Windows\System32\cmd.exe", Role = MemberRole.Child });
            many.OmittedMembers = 40;   // the view lists 50 at most: the count is of the whole group
            Assert.Contains("43 procesos de este grupo", ConfirmView.ForRelease(many, Es).Consequence);
            Assert.Contains("43 processes of this group", ConfirmView.ForRelease(many, En).Consequence);
        }

        [Fact] // nit: a browser with no launcher is not approved through a launcher that is not there
        public void A_browser_without_a_launcher_says_nothing_is_remembered_and_names_no_launcher()
        {
            var g = Group(FreezeKind.BrowserDebug);
            g.Launcher = null;
            g.CanRemember = false;
            var es = ConfirmView.ForRelease(g, Es).Consequence;
            Assert.Contains("no se recuerda nada", es);
            Assert.DoesNotContain("—", es);
            Assert.DoesNotContain("lanzador", es);
            Assert.Contains("nothing is remembered", ConfirmView.ForRelease(g, En).Consequence);
        }

        [Fact] // nit: the variable names come from the environment: shown safely, and not too many
        public void The_profiler_message_shows_names_safely_and_lists_at_most_five()
        {
            var many = Enumerable.Range(1, 8).Select(i => "COMPlus_V" + i).ToList();
            var message = Es.ApproveUnsafeEnvironment(many);
            Assert.Contains("COMPlus_V5", message);
            Assert.DoesNotContain("COMPlus_V6", message);
            Assert.Contains("3 más", message);
            var hidden = Es.ApproveUnsafeEnvironment(new[] { "COMPlus_\u202Eevil" });
            Assert.DoesNotContain('\u202E', hidden);   // by character: a string search would treat the invisible mark as nothing
            Assert.Contains("[U+202E]", hidden);
        }

        [Fact] // N4
        public void The_details_say_how_many_members_were_left_out()
        {
            var g = Group(FreezeKind.Decoy);
            g.OmittedMembers = 30;
            Assert.Contains("y 30 más", FreezeAlertView.From(g, Es).Details);
            Assert.Contains("and 30 more", FreezeAlertView.From(g, En).Details);
            Assert.DoesNotContain("más", FreezeAlertView.From(Group(FreezeKind.Decoy), Es).Details.Replace("Programas", ""));
        }

        [Fact] // item 7: the helper's profiler check is a pure function, and the message names what it found
        public void The_profiler_guard_finds_the_dotnet_profiler_variables_and_names_them()
        {
            Assert.Empty(ProfilerEnvironment.Offending(new[] { "PATH", "TEMP", "CORECLR_ENABLE_PROFILING", "COR_X" }));   // CORECLR_* is .NET Core's, COR_X is not a profiler variable
            var found = ProfilerEnvironment.Offending(new[] { "path", "cor_enable_profiling", "COR_PROFILER_PATH", "COMPlus_Foo", "complus_zap", "COR_PROFILER" });
            Assert.Equal(new[] { "COMPlus_Foo", "COR_PROFILER", "COR_PROFILER_PATH", "cor_enable_profiling", "complus_zap" }.OrderBy(x => x, StringComparer.OrdinalIgnoreCase),
                found.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
            var message = Es.ApproveUnsafeEnvironment(found);
            Assert.Contains("COR_PROFILER_PATH", message);
            Assert.Contains("complus_zap", message);
            Assert.Contains("COR_PROFILER_PATH", En.ApproveUnsafeEnvironment(found));
        }

        [Fact] // a new kind must get its own consequence text, not the old catch-all
        public void Every_freeze_kind_has_its_own_consequence()
        {
            var covered = ReleaseEffects().Select(row => (FreezeKind)row[0]).ToList();
            Assert.Equal(Enum.GetValues(typeof(FreezeKind)).Cast<FreezeKind>().OrderBy(k => k), covered.OrderBy(k => k));
            var texts = covered.Select(k => ConfirmView.ForRelease(Group(k), Es).Consequence).ToList();
            Assert.Equal(texts.Count, texts.Distinct().Count());
            // Only a guarded file is remembered for its file, and only a decoy is removed: the other texts must not claim it.
            foreach (var kind in covered.Where(k => k != FreezeKind.GuardedFile))
                Assert.DoesNotContain("para este archivo", ConfirmView.ForRelease(Group(kind), Es).Consequence);
            foreach (var kind in covered.Where(k => k != FreezeKind.Decoy))
                Assert.DoesNotContain("retira este cebo", ConfirmView.ForRelease(Group(kind), Es).Consequence);
        }

        [Fact]
        public void History_rows_show_entries_and_approvals()
        {
            var row = HistoryRows.Entry(new HistoryEntry { TimeUtc = new DateTime(2026, 12, 8, 17, 0, 0, DateTimeKind.Utc), Verdict = "Freeze", Reason = "motivo" }, Es);
            Assert.Equal(4, row.Length);
            Assert.Equal("motivo", row[1]);
            Assert.Equal("—", row[2]);
            var forList = HistoryRows.EntryForList(new HistoryEntry { TimeUtc = DateTime.UtcNow, Verdict = "Freeze", Reason = "leyó algo", ImagePath = @"C:\Users\ana\Downloads\Hack.exe", Resource = @"C:\x\y.txt" }, Es);
            Assert.Equal(new[] { "Hack.exe", "Leyó algo", "Congelado" }, forList.Cells.Skip(1).Select(c => c.Text));
            Assert.Equal(Tone.Danger, forList.Cells[3].Tone);
            Assert.Equal("Leyó algo\n" + @"C:\Users\ana\Downloads\Hack.exe" + "\n" + @"C:\x\y.txt", forList.ToolTip);   // the whole paths
            var approval = HistoryRows.Approval(new ApprovalView { Id = "a", Kind = ApprovalKind.Network, Signer = "Acme", ExeName = "tool.exe", CreatedUtc = DateTime.UtcNow }, Es);
            Assert.Equal("tool.exe (Acme)", approval[0].Text);
            Assert.Equal("Internet", approval[1].Text);
        }

        private static HistoryEntry Line(Verdict verdict, ReasonText reason, string? path = @"C:\Program Files\Acme\Backup.exe") =>
            new() { TimeUtc = DateTime.UtcNow, Verdict = verdict.ToString(), Reason = reason.Es, Code = reason.Code, Args = reason.Args, ImagePath = path };

        [Fact] // who and what FABX did have their own columns: the sentence does not repeat them
        public void A_warning_about_a_signed_program_is_told_in_few_words_and_whole_in_the_tooltip()
        {
            var read = HistoryRows.EntryForList(Line(Verdict.AlertOnly, Reasons.SignedGuarded.With("Acme Backup", "contraseñas de Chrome")), Es);
            Assert.Equal(new[] { "Backup.exe", "Leyó un archivo protegido: contraseñas de Chrome", "Solo aviso" }, read.Cells.Skip(1).Select(c => c.Text));
            Assert.StartsWith("Un programa firmado (Acme Backup) leyó contraseñas de Chrome; no se congela\n", read.ToolTip);
            var decoy = HistoryRows.EntryForList(Line(Verdict.AlertOnly, Reasons.SignedDecoy.With("Acme Backup", "cartera Exodus")), En);
            Assert.Equal(new[] { "Backup.exe", "Opened a decoy: Exodus wallet", "Alert only" }, decoy.Cells.Skip(1).Select(c => c.Text));
        }

        [Fact]
        public void The_result_column_says_what_FABX_really_did()
        {
            string Result(HistoryEntry e) => HistoryRows.EntryForList(e, Es).Cells[3].Text;
            var opened = Reasons.DecoyOpened.With("cartera Exodus");
            Assert.Equal("Congelado", Result(Line(Verdict.Freeze, opened)));
            Assert.Equal("Sin congelar", Result(Line(Verdict.Freeze, Reasons.NotFrozen.With(opened))));
            Assert.Equal("Solo aviso", Result(Line(Verdict.AlertOnly, Reasons.AlreadyExited.With(opened))));
            Assert.Equal("Cerrado", Result(Line(Verdict.AlertOnly, Reasons.ThiefWoken.With("x.exe"))));
            Assert.Equal("Cerrado", Result(Line(Verdict.AlertOnly, Reasons.ThiefWokenQuarantined.With("x.exe"))));
            var own = HistoryRows.EntryForList(Line(Verdict.LogOnly, Reasons.DecoyCreated.With("cartera Exodus"), path: null), Es);
            Assert.Equal(new[] { "FABX", "Cebo creado: cartera Exodus", "" }, own.Cells.Skip(1).Select(c => c.Text));
        }

        [Theory]
        [InlineData("abrió un cebo", "Abrió un cebo")]
        [InlineData("élite", "Élite")]
        [InlineData("x.exe: sin internet", "x.exe: sin internet")]   // a name keeps its letters
        [InlineData(@"c:\a b", @"c:\a b")]
        [InlineData("", "")]
        public void A_message_starts_with_a_capital_unless_a_name_comes_first(string text, string sentence) => Assert.Equal(sentence, Fmt.Sentence(text));
    }
}
