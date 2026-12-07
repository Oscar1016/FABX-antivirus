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
        /// <summary>Freeze, and tell the user an unsigned program asked for administrator rights.</summary>
        FreezeAndWarnAdmin,
        /// <summary>Layer 3: no internet until the user approves it.</summary>
        QuarantineNetwork,
    }

    /// <param name="Reason">Short Spanish text for the history and the alert.</param>
    public sealed record Decision(Verdict Verdict, string Reason);
}
