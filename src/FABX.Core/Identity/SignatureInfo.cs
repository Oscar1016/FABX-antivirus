namespace Fabx.Core.Identity
{
    public enum SignatureState
    {
        Unsigned,
        Valid,
        Invalid,
    }

    /// <param name="State">Whether the file carries a valid Authenticode signature (embedded or from a Windows catalog).</param>
    /// <param name="Signer">Simple display name of the signing certificate, e.g. "Microsoft Windows" or "Google LLC"; null when unsigned.</param>
    public sealed record SignatureInfo(SignatureState State, string? Signer)
    {
        public static readonly SignatureInfo Unsigned = new(SignatureState.Unsigned, null);
    }
}
