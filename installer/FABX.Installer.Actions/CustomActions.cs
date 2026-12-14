using System;
using System.IO;
using WixToolset.Dtf.WindowsInstaller;

namespace Fabx.Installer.Actions
{
    /// <summary>
    /// The entry points MSI calls. Thin: everything that decides something lives in plain classes (UninstallCleanupRunner,
    /// UninstallDecision, ...) that are tested without MSI.
    /// </summary>
    public static class CustomActions
    {
        /// <summary>Immediate, install only: with Smart App Control in evaluation mode, warns once and lets the user cancel before anything changes.</summary>
        [CustomAction]
        public static ActionResult FabxSmartAppControlWarning(Session session)
        {
            try
            {
                var text = session["FabxSacWarning"];
                session.Log("Smart App Control is in evaluation mode: warning the user");
                using var record = TextRecord(text);
                var result = session.Message(InstallMessage.Warning | (InstallMessage)MessageButtons.OKCancel | (InstallMessage)MessageIcon.Warning, record);
                session.Log("Smart App Control warning answer: " + result);
                // Cancel is a user exit before anything is changed; no UI (None) or OK goes on.
                return result == MessageResult.Cancel ? ActionResult.UserExit : ActionResult.Success;
            }
            catch (Exception e)
            {
                session.Log("Smart App Control warning failed (the install goes on): " + e);
                return ActionResult.Success;
            }
        }

        /// <summary>Deferred, as SYSTEM, after the service is installed: restart after 5 s, 30 s, then every 60 s (see <see cref="ServiceRecovery"/>). Never fails the install.</summary>
        [CustomAction]
        public static ActionResult FabxServiceRecovery(Session session)
        {
            try
            {
                ServiceRecovery.Apply(ServiceRecovery.ServiceName, ServiceRecovery.RestartDelaysMs, ServiceRecovery.ResetPeriodSeconds);
                session.Log("Service recovery set: restart after 5 s, 30 s, then every 60 s; counter reset after one day");
            }
            catch (Exception e)
            {
                session.Log("Could not set the service recovery (the install goes on, the service just has no automatic restart): " + e);
            }
            return ActionResult.Success;
        }

        /// <summary>Immediate, uninstall only: gathers what the deferred action needs and sets it as that action's CustomActionData.</summary>
        [CustomAction]
        public static ActionResult FabxPrepareUninstall(Session session)
        {
            try
            {
                var texts = new UninstallTexts
                {
                    QuestionOne = session["FabxTextQuestionOne"], QuestionMany = session["FabxTextQuestionMany"], More = session["FabxTextMore"],
                    QuarantineOne = session["FabxTextQuarantineOne"], QuarantineMany = session["FabxTextQuarantineMany"], LeftOver = session["FabxTextLeftOver"],
                };
                int.TryParse(session["UILevel"], out var level);
                var data = new CleanupData
                {
                    InstallFolder = session["INSTALLFOLDER"],
                    PendingProperty = session["FABX_PENDING"],
                    UiLevel = level,
                    Texts = texts,
                };
                var custom = new CustomActionData();
                foreach (var pair in data.ToDictionary()) custom[pair.Key] = pair.Value;
                session["FabxUninstallCleanup"] = custom.ToString();
            }
            catch (Exception e)
            {
                session.Log("FabxPrepareUninstall failed (the uninstall goes on): " + e);
            }
            return ActionResult.Success;
        }

        /// <summary>Deferred, no impersonation (SYSTEM), Return="ignore": the uninstall never fails because of this.</summary>
        [CustomAction]
        public static ActionResult FabxUninstallCleanup(Session session)
        {
            try
            {
                var custom = session.CustomActionData;
                var data = CleanupData.From(key => custom.ContainsKey(key) ? custom[key] : null);
                var env = new CleanupEnvironment
                {
                    Log = message => session.Log(message),
                    QuarantineFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FABX", "quarantine"),
                    EndHelpers = folder => FabxProcesses.EndAllIn(folder, message => session.Log(message)),
                    Message = (text, kind) => Show(session, text, kind),
                };
                UninstallCleanupRunner.Run(data, env);
            }
            catch (Exception e)
            {
                session.Log("FabxUninstallCleanup failed (the uninstall goes on): " + e);
            }
            return ActionResult.Success;
        }

        // The text goes in field 1 of a "[1]" template: MSI never reads a program's name as a format.
        private static Record TextRecord(string text)
        {
            var record = new Record(1);
            record.FormatString = "[1]";
            record[1] = text;
            return record;
        }

        private static UiAnswer Show(Session session, string text, MessageKind kind)
        {
            try
            {
                using var record = TextRecord(text);
                MessageResult result;
                switch (kind)
                {
                    case MessageKind.Question:
                        result = session.Message(InstallMessage.User | (InstallMessage)MessageButtons.YesNo | (InstallMessage)MessageIcon.Question | (InstallMessage)MessageDefaultButton.Button1, record);
                        return result == MessageResult.Yes ? UiAnswer.Yes : result == MessageResult.No ? UiAnswer.No : UiAnswer.Other;
                    case MessageKind.Warning:
                        session.Message(InstallMessage.User | (InstallMessage)MessageButtons.OK | (InstallMessage)MessageIcon.Warning, record);
                        return UiAnswer.Other;
                    default:
                        session.Message(InstallMessage.User | (InstallMessage)MessageButtons.OK | (InstallMessage)MessageIcon.Information, record);
                        return UiAnswer.Other;
                }
            }
            catch (Exception e)
            {
                session.Log("Could not show a message: " + e.Message);
                return UiAnswer.Other;
            }
        }
    }
}
