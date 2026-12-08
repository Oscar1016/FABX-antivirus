using System;
using System.IO;
using System.Linq;
using Fabx.Core.Identity;
using Fabx.Core.Rules;

namespace Fabx.Core.State
{
    public static class Approvals
    {
        /// <summary>
        /// A validly signed program is approved by signer + exe name (it survives updates); an unsigned or
        /// invalidly signed one only by its exact hash (an updated file is asked about again). Network
        /// approvals also cover every program inside an approved folder.
        /// </summary>
        public static bool IsApproved(FabxState state, ApprovalKind kind, ProcessIdentity who, string? resource)
        {
            var exe = ProcessRules.ExeName(who);
            var signed = IsSigned(who);
            return state.Approvals.Any(a =>
                a.Kind == kind
                && (resource is null || Same(a.Resource, resource))
                && ((signed && Same(a.Signer, who.Signature.Signer) && Same(a.ExeName, exe))
                    || (!signed && Same(a.Sha256, who.Sha256))
                    || (kind == ApprovalKind.Network && IsInside(who.ImagePath, a.Folder))));
        }

        /// <summary>The approval that matches this program from now on, chosen by its signature.</summary>
        public static Approval For(ApprovalKind kind, ProcessIdentity who, string? resource)
        {
            var approval = new Approval { Id = NewId(), Kind = kind, Resource = resource, CreatedUtc = DateTime.UtcNow };
            if (IsSigned(who))
            {
                approval.Signer = who.Signature.Signer;
                approval.ExeName = ProcessRules.ExeName(who);
            }
            else approval.Sha256 = who.Sha256;
            return approval;
        }

        public static string NewId() => Guid.NewGuid().ToString("N");

        private static bool IsSigned(ProcessIdentity who) =>
            who.Signature.State == SignatureState.Valid && !string.IsNullOrEmpty(who.Signature.Signer);

        /// <summary>
        /// Whether <see cref="For"/> yields an approval that can ever match this program: signer + exe name when validly
        /// signed, its hash otherwise. Without either, an approval would be stored and never used.
        /// </summary>
        public static bool CanApprove(ProcessIdentity who) =>
            IsSigned(who) ? ProcessRules.ExeName(who).Length > 0 : who.Sha256.Length > 0;

        // Empty never matches: an unreadable file has an empty hash, and that must not match anything.
        private static bool Same(string? a, string? b) =>
            !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static bool IsInside(string imagePath, string? folder)
        {
            if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(imagePath)) return false;
            try
            {
                var root = Path.GetFullPath(folder).TrimEnd('\\') + @"\";
                return Path.GetFullPath(imagePath).StartsWith(root, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
        }
    }
}
