using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Fabx.Installer.Actions
{
    /// <summary>What the cleanup said about the state folder (its "Carpeta de estado: ..." line); Unknown when it said nothing.</summary>
    internal enum StateFolderOutcome { Unknown, Deleted, Kept, Damaged }

    /// <summary>
    /// The texts of the uninstall (they come from the .wxl files, one language per MSI). Placeholders are <c>@NAME@</c>, never
    /// <c>{0}</c>: the texts pass through MSI properties, where braces and brackets mean something.
    /// </summary>
    internal sealed class UninstallTexts
    {
        public const int MaxNames = 10;

        public string QuestionOne { get; set; } = "";       // @NAMES@
        public string QuestionMany { get; set; } = "";      // @COUNT@, @NAMES@
        public string More { get; set; } = "";              // @MORE@
        public string QuarantineOne { get; set; } = "";
        public string QuarantineMany { get; set; } = "";    // @FILES@
        public string LeftOver { get; set; } = "";          // @DETAILS@: the folder is gone (or the cleanup said nothing about it), something else was left
        public string LeftKept { get; set; } = "";          // @DETAILS@: the state folder was kept
        public string LeftDamaged { get; set; } = "";       // @DETAILS@: the state is damaged, decoys of an earlier install may still be there

        private static readonly Regex Placeholder = new("@([A-Z]+)@", RegexOptions.Compiled);

        /// <summary>Fills the placeholders in one pass: what is inserted is never scanned again (a program called "@COUNT@" stays as it is).</summary>
        internal static string Fill(string template, IReadOnlyDictionary<string, string> values) =>
            Placeholder.Replace(template, m => values.TryGetValue(m.Groups[1].Value, out var v) ? v : m.Value);

        private static string Number(int n) => n.ToString(CultureInfo.InvariantCulture);

        /// <summary>The question about the frozen programs; adds the quarantine line when there are files in the quarantine.</summary>
        public string Question(IReadOnlyList<string> names, int quarantineFiles)
        {
            var shown = string.Join(", ", names.Take(MaxNames));
            if (names.Count > MaxNames) shown += ", " + Fill(More, new Dictionary<string, string> { ["MORE"] = Number(names.Count - MaxNames) });
            var values = new Dictionary<string, string> { ["COUNT"] = Number(names.Count), ["NAMES"] = shown };
            var text = Fill(names.Count == 1 ? QuestionOne : QuestionMany, values);
            var quarantine = QuarantineLine(quarantineFiles);
            return quarantine.Length == 0 ? text : text + "\n\n" + quarantine;
        }

        /// <summary>"The K files FABX set aside will be deleted"; empty when there are none.</summary>
        public string QuarantineLine(int files) =>
            files <= 0 ? "" : Fill(files == 1 ? QuarantineOne : QuarantineMany, new Dictionary<string, string> { ["FILES"] = Number(files) });

        public string Left(string details) => Left(details, StateFolderOutcome.Unknown);

        /// <summary>The warning for what the cleanup said about the state folder; no line (Unknown) gives the "deleted but something left" text.</summary>
        public string Left(string details, StateFolderOutcome outcome) =>
            Fill(outcome == StateFolderOutcome.Kept ? LeftKept : outcome == StateFolderOutcome.Damaged ? LeftDamaged : LeftOver,
                new Dictionary<string, string> { ["DETAILS"] = details });

        // ---- through the MSI properties / CustomActionData ----

        internal static readonly string[] Keys = { "QuestionOne", "QuestionMany", "More", "QuarantineOne", "QuarantineMany", "LeftOver", "LeftKept", "LeftDamaged" };

        public IDictionary<string, string> ToDictionary() => new Dictionary<string, string>
        {
            ["QuestionOne"] = QuestionOne,
            ["QuestionMany"] = QuestionMany,
            ["More"] = More,
            ["QuarantineOne"] = QuarantineOne,
            ["QuarantineMany"] = QuarantineMany,
            ["LeftOver"] = LeftOver,
            ["LeftKept"] = LeftKept,
            ["LeftDamaged"] = LeftDamaged,
        };

        public static UninstallTexts From(Func<string, string?> get) => new()
        {
            QuestionOne = get("QuestionOne") ?? "",
            QuestionMany = get("QuestionMany") ?? "",
            More = get("More") ?? "",
            QuarantineOne = get("QuarantineOne") ?? "",
            QuarantineMany = get("QuarantineMany") ?? "",
            LeftOver = get("LeftOver") ?? "",
            LeftKept = get("LeftKept") ?? "",
            LeftDamaged = get("LeftDamaged") ?? "",
        };
    }
}
