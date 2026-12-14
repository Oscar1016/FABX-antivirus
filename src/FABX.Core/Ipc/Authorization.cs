using System;
using System.IO;

namespace Fabx.Core.Ipc
{
    public static class Authorization
    {
        public const string ApproveExe = "FABX.Approve.exe";
        public const string TrayExe = "FABX.Tray.exe";
        public const string ServiceExe = "FABX.Service.exe";

        /// <summary>
        /// True only for FABX's own approval helper, tray and service, directly in the trusted folder (not the fake stealer, not a subfolder,
        /// not a sibling folder whose name starts the same). Name and folder only: whether the folder is safe is the caller's to check.
        /// </summary>
        public static bool IsOwnProgram(string? imagePath, string? trustedDirectory)
        {
            if (string.IsNullOrWhiteSpace(trustedDirectory) || string.IsNullOrWhiteSpace(imagePath)) return false;
            var dir = trustedDirectory!.TrimEnd('\\', '/');
            return Same(imagePath!, dir + "\\" + ApproveExe) || Same(imagePath!, dir + "\\" + TrayExe) || Same(imagePath!, dir + "\\" + ServiceExe);
        }

        /// <summary>
        /// What a client may do. Only the exact programs in the trusted folder count; anything that lets something
        /// through (the approval helper) needs its token elevated, checked on the connection itself.
        /// </summary>
        public static PeerLevel LevelOf(PeerInfo peer, string trustedDirectory)
        {
            if (string.IsNullOrWhiteSpace(trustedDirectory) || string.IsNullOrWhiteSpace(peer.ImagePath)) return PeerLevel.Refused;
            var dir = trustedDirectory.TrimEnd('\\', '/');
            if (Same(peer.ImagePath, dir + "\\" + ApproveExe)) return peer.Elevated ? PeerLevel.Elevated : PeerLevel.Tray;
            if (Same(peer.ImagePath, dir + "\\" + TrayExe)) return PeerLevel.Tray;
            return PeerLevel.Refused;
        }

        public static bool Allows(PeerLevel level, string op)
        {
            var min = Ops.MinLevel(op);
            return min != null && level != PeerLevel.Refused && level >= min.Value;
        }

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }
}
