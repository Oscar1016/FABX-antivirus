namespace Fabx.Core.Ipc
{
    public static class PipeNames
    {
        /// <summary>The name of the service's pipe: <c>\\.\pipe\FABX</c>.</summary>
        public const string Main = "FABX";

        /// <summary>Who may do what on the pipe: SYSTEM and Administrators everything, any signed-in user only read and write (no right to create an instance).</summary>
        public const string Dacl = "D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;0x12019b;;;AU)";

        /// <summary>The DACL above and Administrators as the explicit owner, whatever the default owner of the creator's token is.</summary>
        public const string Sddl = "O:BA" + Dacl;
    }
}
