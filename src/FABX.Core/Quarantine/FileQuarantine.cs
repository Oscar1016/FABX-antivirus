using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using Fabx.Core.Decoys;
using Fabx.Core.Ipc;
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
        /// <summary>Owned by SYSTEM, the administrators or TrustedInstaller in a folder only they can change, or under %ProgramData%\Microsoft: SYSTEM never moves it.</summary>
        Protected,
    }

    /// <summary>What a move did, and the name the file has in the quarantine folder when it was moved.</summary>
    public sealed record FileQuarantineOutcome(QuarantineFileResult Result, string? StoredAs = null);

    /// <summary>
    /// Moves a program file into FABX's quarantine folder. The file is opened once, without following links, and
    /// everything (hash, copy, delete) goes through that one handle. Never changes a permission.
    /// </summary>
    public static class FileQuarantine
    {
        private const int ErrorPathNotFound = 3;

        /// <param name="expectedSha256">The hash FABX noted when it saw the program (hex, any case).</param>
        /// <param name="quarantineDirectory">
        /// Must already exist and be a real folder (the service creates it, protected, with the state folder): a missing one
        /// or a link is <see cref="QuarantineFileResult.Failed"/>. Nothing here ever creates it or changes a permission.
        /// </param>
        /// <returns>The result; <see cref="FileQuarantineOutcome.StoredAs"/> (<c>&lt;SHA256&gt;.bin</c>) when moved.</returns>
        public static FileQuarantineOutcome Move(string path, string expectedSha256, string quarantineDirectory) =>
            new(MoveCore(path, expectedSha256, quarantineDirectory, out var storedAs), storedAs);

        /// <summary>Exactly 64 hexadecimal characters: the only thing that may become part of a quarantine file name.</summary>
        internal static bool IsSha256Hex(string? text) =>
            text is { Length: 64 } && text.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F');

        /// <summary>
        /// A file only the administrators control: it is owned by SYSTEM, Administrators or TrustedInstaller and its folder is
        /// admin-protected by the rule of <see cref="FolderAccess.SecurityIsSafe"/> (no one else can write, delete or change its
        /// permissions). Moving it as SYSTEM would let a user-level request make SYSTEM remove an admin-only file.
        /// </summary>
        internal static bool IsAdminProtected(FileSystemSecurity file, FileSystemSecurity parent) =>
            file.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner && FolderAccess.IsTrustedSid(owner.Value) && FolderAccess.SecurityIsSafe(parent);

        private static bool IsUnderProgramDataMicrosoft(string fullPath)
        {
            var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            return programData.Length > 0 && PathRules.IsInsideFolder(fullPath, Path.Combine(programData, "Microsoft"));
        }

        /// <summary>
        /// The same refusal as <see cref="Move"/> on the path alone, so the alert never promises a move that will be refused: under
        /// %ProgramData%\Microsoft, or (when the file can be read) <see cref="IsAdminProtected"/>. A file that cannot be read is not
        /// called protected here; <see cref="Move"/> decides again on the handle it holds.
        /// </summary>
        internal static bool IsProtectedPath(string path)
        {
            try
            {
                var full = Path.GetFullPath(path);
                if (IsUnderProgramDataMicrosoft(full)) return true;
                var info = new FileInfo(full);
                if (!info.Exists || info.Directory is not { } folder) return false;
                return IsAdminProtected(info.GetAccessControl(AccessControlSections.Owner), folder.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException) { return false; }
        }

        private static QuarantineFileResult MoveCore(string path, string expectedSha256, string quarantineDirectory, out string? storedAs)
        {
            storedAs = null;
            // Before opening anything: a Windows file is never touched, not even to look at it.
            if (!PathRules.IsUserWritable(path)) return QuarantineFileResult.NotUserWritable;
            string full;
            try { full = Path.GetFullPath(path); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return QuarantineFileResult.Failed; }
            if (!PathRules.IsUserWritable(full)) return QuarantineFileResult.NotUserWritable;
            if (IsUnderProgramDataMicrosoft(full)) return QuarantineFileResult.Protected;
            // The hash becomes part of a file name: nothing but 64 hex characters may reach a path.
            if (!IsSha256Hex(expectedSha256)) return QuarantineFileResult.Failed;
            try
            {
                if (!Directory.Exists(quarantineDirectory) || new DirectoryInfo(quarantineDirectory).Attributes.HasFlag(FileAttributes.ReparsePoint))
                    return QuarantineFileResult.Failed;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return QuarantineFileResult.Failed; }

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

                // On the handle already held (no second open that a link could redirect): never SYSTEM moving what only administrators own.
                FileSecurity fileSecurity;
                using (var probe = new FileStream(new SafeFileHandle(handle.DangerousGetHandle(), ownsHandle: false), FileAccess.Read, 4096, isAsync: false))
                    fileSecurity = probe.GetAccessControl();
                var parent = Path.GetDirectoryName(full);
                if (parent is null) return QuarantineFileResult.Failed;
                if (IsAdminProtected(fileSecurity, new DirectoryInfo(parent).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner)))
                    return QuarantineFileResult.Protected;

                var expected = expectedSha256.ToUpperInvariant();
                var final = Path.Combine(quarantineDirectory, expected + ".bin");
                var temp = Path.Combine(quarantineDirectory, expected + "." + Guid.NewGuid().ToString("N") + ".tmp");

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
                if (!DeleteByHandle(handle))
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

        /// <summary>
        /// The name goes at once (POSIX delete semantics, even if something still has the file open). A file system that
        /// does not know it gets the classic delete-on-close.
        /// </summary>
        private static bool DeleteByHandle(SafeFileHandle handle)
        {
            // A read-only original cannot dodge the move: the flag ignores the attribute without changing it.
            var flags = FILE_DISPOSITION_FLAG_DELETE | FILE_DISPOSITION_FLAG_POSIX_SEMANTICS | FILE_DISPOSITION_FLAG_IGNORE_READONLY_ATTRIBUTE;
            if (SetFileInformationByHandle(handle, FileDispositionInfoEx, ref flags, sizeof(uint))) return true;
            var error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            return error is ErrorInvalidParameter or ErrorNotSupported or ErrorInvalidFunction && DecoyPlanter.MarkForDeletion(handle);
        }

        private const int ErrorInvalidFunction = 1;
        private const int ErrorNotSupported = 50;
        private const int ErrorInvalidParameter = 87;

        private static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
