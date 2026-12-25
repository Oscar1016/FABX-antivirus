namespace Fabx.Ui
{
    /// <summary>The ids the windows hand back through <c>Chosen</c>; the tray maps them to pipe calls.</summary>
    public static class Actions
    {
        public const string Close = "close";
        public const string Allow = "allow";
        public const string Yes = "yes";
        public const string Cancel = "cancel";
        /// <summary>Download and install the new version.</summary>
        public const string Update = "update";
        /// <summary>Followed by ":" and the approval id.</summary>
        public const string RemoveApproval = "removeApproval";
        /// <summary>Followed by ":" and the path of the program that gets its internet back.</summary>
        public const string ReturnNetwork = "returnNetwork";
    }

    /// <summary>A button: what it says, what it returns and whether the service will ask Windows (UAC) for it.</summary>
    public sealed record ViewAction(string Id, string Text, bool NeedsUac);
}
