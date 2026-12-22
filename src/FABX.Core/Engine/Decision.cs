using Fabx.Core.Localization;

namespace Fabx.Core.Engine
{
    public enum Verdict
    {
        Ignore,
        /// <summary>Written to the history only.</summary>
        LogOnly,
        /// <summary>The user is told, nothing is frozen.</summary>
        AlertOnly,
        Freeze,
    }

    /// <param name="Text">Why, from the message catalog, for the history and the alert.</param>
    /// <param name="IncludeParent">Freeze the parent (and its tree) too: it launched the culprit on purpose.</param>
    /// <param name="RetireDecoy">The real application opened its decoy: remove the decoy after acting.</param>
    /// <param name="SignedProgram">An alert about a validly signed program (it only warns): the engine shows the same one to the tray once a day.</param>
    public sealed record Decision(Verdict Verdict, ReasonText Text, bool IncludeParent = false, bool RetireDecoy = false, bool SignedProgram = false)
    {
        /// <summary>The Spanish text of <see cref="Text"/>.</summary>
        public string Reason => Text.Es;
    }
}
