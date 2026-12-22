using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Fabx.Installer.Actions
{
    internal enum MessageKind { Question, Info, Warning }

    /// <summary>What the uninstall needs from the machine; the entry points give the real ones, the tests their own.</summary>
    internal sealed class CleanupEnvironment
    {
        public Action<string> Log { get; set; } = _ => { };
        public Func<string, string, TimeSpan, ProcessResult> Run { get; set; } = ProcessRunner.Run;
        public Func<string, int> CountQuarantine { get; set; } = folder => QuarantineCounter.Count(folder);
        public Action<string> EndHelpers { get; set; } = folder => FabxProcesses.EndAllIn(folder, _ => { });
        /// <summary>Shows a message (no UI: Other) and returns the answer.</summary>
        public Func<string, MessageKind, UiAnswer> Message { get; set; } = (_, _) => UiAnswer.Other;
        /// <summary>The quarantine folder (<c>%ProgramData%\FABX\quarantine</c>).</summary>
        public string QuarantineFolder { get; set; } = "";
        public Func<string, bool> FileExists { get; set; } = File.Exists;
        public string ProgramFilesFolder { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    }

    /// <summary>
    /// The uninstall, step by step, without MSI: it never throws and never fails the uninstall. See Uninstall.wxs for the
    /// order and for what happens when the uninstall itself is rolled back.
    /// </summary>
    internal static class UninstallCleanupRunner
    {
        public static readonly TimeSpan PendingTimeout = TimeSpan.FromSeconds(60);
        public static readonly TimeSpan CleanupTimeout = TimeSpan.FromMinutes(5);
        // The service's lines, in either language it may print them.
        private static readonly string[] LeftMarkers = { "Se ha dejado:", "Left behind:" };
        private static readonly string[] StatePrefixes = { "Carpeta de estado:", "State folder:" };

        public static void Run(CleanupData data, CleanupEnvironment env)
        {
            try { RunCore(data, env); }
            catch (Exception e) { env.Log("FABX uninstall cleanup failed unexpectedly (the uninstall goes on): " + e); }
        }

        private static void RunCore(CleanupData data, CleanupEnvironment env)
        {
            var folder = InstallFolder.Resolve(data.InstallFolder, env.FileExists, env.ProgramFilesFolder, env.Log);
            if (folder is null) return;   // nothing to run, and no program to end: the uninstall goes on
            var service = folder + InstallFolder.ServiceExe;

            // 1. Which frozen programs wait.
            var known = false;
            IReadOnlyList<string> names = Array.Empty<string>();
            var language = " --lang " + data.Language;
            var pending = env.Run(service, "--pending" + language, PendingTimeout);
            LogResult(env, "--pending", pending);
            if (pending.Started && !pending.TimedOut && pending.ExitCode == 0 && PendingList.TryParse(pending.Output, out var parsed))
            {
                known = true;
                names = parsed;
            }
            else env.Log("Cannot know which programs are frozen: no question, they are closed.");

            // 2. The quarantine, 3. the decision.
            var files = env.CountQuarantine(env.QuarantineFolder);
            env.Log($"Frozen programs: {names.Count}; quarantined files: {files}; UILevel: {data.UiLevel}; FABX_PENDING: '{data.PendingProperty}'");
            var decision = UninstallDecision.Decide(data.PendingProperty, data.UiLevel, known, names.Count, files);
            var choice = decision.Choice;
            switch (decision.Prompt)
            {
                case Prompt.AskPending:
                    var answer = env.Message(data.Texts.Question(names, files), MessageKind.Question);
                    choice = UninstallDecision.FromAnswer(answer);
                    env.Log($"Answer: {answer} -> {choice}");
                    break;
                case Prompt.InformQuarantine:
                    env.Message(data.Texts.QuarantineLine(files), MessageKind.Info);
                    break;
            }

            // 4. The tray and the helper must not hold files.
            env.EndHelpers(folder);

            // 5. The cleanup itself.
            var verb = choice == Choice.Resume ? "--resume" : "--close";
            var result = env.Run(service, "--uninstall-cleanup " + verb + language, CleanupTimeout);
            LogResult(env, "--uninstall-cleanup " + verb, result);
            if (result.Started && !result.TimedOut && result.ExitCode == 0) return;

            var details = Details(result);
            env.Log("The cleanup did not finish: " + details);
            if (data.UiLevel >= UninstallDecision.MinimumUiLevelToAsk) env.Message(data.Texts.Left(details, StateOutcome(result)), MessageKind.Warning);
        }

        private static void LogResult(CleanupEnvironment env, string what, ProcessResult r)
        {
            env.Log(r.Started
                ? $"FABX.Service.exe {what}: exit {r.ExitCode}{(r.TimedOut ? " (timed out, ended)" : "")}"
                : $"FABX.Service.exe {what}: could not start ({r.Error.Trim()})");
            foreach (var line in Lines(r.Output)) env.Log("  out: " + line);
            foreach (var line in Lines(r.Error)) env.Log("  err: " + line);
        }

        private static IEnumerable<string> Lines(string text) =>
            text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => l.Length > 0);

        /// <summary>What the cleanup's line "Carpeta de estado: borrada|conservada|conservada (estado dañado)" (or its English one) says; Unknown without it.</summary>
        internal static StateFolderOutcome StateOutcome(ProcessResult r)
        {
            if (!r.Started || r.TimedOut) return StateFolderOutcome.Unknown;
            foreach (var line in Lines(r.Output).Reverse())
            {
                var prefix = StatePrefixes.FirstOrDefault(p => line.StartsWith(p, StringComparison.OrdinalIgnoreCase));
                if (prefix is null) continue;
                switch (line.Substring(prefix.Length).Trim().ToLowerInvariant())
                {
                    case "borrada": case "deleted": return StateFolderOutcome.Deleted;
                    case "conservada (estado dañado)": case "kept (damaged state)": return StateFolderOutcome.Damaged;
                    case "conservada": case "kept": return StateFolderOutcome.Kept;
                    default: return StateFolderOutcome.Unknown;
                }
            }
            return StateFolderOutcome.Unknown;
        }

        /// <summary>The lines the cleanup printed after "Se ha dejado:"; else what it said on the error output; else why it did not run.</summary>
        internal static string Details(ProcessResult r)
        {
            if (!r.Started) return r.Error.Trim();
            if (r.TimedOut) return "timeout";
            var output = Lines(r.Output).ToList();
            var marker = output.FindIndex(l => LeftMarkers.Contains(l, StringComparer.OrdinalIgnoreCase));
            var left = marker >= 0 ? output.Skip(marker + 1).ToList() : new List<string>();
            if (left.Count == 0) left = Lines(r.Error).ToList();
            if (left.Count == 0) left.Add("exit " + r.ExitCode);
            return string.Join("\n", left.Take(8)) + (left.Count > 8 ? "\n..." : "");
        }
    }
}
