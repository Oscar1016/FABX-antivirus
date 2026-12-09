using System;
using System.IO.Pipes;
using System.Text;
using Fabx.Core.Native;
using Microsoft.Win32.SafeHandles;

namespace Fabx.Core.Ipc
{
    /// <summary>Who is on the other end of the pipe, read from Windows and never from the message.</summary>
    internal static class PipePeers
    {
        /// <summary>
        /// The client of a connection. Call it after reading the request (impersonation needs a read first).
        /// Null when the client cannot be identified.
        /// </summary>
        public static PeerInfo? ClientOf(NamedPipeServerStream pipe)
        {
            if (!NativeMethods.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid)) return null;
            var image = ImageOf(pid);
            if (image == null) return null;
            if (!NativeMethods.ProcessIdToSessionId(pid, out var session)) return null;

            var elevated = false;
            try { pipe.RunAsClient(() => elevated = ThreadTokenIsElevated()); }
            catch (Exception e) when (e is System.IO.IOException || e is InvalidOperationException || e is UnauthorizedAccessException) { return null; }
            return new PeerInfo((int)pid, image, (int)session, elevated);
        }

        /// <summary>The full path of the program that created the pipe the client is connected to.</summary>
        public static string? ServerImageOf(NamedPipeClientStream pipe)
        {
            if (!NativeMethods.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid)) return null;
            return ImageOf(pid);
        }

        private static string? ImageOf(uint pid)
        {
            using var process = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, (int)pid);
            if (process.IsInvalid) return null;
            var size = 1024;
            var name = new StringBuilder(size);
            return NativeMethods.QueryFullProcessImageName(process, 0, name, ref size) ? name.ToString() : null;
        }

        /// <summary>
        /// Whether the token the thread is impersonating (the client's) is a full administrator token. A token filtered by UAC
        /// is not elevated. There is no fallback to the process token: if the thread has none, the answer is false.
        /// </summary>
        private static bool ThreadTokenIsElevated()
        {
            if (!NativeMethods.OpenThreadToken(NativeMethods.GetCurrentThread(), NativeMethods.TOKEN_QUERY, true, out var token)) return false;
            using (token)
                return NativeMethods.GetTokenInformation(token, NativeMethods.TokenElevation, out var elevated, sizeof(int), out _) && elevated != 0;
        }
    }
}
