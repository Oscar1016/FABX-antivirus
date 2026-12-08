using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using static Fabx.Core.Native.NativeMethods;

namespace Fabx.Core.Identity
{
    /// <summary>What can be read about a process cheaply (no hashing) the moment an event arrives.</summary>
    public sealed record ProcessSnapshot(int Pid, DateTime StartTimeUtc, string ImagePath);

    /// <summary>Who a process is, captured at one moment (PIDs get reused, so capture early).</summary>
    public sealed record ProcessIdentity(
        int Pid,
        int ParentPid,
        string ImagePath,
        string Sha256,
        SignatureInfo Signature,
        DateTime StartTimeUtc,
        bool IsElevated = false)
    {
        /// <summary>
        /// Returns null if the process does not exist, has exited, cannot be opened, or — when
        /// <paramref name="notStartedAfterUtc"/> is given — started after that moment (its PID was reused).
        /// If the process is alive but its image path cannot be read, ImagePath is empty. Never throws.
        /// </summary>
        public static ProcessIdentity? Capture(int pid, DateTime? notStartedAfterUtc = null)
        {
            using var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (handle.IsInvalid) return null;
            if (!GetExitCodeProcess(handle, out var exitCode) || exitCode != STILL_ACTIVE) return null;

            var start = GetProcessTimes(handle, out var creation, out _, out _, out _)
                ? DateTime.FromFileTimeUtc(creation)
                : DateTime.MinValue;
            if (notStartedAfterUtc is { } limit && start > limit) return null;

            var imagePath = ImagePathOf(handle) ?? string.Empty;

            var parent = NtQueryInformationProcess(handle, 0, out var basic, Marshal.SizeOf<PROCESS_BASIC_INFORMATION>(), out _) == 0
                ? basic.InheritedFromUniqueProcessId.ToInt32()
                : 0;

            var elevated = IsElevatedProcess(handle);

            return imagePath.Length == 0
                ? new ProcessIdentity(pid, parent, imagePath, string.Empty, SignatureInfo.Unsigned, start, elevated)
                : new ProcessIdentity(pid, parent, imagePath, Sha256Of(imagePath), FileSignature.Check(imagePath), start, elevated);
        }

        // False when the token cannot be read (e.g. another user's process seen without rights).
        private static bool IsElevatedProcess(Microsoft.Win32.SafeHandles.SafeProcessHandle handle)
        {
            if (!OpenProcessToken(handle, TOKEN_QUERY, out var token)) return false;
            using (token)
                return GetTokenInformation(token, TokenElevation, out var elevation, sizeof(int), out _) && elevation != 0;
        }

        /// <summary>Start time and image path of a running process, or null if it is gone. Cheap: no hashing.</summary>
        public static ProcessSnapshot? Peek(int pid)
        {
            using var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (handle.IsInvalid) return null;
            if (!GetExitCodeProcess(handle, out var exitCode) || exitCode != STILL_ACTIVE) return null;
            if (!GetProcessTimes(handle, out var creation, out _, out _, out _)) return null;
            return new ProcessSnapshot(pid, DateTime.FromFileTimeUtc(creation), ImagePathOf(handle) ?? string.Empty);
        }

        /// <summary>
        /// The identity of a process that has already exited, from its image file (still on disk): hash and
        /// signature are real, elevation is unknown (false). Never throws.
        /// </summary>
        public static ProcessIdentity FromImage(ProcessSnapshot snapshot) =>
            snapshot.ImagePath.Length == 0
                ? new ProcessIdentity(snapshot.Pid, 0, string.Empty, string.Empty, SignatureInfo.Unsigned, snapshot.StartTimeUtc)
                : new ProcessIdentity(snapshot.Pid, 0, snapshot.ImagePath, Sha256Of(snapshot.ImagePath), FileSignature.Check(snapshot.ImagePath), snapshot.StartTimeUtc);

        /// <summary>When a running process started, or null if it does not exist, has exited or cannot be opened. Cheap: no hashing.</summary>
        public static DateTime? StartTimeOf(int pid)
        {
            using var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (handle.IsInvalid) return null;
            if (!GetExitCodeProcess(handle, out var exitCode) || exitCode != STILL_ACTIVE) return null;
            return GetProcessTimes(handle, out var creation, out _, out _, out _) ? DateTime.FromFileTimeUtc(creation) : null;
        }

        /// <summary>
        /// The PID of the process that started a running process (it may have exited since, and its PID been
        /// reused), and when this one started; null if it does not exist, has exited or cannot be opened. Cheap.
        /// </summary>
        public static (int ParentPid, DateTime StartTimeUtc)? ParentOf(int pid)
        {
            using var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (handle.IsInvalid) return null;
            if (!GetExitCodeProcess(handle, out var exitCode) || exitCode != STILL_ACTIVE) return null;
            if (!GetProcessTimes(handle, out var creation, out _, out _, out _)) return null;
            if (NtQueryInformationProcess(handle, 0, out var basic, Marshal.SizeOf<PROCESS_BASIC_INFORMATION>(), out _) != 0) return null;
            return (basic.InheritedFromUniqueProcessId.ToInt32(), DateTime.FromFileTimeUtc(creation));
        }

        /// <summary>
        /// The command line a running process was started with (class 60 of NtQueryInformationProcess, which
        /// needs only limited query rights), or null if it cannot be read. Never throws.
        /// </summary>
        public static string? CommandLineOf(int pid)
        {
            using var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (handle.IsInvalid) return null;
            var size = 0;
            var status = NtQueryInformationProcess(handle, ProcessCommandLineInformation, IntPtr.Zero, 0, out size);
            if (status != STATUS_INFO_LENGTH_MISMATCH || size <= 0 || size > 1 << 20) return null;
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (NtQueryInformationProcess(handle, ProcessCommandLineInformation, buffer, size, out _) != 0) return null;
                var text = Marshal.PtrToStructure<UNICODE_STRING>(buffer);
                return text.Buffer == IntPtr.Zero ? "" : Marshal.PtrToStringUni(text.Buffer, text.Length / 2);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        /// <summary>Full Win32 image path of a running process, or null if it cannot be opened.</summary>
        public static string? ImagePathOf(int pid)
        {
            using var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            return handle.IsInvalid ? null : ImagePathOf(handle);
        }

        private static string? ImagePathOf(Microsoft.Win32.SafeHandles.SafeProcessHandle handle)
        {
            var buffer = new StringBuilder(32768);
            var size = buffer.Capacity;
            return QueryFullProcessImageName(handle, 0, buffer, ref size) ? buffer.ToString() : null;
        }

        /// <summary>Uppercase hex SHA-256 of a file, or an empty string if it cannot be read. Never throws.</summary>
        public static string Sha256Of(string path)
        {
            try
            {
                using var sha = SHA256.Create();
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return string.Concat(sha.ComputeHash(stream).Select(b => b.ToString("X2")));
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // Odd paths an attacker can choose (alternate data streams, device paths) end up here.
                return string.Empty;
            }
        }
    }
}
