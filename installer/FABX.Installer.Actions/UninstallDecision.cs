using System;

namespace Fabx.Installer.Actions
{
    public enum Choice { Close, Resume }

    public enum Prompt
    {
        None,
        /// <summary>Yes/No: close the frozen programs or let them go on.</summary>
        AskPending,
        /// <summary>OK only: tell that the quarantined files are deleted.</summary>
        InformQuarantine,
    }

    public enum UiAnswer { Yes, No, Other }

    /// <summary>What the uninstall does about the programs FABX froze, and whether it asks.</summary>
    internal readonly struct Decision
    {
        public Decision(Prompt prompt, Choice choice) { Prompt = prompt; Choice = choice; }
        public Prompt Prompt { get; }
        /// <summary>What is done when nobody is asked (or the answer is neither yes nor no).</summary>
        public Choice Choice { get; }
    }

    internal static class UninstallDecision
    {
        /// <summary>Basic UI and above (3+): Settings uninstalls with basic UI, silent is 2 (INSTALLUILEVEL_NONE).</summary>
        public const int MinimumUiLevelToAsk = 3;

        /// <summary><c>FABX_PENDING</c>: <c>close</c> or <c>resume</c> (any case); anything else counts as not given.</summary>
        public static Choice? FromProperty(string? value)
        {
            var v = (value ?? "").Trim();
            if (v.Equals("close", StringComparison.OrdinalIgnoreCase)) return Choice.Close;
            if (v.Equals("resume", StringComparison.OrdinalIgnoreCase)) return Choice.Resume;
            return null;
        }

        /// <param name="property">The raw <c>FABX_PENDING</c>.</param>
        /// <param name="pendingKnown">False when <c>--pending</c> could not say (exit 3 or anything else).</param>
        public static Decision Decide(string? property, int uiLevel, bool pendingKnown, int pendingCount, int quarantineFiles)
        {
            if (FromProperty(property) is { } given) return new Decision(Prompt.None, given);   // the command line decides: no question
            var canAsk = uiLevel >= MinimumUiLevelToAsk;
            if (pendingKnown && pendingCount > 0 && canAsk) return new Decision(Prompt.AskPending, Choice.Close);
            if (canAsk && quarantineFiles > 0) return new Decision(Prompt.InformQuarantine, Choice.Close);
            return new Decision(Prompt.None, Choice.Close);   // never leave anything frozen
        }

        /// <summary>Yes closes, No lets them go on; anything else (0, no UI, cancel) closes.</summary>
        public static Choice FromAnswer(UiAnswer answer) => answer == UiAnswer.No ? Choice.Resume : Choice.Close;
    }
}
