using System;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Fabx.Core.Native;

namespace Fabx.Core.Ipc
{
    /// <summary>What can be known about a client right after it connects, before reading anything from it.</summary>
    internal sealed record IdentifiedClient(int Pid, string Image, int ProcessSession, bool ProcessElevated);

    /// <summary>Who is on the other end of the pipe, read from Windows and never from the message.</summary>
    internal static class PipePeers
    {
        private const string AdministratorsSid = "S-1-5-32-544";

        /// <summary>
        /// The client's process: pid, image, session and whether its own token is elevated. Null when it cannot be identified, or when
        /// the process started after the connection was accepted (the pid was reused by another program).
        /// </summary>
        public static IdentifiedClient? Identify(NamedPipeServerStream pipe, DateTime acceptedUtc)
        {
            if (!NativeMethods.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid)) return null;
            using var process = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, (int)pid);
            if (process.IsInvalid) return null;
            if (!NativeMethods.GetProcessTimes(process, out var creation, out _, out _, out _)) return null;
            if (DateTime.FromFileTimeUtc(creation) > acceptedUtc) return null;
            var size = 1024;
            var name = new StringBuilder(size);
            if (!NativeMethods.QueryFullProcessImageName(process, 0, name, ref size)) return null;
            if (!NativeMethods.ProcessIdToSessionId(pid, out var session)) return null;

            var processElevated = false;
            if (NativeMethods.OpenProcessToken(process, NativeMethods.TOKEN_QUERY, out var token))
                using (token)
                    processElevated = NativeMethods.GetTokenInformation(token, NativeMethods.TokenElevation, out var e, sizeof(int), out _) && e != 0;
            return new IdentifiedClient((int)pid, name.ToString(), (int)session, processElevated);
        }

        /// <summary>True when the process started after the connection was accepted (its pid was reused), or its start time cannot be read.</summary>
        public static bool StartedAfter(Microsoft.Win32.SafeHandles.SafeProcessHandle process, DateTime acceptedUtc) =>
            !NativeMethods.GetProcessTimes(process, out var creation, out _, out _, out _) || DateTime.FromFileTimeUtc(creation) > acceptedUtc;

        /// <summary>
        /// The client of a connection, with the facts of the connection's own token. Call it after reading the request (impersonation
        /// needs a read first). Null when the token cannot be read or its session is not the process's.
        /// <see cref="PeerInfo.Elevated"/> needs all of: the process token elevated, the connection token elevated, and the
        /// Administrators group enabled in it.
        /// </summary>
        public static PeerInfo? ClientOf(NamedPipeServerStream pipe, IdentifiedClient client)
        {
            ConnectionToken? facts = null;
            try { pipe.RunAsClient(() => facts = ReadThreadToken()); }
            catch (Exception e) when (e is System.IO.IOException || e is InvalidOperationException || e is UnauthorizedAccessException) { return null; }
            if (facts == null || facts.Session != client.ProcessSession) return null;
            return new PeerInfo(client.Pid, client.Image, client.ProcessSession, client.ProcessElevated && facts.Elevated && facts.AdministratorsEnabled);
        }

        /// <summary>The full path of the program that created the pipe the client is connected to.</summary>
        /// <remarks>
        /// Read from the process when this user may open it (an administrator, a test). A standard user may not open a process that
        /// runs as SYSTEM: then, if that process is the one the service manager runs FABX's service in, the answer is that service's
        /// program. Without this, the tray of every real install took FABX's service for another program and never connected.
        /// </remarks>
        public static string? ServerImageOf(NamedPipeClientStream pipe)
        {
            if (!NativeMethods.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid)) return null;
            return ImageOfProcess((int)pid) ?? ServiceImages.ImageIfServiceRunsIn(ServiceImages.FabxService, (int)pid);
        }

        private static string? ImageOfProcess(int pid)
        {
            using var process = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (process.IsInvalid) return null;
            var size = 1024;
            var name = new StringBuilder(size);
            return NativeMethods.QueryFullProcessImageName(process, 0, name, ref size) ? name.ToString() : null;
        }

        /// <summary>The owner SID of the pipe the client opened ("S-1-5-..."), or null.</summary>
        public static string? ServerOwnerOf(NamedPipeClientStream pipe)
        {
            var error = NativeMethods.GetSecurityInfo(pipe.SafePipeHandle, NativeMethods.SE_KERNEL_OBJECT, NativeMethods.OWNER_SECURITY_INFORMATION,
                out var owner, out _, out _, out _, out var descriptor);
            if (error != 0) return null;
            try { return owner == IntPtr.Zero ? null : new SecurityIdentifier(owner).Value; }
            finally { NativeMethods.LocalFree(descriptor); }
        }

        private sealed record ConnectionToken(bool Elevated, bool AdministratorsEnabled, int Session);

        /// <summary>
        /// The token the thread is impersonating (the client's). There is no fallback to the process token: if the thread has none,
        /// the answer is null.
        /// </summary>
        private static ConnectionToken? ReadThreadToken()
        {
            if (!NativeMethods.OpenThreadToken(NativeMethods.GetCurrentThread(), NativeMethods.TOKEN_QUERY, true, out var token)) return null;
            using (token)
            {
                if (!NativeMethods.GetTokenInformation(token, NativeMethods.TokenElevation, out var elevated, sizeof(int), out _)) return null;
                if (!NativeMethods.GetTokenInformation(token, NativeMethods.TokenSessionId, out var session, sizeof(int), out _)) return null;
                return new ConnectionToken(elevated != 0, AdministratorsEnabled(token), session);
            }
        }

        private static bool AdministratorsEnabled(Microsoft.Win32.SafeHandles.SafeAccessTokenHandle token)
        {
            NativeMethods.GetTokenInformation(token, NativeMethods.TokenGroups, IntPtr.Zero, 0, out var needed);
            if (needed <= 0) return false;
            var buffer = Marshal.AllocHGlobal(needed);
            try
            {
                if (!NativeMethods.GetTokenInformation(token, NativeMethods.TokenGroups, buffer, needed, out _)) return false;
                var count = Marshal.ReadInt32(buffer);
                var first = buffer + IntPtr.Size;                           // TOKEN_GROUPS: DWORD count, then (aligned) SID_AND_ATTRIBUTES[]
                var entrySize = Marshal.SizeOf<NativeMethods.SID_AND_ATTRIBUTES>();
                for (var i = 0; i < count; i++)
                {
                    var entry = first + i * entrySize;
                    var sid = Marshal.ReadIntPtr(entry);
                    var attributes = (uint)Marshal.ReadInt32(entry, (int)Marshal.OffsetOf<NativeMethods.SID_AND_ATTRIBUTES>(nameof(NativeMethods.SID_AND_ATTRIBUTES.Attributes)));
                    if ((attributes & NativeMethods.SE_GROUP_ENABLED) == 0 || (attributes & NativeMethods.SE_GROUP_USE_FOR_DENY_ONLY) != 0) continue;
                    if (new SecurityIdentifier(sid).Value == AdministratorsSid) return true;
                }
                return false;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }
}
