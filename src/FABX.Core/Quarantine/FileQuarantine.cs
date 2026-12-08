using System;
using System.IO;
using System.Security.Cryptography;
using Fabx.Core.Decoys;
using Fabx.Core.Rules;
using Microsoft.Win32.SafeHandles;
using static Fabx.Core.Native.NativeMethods;

namespace Fabx.Core.Quarantine
{
    public enum QuarantineFileResult
    {
        Moved,
        /// <summary>Under Windows or Program Files: never moved.</summary>
        NotUserWritable,
        /// <summary>Its SHA-256 is no longer the one FABX noted.</summary>
        Changed,
        /// <summary>A link, a folder, or reached through a link: never followed.</summary>
        NotARegularFile,
        Missing,
        Failed,
    }

    /// <summary>
    /// Moves a program file into FABX's quarantine folder. The file is opened once, without following links, and
    /// everything (hash, copy, delete) goes through that one handle. Never changes a permission.
    /// </summary>
    public static class FileQuarantine
    {
        private const int ErrorPathNotFound = 3;

        /// <param name="expectedSha256">The hash FABX noted when it saw the program (hex, any case).</param>
        /// <param name="quarantineDirectory">Created when missing; it inherits the permissions of its parent (the admin-only state folder).</param>
        /// <param name="storedAs">The file name inside the quarantine folder (<c>&lt;sha256&gt;.bin</c>) when moved.</param>
        public static QuarantineFileResult Move(string path, string expectedSha256, string quarantineDirectory, out string? storedAs)
        {
            storedAs = null;
            // Before opening anything: a Windows file is never touched, not even to look at it.
            if (!PathRules.IsUserWritable(path)) return QuarantineFileResult.NotUserWritable;
            string full;
            try { full = Path.GetFullPath(path); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return QuarantineFileResult.Failed; }
            if (!PathRules.IsUserWritable(full)) return QuarantineFileResult.NotUserWritable;

            try
            {
                using var handle = CreateFile(full, DELETE | GENERIC_READ, FILE_SHARE_READ, IntPtr.Zero, OPEN_EXISTING,
                    FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
                if (handle.IsInvalid)
                {
                    var error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                    return error is ERROR_FILE_NOT_FOUND or ErrorPathNotFound ? QuarantineFileResult.Missing : QuarantineFileResult.Failed;
                }
                if (!GetFileInformationByHandle(handle, out var info)) return QuarantineFileResult.Failed;
                if ((info.FileAttributes & (FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_DIRECTORY)) != 0) return QuarantineFileResult.NotARegularFile;
                if (!DecoyPlanter.FinalPathIs(handle, full)) return QuarantineFileResult.NotARegularFile;   // a link on the way, or renamed meanwhile

                var expected = expectedSha256.ToUpperInvariant();
                var final = Path.Combine(quarantineDirectory, expected + ".bin");
                var temp = Path.Combine(quarantineDirectory, expected + "." + Guid.NewGuid().ToString("N") + ".tmp");
                Directory.CreateDirectory(quarantineDirectory);

                // One pass: the hash is of exactly the bytes that were copied.
                string actual;
                using (var source = new FileStream(new SafeFileHandle(handle.DangerousGetHandle(), ownsHandle: false), FileAccess.Read, 81920, isAsync: false))
                using (var sha = SHA256.Create())
                {
                    try
                    {
                        using var target = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                        var buffer = new byte[81920];
                        int read;
                        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            sha.TransformBlock(buffer, 0, read, null, 0);
                            target.Write(buffer, 0, read);
                        }
                        sha.TransformFinalBlock(buffer, 0, 0);
                    }
                    catch { TryDelete(temp); throw; }
                    actual = BitConverter.ToString(sha.Hash!).Replace("-", "");
                }
                if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                {
                    TryDelete(temp);
                    return QuarantineFileResult.Changed;
                }

                // A copy already stored with this hash is the same file: it counts.
                var createdNow = false;
                if (File.Exists(final))
                {
                    TryDelete(temp);
                    if (!string.Equals(Fabx.Core.Identity.ProcessIdentity.Sha256Of(final), expected, StringComparison.OrdinalIgnoreCase)) return QuarantineFileResult.Failed;
                }
                else
                {
                    try { File.Move(temp, final); createdNow = true; }
                    catch (IOException) when (File.Exists(final)) { TryDelete(temp); }   // someone stored it meanwhile
                    catch { TryDelete(temp); throw; }
                }

                // The original goes through the same handle: a link swapped in its place meanwhile cannot redirect this.
                if (!DecoyPlanter.MarkForDeletion(handle))
                {
                    if (createdNow) TryDelete(final);
                    return QuarantineFileResult.Failed;
                }
                storedAs = expected + ".bin";
                return QuarantineFileResult.Moved;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException or NotSupportedException)
            {
                return QuarantineFileResult.Failed;
            }
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
