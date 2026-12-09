using System;
using System.IO;

namespace Fabx.Core.Ipc
{
    public static class Authorization
    {
        public const string ApproveExe = "FABX.Approve.exe";
        public const string TrayExe = "FABX.Tray.exe";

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
