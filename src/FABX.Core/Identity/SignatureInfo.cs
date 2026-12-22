namespace Fabx.Core.Identity
{
    public enum SignatureState
    {
        Unsigned,
        Valid,
        Invalid,
    }

    /// <summary>The text a signature state is saved and sent as ("Valid", "Invalid", "Unsigned"; "" when unknown).</summary>
    internal static class SignatureStates
    {
        public static SignatureState? Parse(string? text) => text switch
        {
            nameof(SignatureState.Valid) => SignatureState.Valid,
            nameof(SignatureState.Invalid) => SignatureState.Invalid,
            nameof(SignatureState.Unsigned) => SignatureState.Unsigned,
            _ => null,
        };

        public static string TextOf(SignatureState? state) => state?.ToString() ?? "";
    }

    /// <param name="State">Whether the file carries a valid Authenticode signature (embedded or from a Windows catalog).</param>
    /// <param name="Signer">Simple display name of the signing certificate, e.g. "Microsoft Windows" or "Google LLC"; null when unsigned.</param>
    public sealed record SignatureInfo(SignatureState State, string? Signer)
    {
        public static readonly SignatureInfo Unsigned = new(SignatureState.Unsigned, null);
    }
}
