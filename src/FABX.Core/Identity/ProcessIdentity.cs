using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using static Fabx.Core.Native.NativeMethods;

namespace Fabx.Core.Identity
{
    /// <summary>Who a process is, captured at one moment (PIDs get reused, so capture early).</summary>
    public sealed record ProcessIdentity(
        int Pid,
        int ParentPid,
        string ImagePath,
        string Sha256,
        SignatureInfo Signature,
        DateTime StartTimeUtc)
    {
        /// <summary>Returns null if the process does not exist, has exited, or cannot be opened.</summary>
        public static ProcessIdentity? Capture(int pid)
        {
            using var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (handle.IsInvalid) return null;
            if (!GetExitCodeProcess(handle, out var exitCode) || exitCode != STILL_ACTIVE) return null;

            var imagePath = ImagePathOf(handle);
            if (imagePath is null) return null;

            var start = GetProcessTimes(handle, out var creation, out _, out _, out _)
                ? DateTime.FromFileTimeUtc(creation)
                : DateTime.MinValue;

            var parent = NtQueryInformationProcess(handle, 0, out var basic, Marshal.SizeOf<PROCESS_BASIC_INFORMATION>(), out _) == 0
                ? basic.InheritedFromUniqueProcessId.ToInt32()
                : 0;

            return new ProcessIdentity(pid, parent, imagePath, Sha256Of(imagePath), FileSignature.Check(imagePath), start);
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

        /// <summary>Uppercase hex SHA-256 of a file, or an empty string if it cannot be read.</summary>
        public static string Sha256Of(string path)
        {
            try
            {
                using var sha = SHA256.Create();
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return string.Concat(sha.ComputeHash(stream).Select(b => b.ToString("X2")));
            }
            catch (IOException) { return string.Empty; }
            catch (UnauthorizedAccessException) { return string.Empty; }
        }
    }
}
