using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

namespace Fabx.Tray
{
    /// <summary>
    /// The signature of a published version. The list of hashes (SHA256SUMS.txt) is signed on the maintainer's PC with a key that has never been
    /// on GitHub (tools\release): whoever took over the GitHub account could publish anything, but FABX would not install it.
    /// ECDSA P-256 with SHA-256; the file is the 64 bytes of the signature in base64.
    /// </summary>
    internal static class ReleaseSignature
    {
        public const string FileName = "SHA256SUMS.txt.sig";

        /// <summary>
        /// The public keys FABX trusts: X and Y (64 bytes) in base64. More than one only while a key is being replaced: a version signed with the
        /// old one brings the new one.
        /// </summary>
        internal static readonly IReadOnlyList<string> Keys = new[]
        {
            "CO3vgaMiqF8BtcMlwksMkoSpWYLnKt/W7Bpc4Wz7HpPYsWGXUwsloO4642vfPM4KCEGy9Ck2JX/RdaFHQv7jAw==",   // 2026-12-25
        };

        /// <summary>Whether one of these keys signed exactly these bytes. Never throws.</summary>
        internal static bool IsValid(byte[] signed, string signature, IEnumerable<string> keys)
        {
            byte[] bytes;
            try { bytes = Convert.FromBase64String(signature.Trim()); }
            catch (FormatException) { return false; }
            return bytes.Length == 64 && keys.Any(key => IsFrom(key, signed, bytes));
        }

        private static bool IsFrom(string key, byte[] signed, byte[] signature)
        {
            try
            {
                var point = Convert.FromBase64String(key);
                if (point.Length != 64) return false;
                using var ecdsa = ECDsa.Create(new ECParameters
                {
                    Curve = ECCurve.NamedCurves.nistP256,
                    Q = new ECPoint { X = point.Take(32).ToArray(), Y = point.Skip(32).ToArray() },
                });
                return ecdsa.VerifyData(signed, signature, HashAlgorithmName.SHA256);
            }
            catch (Exception e) when (e is CryptographicException or FormatException or PlatformNotSupportedException) { return false; }   // the last one: not a point of the curve
        }
    }
}
