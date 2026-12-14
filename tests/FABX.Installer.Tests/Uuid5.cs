using System;
using System.Security.Cryptography;
using System.Text;

namespace Fabx.Installer.Tests
{
    /// <summary>RFC 4122 name-based UUID (version 5, SHA-1): the same as the installer project computes for the ProductCode.</summary>
    internal static class Uuid5
    {
        public static string ProductCode(string namespaceGuid, string name)
        {
            var ns = new Guid(namespaceGuid).ToByteArray();
            // Guid bytes are little-endian in the first three groups; the hash wants network order
            Array.Reverse(ns, 0, 4); Array.Reverse(ns, 4, 2); Array.Reverse(ns, 6, 2);
            var data = Encoding.UTF8.GetBytes(name);
            var input = new byte[ns.Length + data.Length];
            ns.CopyTo(input, 0); data.CopyTo(input, ns.Length);
            byte[] hash;
            using (var sha = SHA1.Create()) hash = sha.ComputeHash(input);
            var b = new byte[16];
            Array.Copy(hash, b, 16);
            b[6] = (byte)((b[6] & 0x0F) | 0x50);
            b[8] = (byte)((b[8] & 0x3F) | 0x80);
            Array.Reverse(b, 0, 4); Array.Reverse(b, 4, 2); Array.Reverse(b, 6, 2);
            return "{" + new Guid(b).ToString().ToUpperInvariant() + "}";
        }
    }
}
