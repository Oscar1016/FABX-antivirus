using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Fabx.Installer.Tests
{
    /// <summary>
    /// Reads both .msi files (Spanish and English) read-only and checks what they would do. Nothing is installed: running an
    /// installer is for the CI machine, never for the developer's PC.
    /// </summary>
    public class MsiTests
    {
        public static IEnumerable<object[]> Languages() => new[] { new object[] { "es" }, new object[] { "en" } };

        private static MsiDatabase Open(string language) => new(Built.Msi(language));

        // ---- properties ----

        [Theory, MemberData(nameof(Languages))]
        public void Properties(string language)
        {
            using var db = Open(language);
            var p = db.Properties();
            Assert.Equal("FABX", p["ProductName"]);
            Assert.Equal(Built.Company, p["Manufacturer"]);
            Assert.Equal(Built.Version, p["ProductVersion"]);
            Assert.Equal("{A6813801-824B-43E0-AA84-120AF79FD50F}", p["UpgradeCode"], ignoreCase: true);
            Assert.Equal("1", p["ALLUSERS"]);
            Assert.Equal("fabx.ico", p["ARPPRODUCTICON"]);
            Assert.Equal("https://github.com/Oscar1016/FABX-antivirus", p["ARPHELPLINK"]);
            Assert.Equal("https://github.com/Oscar1016/FABX-antivirus", p["ARPURLINFOABOUT"]);
            Assert.Equal("1", p["ARPNOMODIFY"]);
            Assert.Equal(language == "es" ? "3082" : "1033", p["ProductLanguage"]);
            Assert.Contains("FABX_PENDING", p["SecureCustomProperties"].Split(';'));
            Assert.Contains(db.Query("SELECT `Name` FROM `Icon`"), r => r[0] == "fabx.ico");
        }

        [Theory, MemberData(nameof(Languages))]
        public void MajorUpgrade_SameUpgradeCode_ForBothLanguages(string language)
        {
            using var db = Open(language);
            var upgrade = db.Query("SELECT `UpgradeCode`, `VersionMax`, `VersionMin`, `Attributes` FROM `Upgrade`");
            Assert.NotEmpty(upgrade);
            Assert.All(upgrade, r => Assert.Equal("{A6813801-824B-43E0-AA84-120AF79FD50F}", r[0], ignoreCase: true));
        }

        [Theory, MemberData(nameof(Languages))]
        public void SummaryInformation(string language)
        {
            using var db = Open(language);
            Assert.Equal("x64;" + (language == "es" ? "3082" : "1033"), db.SummaryText(MsiDatabase.PidTemplate));
            var words = db.SummaryInt(MsiDatabase.PidWordCount);
            Assert.NotEqual(0, words & 2);   // compressed
            Assert.Equal(0, words & 8);      // needs elevation: per machine
            Assert.Equal(Built.Company, db.SummaryText(MsiDatabase.PidAuthor));
            Assert.Equal("FABX", db.SummaryText(MsiDatabase.PidSubject));
            Assert.NotEmpty(db.SummaryText(MsiDatabase.PidComments));
            Assert.NotEmpty(db.SummaryText(MsiDatabase.PidKeywords));
        }

        // ---- the service ----

        [Theory, MemberData(nameof(Languages))]
        public void ServiceInstall(string language)
        {
            using var db = Open(language);
            var row = Assert.Single(db.Query("SELECT `Name`, `DisplayName`, `ServiceType`, `StartType`, `ErrorControl`, `Dependencies`, `StartName`, `Arguments`, `Description` FROM `ServiceInstall`"));
            Assert.Equal("FABX", row[0]);
            Assert.False(string.IsNullOrWhiteSpace(row[1]));
            Assert.Equal("16", row[2]);                    // SERVICE_WIN32_OWN_PROCESS
            Assert.Equal("2", row[3]);                     // SERVICE_AUTO_START
            Assert.Equal((0x8000 | 1).ToString(), row[4]);   // normal, vital
            Assert.Equal("CryptSvc[~]mpssvc[~][~]", row[5]);
            Assert.True(row[6] is null or "LocalSystem", "the service runs as LocalSystem");
            Assert.True(string.IsNullOrEmpty(row[7]), "no arguments: the program with no arguments runs as the service");
            Assert.False(string.IsNullOrWhiteSpace(row[8]));
        }

        [Theory, MemberData(nameof(Languages))]
        public void ServiceControl_StartsOnInstall_StopsAndRemovesOnUninstall(string language)
        {
            using var db = Open(language);
            var row = Assert.Single(db.Query("SELECT `Name`, `Event`, `Wait` FROM `ServiceControl`"));
            Assert.Equal("FABX", row[0]);
            var events = int.Parse(row[1]!);
            Assert.NotEqual(0, events & 0x1);    // start on install
            Assert.NotEqual(0, events & 0x2);    // stop on install (upgrade)
            Assert.NotEqual(0, events & 0x20);   // stop on uninstall
            Assert.NotEqual(0, events & 0x80);   // delete on uninstall
            Assert.Equal(0, events & 0x8);       // never delete on install
            Assert.Equal(0, events & 0x10);      // never start on uninstall
            Assert.Equal("1", row[2]);           // wait
        }

        [Theory, MemberData(nameof(Languages))]
        public void ServiceRecovery_IsSetByAnAction_AfterInstallServices_BeforeStartServices(string language)
        {
            using var db = Open(language);
            Assert.False(db.HasTable("MsiServiceConfigFailureActions"), "WiX 5.0.2 writes that table with words instead of numbers (ICE102)");
            var action = Assert.Single(db.Query("SELECT `Action`, `Type`, `Source`, `Target` FROM `CustomAction` WHERE `Action`='FabxServiceRecovery'"));
            var type = int.Parse(action[1]!);
            Assert.Equal(1, type & 0x3F);        // DLL in a Binary
            Assert.Equal(0x400, type & 0x400);   // deferred
            Assert.Equal(0x800, type & 0x800);   // no impersonation: SYSTEM
            Assert.Equal(0x40, type & 0x40);     // never fails the install
            var seq = Sequence(db);
            Assert.True(seq["InstallServices"] < seq["FabxServiceRecovery"]);
            Assert.True(seq["FabxServiceRecovery"] < seq["StartServices"]);
            var condition = db.Query("SELECT `Condition` FROM `InstallExecuteSequence` WHERE `Action`='FabxServiceRecovery'").Single()[0];
            Assert.Equal("NOT REMOVE~=\"ALL\"", condition);
        }

        // ---- shortcuts and the Run keys ----

        [Theory, MemberData(nameof(Languages))]
        public void Shortcuts_StartupAndStartMenu_PointAtTheTray(string language)
        {
            using var db = Open(language);
            var shortcuts = db.Query("SELECT `Directory_`, `Name`, `Component_`, `Target`, `Icon_`, `Arguments` FROM `Shortcut`");
            Assert.Equal(2, shortcuts.Count);
            // Signing in only starts the tray; the Start-menu shortcut also opens its main window.
            Assert.Single(shortcuts, r => r[0] == "StartupFolder" && string.IsNullOrEmpty(r[5]));
            Assert.Single(shortcuts, r => r[0] == "ProgramMenuFolder" && r[5] == "--open");
            Assert.All(shortcuts, r =>
            {
                Assert.Equal("FABX", r[1]);
                Assert.Equal("[InstallFolder]FABX.Tray.exe", r[3]);
                Assert.Equal("fabx.ico", r[4]);
            });
            // the target exists: FABX.Tray.exe, in the install folder
            var files = FileTable(db);
            Assert.Contains("FABX.Tray.exe", files);
        }

        [Theory, MemberData(nameof(Languages))]
        public void NoRunKeys_AndNothingInTheRegistryOutsideFabx(string language)
        {
            using var db = Open(language);
            var rows = db.Query("SELECT `Root`, `Key`, `Name` FROM `Registry`");
            Assert.All(rows, r =>
            {
                Assert.DoesNotMatch(new Regex(@"\\CurrentVersion\\Run", RegexOptions.IgnoreCase), r[1]!);
                Assert.StartsWith(@"Software\FABX", r[1]!, StringComparison.OrdinalIgnoreCase);
            });
            Assert.False(db.HasTable("Environment"));
        }

        // ---- custom actions ----

        [Theory, MemberData(nameof(Languages))]
        public void NoScriptsNoShells(string language)
        {
            using var db = Open(language);
            var scriptTypes = new[] { 5, 6, 21, 22, 37, 38, 53, 54 };
            var forbidden = new Regex("powershell|pwsh|cmd\\.exe|cmd /|wscript|cscript|mshta", RegexOptions.IgnoreCase);
            var actions = db.Query("SELECT `Action`, `Type`, `Source`, `Target` FROM `CustomAction`");
            Assert.NotEmpty(actions);
            foreach (var a in actions)
            {
                var baseType = int.Parse(a[1]!) & 0x3F;
                Assert.DoesNotContain(baseType, scriptTypes);
                Assert.DoesNotMatch(forbidden, a[2] ?? "");
                Assert.DoesNotMatch(forbidden, a[3] ?? "");
                Assert.DoesNotMatch(forbidden, a[0]!);
            }
        }

        [Theory, MemberData(nameof(Languages))]
        public void Binaries_AreOnlyTheManagedActionsAndTheUtilHelpers(string language)
        {
            using var db = Open(language);
            var names = db.Query("SELECT `Name` FROM `Binary`").Select(r => r[0]!).ToList();
            Assert.Contains("FabxActionsBinary", names);
            Assert.All(names, n => Assert.True(n == "FabxActionsBinary" || n.StartsWith("Wix4UtilCA_", StringComparison.Ordinal) || n.StartsWith("WixUi", StringComparison.OrdinalIgnoreCase), "unexpected binary " + n));
        }

        // ---- launch conditions ----

        [Theory, MemberData(nameof(Languages))]
        public void LaunchConditions_ThreeOfThem_AllowUninstallAndRepair(string language)
        {
            using var db = Open(language);
            var all = db.Query("SELECT `Condition`, `Description` FROM `LaunchCondition`");
            // The fourth is MajorUpgrade's "a newer version is already installed" (it is not ours to wrap in Installed OR: it only fires for a downgrade).
            Assert.Single(all, r => r[0] == "NOT WIX_DOWNGRADE_DETECTED");
            var rows = all.Where(r => r[0] != "NOT WIX_DOWNGRADE_DETECTED").ToList();
            Assert.Equal(3, rows.Count);
            Assert.All(all, r => Assert.False(string.IsNullOrWhiteSpace(r[1])));
            Assert.All(rows, r => Assert.StartsWith("Installed OR", r[0]));
            // The exact conditions: a "<" for ">=", a quoted number or a missing "Installed OR" would each change what is blocked.
            Assert.Equal(new[]
            {
                "Installed OR (FABX_NET_RELEASE AND FABX_NET_RELEASE >= \"#533320\")",
                "Installed OR (FABX_WINDOWS_BUILD AND FABX_WINDOWS_BUILD >= 22621)",
                "Installed OR SAC_STATE <> \"#1\"",
            }, rows.Select(r => r[0]!).OrderBy(c => c, StringComparer.Ordinal).ToArray());
        }

        [Fact]
        public void LaunchConditionMessages_AreInTheLanguageOfTheFile()
        {
            using (var es = Open("es"))
                Assert.All(es.Query("SELECT `Description` FROM `LaunchCondition`"), r => Assert.Contains("FABX", r[0]));
            string Join(string l) { using var d = Open(l); return string.Join("|", d.Query("SELECT `Description` FROM `LaunchCondition`").Select(r => r[0])); }
            Assert.Contains("necesita Windows 11", Join("es"));
            Assert.Contains("needs Windows 11", Join("en"));
            Assert.Contains("no está firmado", Join("es"));
            Assert.Contains("not digitally signed", Join("en"));
        }

        [Theory, MemberData(nameof(Languages))]
        public void SmartAppControlEvaluation_WarnsBeforeAnythingChanges(string language)
        {
            using var db = Open(language);
            var seq = Sequence(db);
            Assert.True(seq["FabxSmartAppControlWarning"] < seq["InstallInitialize"]);
            var row = db.Query("SELECT `Condition` FROM `InstallExecuteSequence` WHERE `Action`='FabxSmartAppControlWarning'").Single();
            Assert.Equal("NOT Installed AND SAC_STATE = \"#2\"", row[0]);
            var type = int.Parse(db.Query("SELECT `Type` FROM `CustomAction` WHERE `Action`='FabxSmartAppControlWarning'").Single()[0]!);
            Assert.Equal(0, type & 0x400);   // immediate
        }

        // ---- uninstall ----

        [Theory, MemberData(nameof(Languages))]
        public void UninstallCleanup_IsDeferred_NoImpersonate_Ignored_BetweenDeleteServicesAndRemoveFiles(string language)
        {
            using var db = Open(language);
            var action = Assert.Single(db.Query("SELECT `Type`, `Source`, `Target` FROM `CustomAction` WHERE `Action`='FabxUninstallCleanup'"));
            var type = int.Parse(action[0]!);
            Assert.Equal(1, type & 0x3F);
            Assert.Equal(0x400, type & 0x400);   // deferred
            Assert.Equal(0x800, type & 0x800);   // no impersonation
            Assert.Equal(0x40, type & 0x40);     // continue: never fails the uninstall
            var seq = Sequence(db);
            Assert.True(seq["DeleteServices"] < seq["FabxUninstallCleanup"]);
            Assert.True(seq["FabxUninstallCleanup"] < seq["RemoveFiles"]);
            Assert.True(seq["FabxPrepareUninstall"] < seq["FabxUninstallCleanup"]);
            Assert.True(seq["FabxPrepareUninstall"] > seq["DeleteServices"]);
            foreach (var name in new[] { "FabxPrepareUninstall", "FabxUninstallCleanup" })
            {
                var condition = db.Query($"SELECT `Condition` FROM `InstallExecuteSequence` WHERE `Action`='{name}'").Single()[0];
                Assert.Equal("REMOVE~=\"ALL\" AND NOT UPGRADINGPRODUCTCODE", condition);   // only an uninstall; an upgrade keeps the state
            }
            var prepare = db.Query("SELECT `Type` FROM `CustomAction` WHERE `Action`='FabxPrepareUninstall'").Single()[0];
            Assert.Equal(0, int.Parse(prepare!) & 0x400);   // immediate: it sets the data of the deferred one
        }

        [Theory, MemberData(nameof(Languages))]
        public void UninstallTexts_AreInTheProperties_InTheRightLanguage(string language)
        {
            using var db = Open(language);
            var p = db.Properties();
            foreach (var key in new[] { "FabxTextQuestionOne", "FabxTextQuestionMany", "FabxTextMore", "FabxTextQuarantineOne", "FabxTextQuarantineMany", "FabxTextLeftOver", "FabxTextLeftKept", "FabxTextLeftDamaged", "FabxSacWarning" })
                Assert.False(string.IsNullOrWhiteSpace(p[key]), key);
            Assert.Contains("@COUNT@", p["FabxTextQuestionMany"]);
            Assert.Contains("@NAMES@", p["FabxTextQuestionMany"]);
            Assert.Contains("@NAMES@", p["FabxTextQuestionOne"]);
            Assert.Contains("@MORE@", p["FabxTextMore"]);
            Assert.Contains("@FILES@", p["FabxTextQuarantineMany"]);
            Assert.Contains("@DETAILS@", p["FabxTextLeftOver"]);
            Assert.Contains("@DETAILS@", p["FabxTextLeftKept"]);
            Assert.Contains("@DETAILS@", p["FabxTextLeftDamaged"]);
            Assert.Contains("C:\\ProgramData\\FABX", p["FabxTextLeftKept"]);
            Assert.Contains(language == "es" ? "congelados" : "froze", p["FabxTextQuestionMany"]);
            // no braces or brackets: they mean something to Windows Installer
            Assert.All(new[] { "FabxTextQuestionOne", "FabxTextQuestionMany", "FabxTextMore", "FabxTextQuarantineOne", "FabxTextQuarantineMany", "FabxTextLeftOver", "FabxTextLeftKept", "FabxTextLeftDamaged", "FabxSacWarning" },
                key => Assert.DoesNotMatch(new Regex(@"[\[\]{}]"), p[key]));
        }

        [Theory, MemberData(nameof(Languages))]
        public void TrayIsClosedByTheRestartManager_WithoutRebooting(string language)
        {
            using var db = Open(language);
            var row = Assert.Single(db.Query("SELECT `Target`, `Attributes`, `TerminateExitCode` FROM `Wix4CloseApplication`"));
            Assert.Equal("FABX.Tray.exe", row[0]);
            var attributes = int.Parse(row[1]!);
            Assert.NotEqual(0, attributes & 0x1);   // close message
            Assert.NotEqual(0, attributes & 0x8);   // end session message (what the tray answers)
            // Ending the process as the last resort: WiX only allows it when RebootPrompt is "no", so it also proves no restart is asked.
            Assert.NotNull(row[2]);
            // not on a repair: only an uninstall or an upgrade
            Assert.Equal("REMOVE~=\"ALL\" OR WIX_UPGRADE_DETECTED", db.Query("SELECT `Condition` FROM `Wix4CloseApplication`").Single()[0]);
        }

        [Theory, MemberData(nameof(Languages))]
        public void ExitDialog_OffersToOpenTheTray_OnlyAfterANewInstall(string language)
        {
            using var db = Open(language);
            var p = db.Properties();
            Assert.Equal("1", p["WIXUI_EXITDIALOGOPTIONALCHECKBOX"]);
            Assert.False(string.IsNullOrWhiteSpace(p["WIXUI_EXITDIALOGOPTIONALCHECKBOXTEXT"]));
            // It opens the Start-menu shortcut (which opens the main window); a custom action sets the target, just before.
            var target = db.Query("SELECT `Source`, `Target` FROM `CustomAction` WHERE `Action`='SetOpenFabxTarget'").Single();
            Assert.Equal("WixShellExecTarget", target[0]);
            Assert.Equal("[ProgramMenuFolder]FABX.lnk", target[1]);
            var order = db.Query("SELECT `Argument`, `Ordering` FROM `ControlEvent` WHERE `Dialog_`='ExitDialog' AND `Event`='DoAction'")
                .ToDictionary(r => r[0]!, r => int.Parse(r[1]!));
            Assert.True(order["SetOpenFabxTarget"] < order["OpenFabxNow"]);
            var publish = db.Query("SELECT `Dialog_`, `Control_`, `Event`, `Argument`, `Condition` FROM `ControlEvent` WHERE `Argument`='OpenFabxNow'");
            var row = Assert.Single(publish);
            Assert.Equal("ExitDialog", row[0]);
            Assert.Equal("WIXUI_EXITDIALOGOPTIONALCHECKBOX = 1 AND NOT Installed", row[4]);   // a new install or an upgrade, never a repair or uninstall
            var type = int.Parse(db.Query("SELECT `Type` FROM `CustomAction` WHERE `Action`='OpenFabxNow'").Single()[0]!);
            Assert.Equal(0, type & 0x800);   // with impersonation: the tray runs without privileges
        }

        [Theory, MemberData(nameof(Languages))]   // "Actualizar": the installer runs without its pages, so the last one cannot open FABX
        public void AnUpdateFromTheApp_OpensFabxAtTheEnd_AlsoWhenItFails(string language)
        {
            using var db = Open(language);
            Assert.Contains("FABX_OPEN", db.Properties()["SecureCustomProperties"].Split(';'));
            Assert.False(db.Properties().ContainsKey("FABX_OPEN"));   // nobody else gets it: a plain install opens nothing by itself
            var steps = db.Query("SELECT `Action`, `Condition`, `Sequence` FROM `InstallExecuteSequence`").ToDictionary(r => r[0]!, r => (Condition: r[1], At: r[2]));
            Assert.Equal("FABX_OPEN = 1", steps["SetOpenFabxTarget"].Condition);
            Assert.True(int.Parse(steps["SetOpenFabxTarget"].At!) > int.Parse(steps["CostFinalize"].At!));
            Assert.Equal("FABX_OPEN = 1 AND NOT REMOVE~=\"ALL\"", steps["OpenFabxNow"].Condition);
            Assert.True(int.Parse(steps["OpenFabxNow"].At!) > int.Parse(steps["InstallFinalize"].At!));
            Assert.Equal(("FABX_OPEN = 1 AND WIX_UPGRADE_DETECTED", "-3"), steps["OpenFabxAfterFailure"]);
            Assert.Equal(("FABX_OPEN = 1 AND WIX_UPGRADE_DETECTED", "-2"), steps["OpenFabxAfterCancel"]);
            foreach (var action in new[] { "OpenFabxNow", "OpenFabxAfterFailure", "OpenFabxAfterCancel" })
            {
                var type = int.Parse(db.Query($"SELECT `Type` FROM `CustomAction` WHERE `Action`='{action}'").Single()[0]!);
                Assert.Equal(0, type & (0x800 | 0x400));   // as the user who installs, and not deferred: FABX's window never runs elevated by this
                Assert.NotEqual(0, type & 0x40);           // and it never fails the install
            }
        }

        // ---- files ----

        [Theory, MemberData(nameof(Languages))]
        public void Files_AreExactlyTheUnionOfTheThreePrograms_NoPdb_NoDuplicates(string language)
        {
            using var db = Open(language);
            var actual = FileTable(db);
            Assert.Equal(actual.Count, actual.Distinct(StringComparer.OrdinalIgnoreCase).Count());   // each name once per directory

            var expected = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var project in new[] { "FABX.Service", "FABX.Tray", "FABX.Approve" })   // the fake stealer ships only as the zip
            {
                var root = Built.ProgramOutput(project);
                foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                {
                    if (file.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)) continue;
                    expected.Add(file.Substring(root.Length).TrimStart('\\'));
                }
            }
            Assert.Equal(expected.ToList(), actual.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList());
            foreach (var must in new[] { "FABX.Service.exe", "FABX.Service.exe.config", "FABX.Tray.exe", "FABX.Tray.exe.config", "FABX.Approve.exe", "FABX.Approve.exe.config",
                                         @"amd64\KernelTraceControl.dll", @"amd64\msdia140.dll", @"config\fabx.json", @"config\rasgos.json", "FABX.Core.dll", "FABX.Ui.dll" })
                Assert.Contains(must, actual, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain(actual, f => f.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(actual, f => f.Contains("FakeStealer", StringComparison.OrdinalIgnoreCase));
        }

        [Theory, MemberData(nameof(Languages))]
        public void TheLicenseIsShownInTheWizard(string language)
        {
            using var db = Open(language);
            var text = Assert.Single(db.Query("SELECT `Text` FROM `Control` WHERE `Dialog_`='WelcomeEulaDlg' AND `Control`='LicenseText'"))[0]!;
            Assert.StartsWith("{\\rtf1", text);
            Assert.Contains("MIT License", text);
            Assert.Contains("Licencia MIT", text);   // the unofficial Spanish translation travels with it
        }

        [Theory, MemberData(nameof(Languages))]
        public void CabinetIsEmbedded(string language)
        {
            using var db = Open(language);
            var media = db.Query("SELECT `Cabinet` FROM `Media`");
            Assert.NotEmpty(media);
            Assert.All(media, r => Assert.StartsWith("#", r[0]));
        }

        [Theory, MemberData(nameof(Languages))]
        public void InstallFolder_IsProgramFiles64_Fabx(string language)
        {
            using var db = Open(language);
            var rows = db.Query("SELECT `Directory`, `Directory_Parent`, `DefaultDir` FROM `Directory`");
            var install = Assert.Single(rows, r => r[0] == "InstallFolder");   // private (lower case): msiexec cannot move it out of Program Files
            Assert.Equal("ProgramFiles64Folder", install[1]);
            Assert.Matches("[a-z]", install[0]);   // public properties are all upper case
            Assert.Equal("FABX", install[2]);
            // every component is 64-bit
            Assert.All(db.Query("SELECT `Attributes` FROM `Component`"), r => Assert.NotEqual(0, int.Parse(r[0]!) & 0x100));
        }


        // ---- upgrade: the old version goes inside the transaction, after the warning ----

        [Theory, MemberData(nameof(Languages))]
        public void MajorUpgrade_RemovesTheOldVersionInsideTheTransaction_AfterTheSmartAppControlWarning(string language)
        {
            using var db = Open(language);
            var seq = Sequence(db);
            Assert.True(seq["FabxSmartAppControlWarning"] < seq["InstallValidate"], "the warning comes first");
            Assert.True(seq["FabxSmartAppControlWarning"] < seq["RemoveExistingProducts"], "Cancel must leave the old version alone");
            Assert.True(seq["RemoveExistingProducts"] > seq["InstallInitialize"], "after InstallInitialize: rolled back if the new install fails");
            Assert.True(seq["RemoveExistingProducts"] < seq["InstallFinalize"]);
        }

        [Theory, MemberData(nameof(Languages))]
        public void Upgrade_EndsTheTrayAndHelpers_AfterTheWarning_BeforeFilesInUseAreChecked(string language)
        {
            using var db = Open(language);
            var action = Assert.Single(db.Query("SELECT `Type`, `Source`, `Target` FROM `CustomAction` WHERE `Action`='FabxEndFabxProcesses'"));
            var type = int.Parse(action[0]!);
            Assert.Equal(1, type & 0x3F);
            Assert.Equal(0, type & 0x400);       // immediate: ICE63 allows nothing between InstallInitialize and RemoveExistingProducts
            Assert.Equal(0x40, type & 0x40);     // never fails the upgrade
            Assert.Equal("FabxEndFabxProcesses", action[2]);
            Assert.Equal("WIX_UPGRADE_DETECTED AND NOT REMOVE~=\"ALL\"", db.Query("SELECT `Condition` FROM `InstallExecuteSequence` WHERE `Action`='FabxEndFabxProcesses'").Single()[0]);
            var seq = Sequence(db);
            Assert.True(seq["FabxEndFabxProcesses"] > seq["FabxSmartAppControlWarning"], "cancelling the warning must end nothing");
            Assert.True(seq["FabxEndFabxProcesses"] < seq["InstallValidate"], "before the files in use are looked for");
            Assert.True(seq["FabxEndFabxProcesses"] < seq["RemoveExistingProducts"]);
        }

        [Theory, MemberData(nameof(Languages))]
        public void WhenThisVersionIsRemoved_ItsHelpersAreEndedAsSystem_BetweenStopServicesAndRemoveFiles(string language)
        {
            // This runs on a plain uninstall AND when a later version removes this one (UPGRADINGPRODUCTCODE is set then): the real
            // protection against a tray or helper of another user (or an elevated FABX.Approve.exe) holding files and forcing a restart.
            using var db = Open(language);
            var action = Assert.Single(db.Query("SELECT `Type`, `Source`, `Target` FROM `CustomAction` WHERE `Action`='FabxEndHelpersOnRemove'"));
            var type = int.Parse(action[0]!);
            Assert.Equal(1, type & 0x3F);
            Assert.Equal(0x400, type & 0x400);   // deferred
            Assert.Equal(0x800, type & 0x800);   // no impersonation: SYSTEM
            Assert.Equal(0x40, type & 0x40);     // never fails the removal
            Assert.Equal("FabxEndHelpersOnRemove", action[2]);
            Assert.Equal("REMOVE~=\"ALL\"", db.Query("SELECT `Condition` FROM `InstallExecuteSequence` WHERE `Action`='FabxEndHelpersOnRemove'").Single()[0]);
            var seq = Sequence(db);
            Assert.True(seq["FabxEndHelpersOnRemove"] > seq["StopServices"]);
            Assert.True(seq["FabxEndHelpersOnRemove"] < seq["RemoveFiles"]);
            // its data: the install folder, set by a property of the same name just before
            var data = db.Query("SELECT `Action`, `Type`, `Target` FROM `CustomAction` WHERE `Source`='FabxEndHelpersOnRemove' AND `Action`<>'FabxEndHelpersOnRemove'").Single();
            Assert.Equal("InstallFolder=[InstallFolder]", data[2]);
            Assert.True(seq[data[0]!] < seq["FabxEndHelpersOnRemove"]);
            Assert.Equal("REMOVE~=\"ALL\"", db.Query($"SELECT `Condition` FROM `InstallExecuteSequence` WHERE `Action`='{data[0]}'").Single()[0]);
        }

        // ---- one product per version, in both languages ----

        [Fact]
        public void BothLanguages_ShareTheProductCode_AndHaveDifferentPackageCodes()
        {
            using var es = Open("es");
            using var en = Open("en");
            var codeEs = es.Properties()["ProductCode"];
            var codeEn = en.Properties()["ProductCode"];
            Assert.Equal(codeEs, codeEn);   // the same product: one cannot sit beside the other
            Assert.Equal(Uuid5.ProductCode("A6813801-824B-43E0-AA84-120AF79FD50F", "FABX " + Built.Version), codeEs, ignoreCase: true);
            Assert.NotEqual(es.SummaryText(MsiDatabase.PidRevisionNumber), en.SummaryText(MsiDatabase.PidRevisionNumber));
        }

        [Fact]
        public void ProductCode_ChangesWithTheVersion_ButNotWithTheBuild()
        {
            var a = Uuid5.ProductCode("A6813801-824B-43E0-AA84-120AF79FD50F", "FABX 0.1.0");
            Assert.Equal(a, Uuid5.ProductCode("A6813801-824B-43E0-AA84-120AF79FD50F", "FABX 0.1.0"));
            Assert.NotEqual(a, Uuid5.ProductCode("A6813801-824B-43E0-AA84-120AF79FD50F", "FABX 0.1.1"));
            // a known value of RFC 4122 name-based (SHA-1) UUIDs: the DNS namespace and "python.org"
            Assert.Equal("{886313E1-3B8A-5372-9B90-0C9AEE199E5D}", Uuid5.ProductCode("6BA7B810-9DAD-11D1-80B4-00C04FD430C8", "python.org"));
        }

        // ---- helpers ----

        private static Dictionary<string, int> Sequence(MsiDatabase db) =>
            db.Query("SELECT `Action`, `Sequence` FROM `InstallExecuteSequence`").Where(r => r[1] != null)
                .ToDictionary(r => r[0]!, r => int.Parse(r[1]!), StringComparer.Ordinal);

        private static string DirectoryName(string defaultDir)
        {
            var target = defaultDir.Split(':')[0];
            return target.Contains('|') ? target.Split('|')[1] : target;
        }

        /// <summary>The path of every file under the install folder, e.g. <c>amd64\msdia140.dll</c>.</summary>
        private static List<string> FileTable(MsiDatabase db)
        {
            var directories = db.Query("SELECT `Directory`, `Directory_Parent`, `DefaultDir` FROM `Directory`")
                .ToDictionary(r => r[0]!, r => (Parent: r[1], Name: DirectoryName(r[2]!)));
            var components = db.Query("SELECT `Component`, `Directory_` FROM `Component`").ToDictionary(r => r[0]!, r => r[1]!);
            var result = new List<string>();
            foreach (var row in db.Query("SELECT `File`, `Component_`, `FileName` FROM `File`"))
            {
                var parts = new List<string> { DirectoryName(row[2]!) };
                var directory = components[row[1]!];
                while (directory != "InstallFolder")
                {
                    var d = directories[directory];
                    parts.Insert(0, d.Name);
                    directory = d.Parent ?? throw new InvalidOperationException("File outside the install folder: " + row[2]);
                }
                result.Add(string.Join("\\", parts));
            }
            return result;
        }
    }
}
