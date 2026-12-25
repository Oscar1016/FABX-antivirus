using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Fabx.Core.Config;
using Fabx.Core.Identity;
using Fabx.Core.Localization;
using Fabx.Core.State;
using Microsoft.Win32.SafeHandles;
using static Fabx.Core.Native.NativeMethods;

namespace Fabx.Core.Decoys
{
    /// <param name="Path">The decoy's full path (or its pattern when it could not be expanded).</param>
    /// <param name="Reason">Why FABX did not create it (for the history).</param>
    public sealed record SkippedDecoy(string Path, ReasonText Reason);

    public sealed record PlantReport(IReadOnlyList<string> Created, IReadOnlyList<SkippedDecoy> Skipped);

    /// <param name="Removed">Decoy files deleted (FABX's own folders go with them and are not listed).</param>
    /// <param name="LeftAlone">Files and folders not deleted: changed, holding something else, links, or in use.</param>
    public sealed record RetireReport(IReadOnlyList<string> Removed, IReadOnlyList<string> LeftAlone);

    /// <summary>
    /// Creates the decoys under the golden rule (docs/diseno.md §5.1): only where neither the
    /// application's folder nor any sign of the real application exists, never over an existing file,
    /// never through a junction or link, and everything it creates goes to the inventory.
    /// FABX runs as SYSTEM inside folders the user controls, so every folder and file is created
    /// relative to a handle of its verified parent folder (NtCreateFile), and checked once open.
    /// </summary>
    public static class DecoyPlanter
    {
        internal static ReasonText InvalidPattern => Reasons.SkipPattern.With();
        internal static ReasonText NotFabxFile => Reasons.SkipNotFabxFile.With();
        internal static ReasonText RealAppInstalled => Reasons.SkipRealApp.With();
        internal static ReasonText RootExists => Reasons.SkipRootExists.With();
        internal static ReasonText ForeignFiles => Reasons.SkipForeignFiles.With();
        internal static ReasonText NoFolder => Reasons.SkipNoFolder.With();
        internal static ReasonText LinkInPath => Reasons.SkipLink.With();
        internal static ReasonText PathChanged => Reasons.SkipPathChanged.With();
        internal static ReasonText NoPermission => Reasons.SkipNoPermission.With();

        private const uint FolderAccess = FILE_LIST_DIRECTORY | FILE_ADD_FILE | FILE_ADD_SUBDIRECTORY | FILE_READ_ATTRIBUTES | SYNCHRONIZE;

        /// <summary>
        /// Creates the missing decoys of every profile (machine-wide paths once) and records them in
        /// <paramref name="state"/>. Never throws: a disk or permission problem is a skipped decoy.
        /// </summary>
        public static PlantReport Plant(FabxConfig config, IReadOnlyList<UserProfile> profiles, FabxState state, DateTime nowUtc)
        {
            var created = new List<string>();
            var skipped = new List<SkippedDecoy>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var spec in config.Decoys)
            {
                if (HasStar(spec.Path) || HasStar(spec.Root))
                {
                    skipped.Add(new SkippedDecoy(spec.Path, InvalidPattern));
                    continue;
                }
                foreach (var profile in profiles)
                {
                    var paths = PathPattern.Expand(spec.Path, profile);
                    var roots = spec.Root.Length == 0 ? Array.Empty<string>() : PathPattern.Expand(spec.Root, profile);
                    if (paths.Count == 0 || (spec.Root.Length > 0 && roots.Count == 0))
                    {
                        if (seen.Add("\0" + spec.Path)) skipped.Add(new SkippedDecoy(spec.Path, InvalidPattern));
                        continue;
                    }
                    foreach (var file in paths)
                    {
                        if (!seen.Add(file)) continue;
                        bool made;
                        ReasonText? reason;
                        try { made = PlantOne(spec, file, roots, profile, state, nowUtc, out reason); }
                        catch (Exception e) when (e is not OutOfMemoryException) { made = false; reason = Reasons.SkipCannotCreate.With(e.Message); }
                        if (made) created.Add(file);
                        else if (reason is not null) skipped.Add(new SkippedDecoy(file, reason));
                    }
                }
            }
            return new PlantReport(created, skipped);
        }

        /// <returns>True when the decoy was created; otherwise <paramref name="reason"/> says why not (null = already there).</returns>
        private static bool PlantOne(DecoySpec spec, string file, IReadOnlyList<string> roots, UserProfile profile, FabxState state, DateTime nowUtc, out ReasonText? reason)
        {
            var folder = Path.GetDirectoryName(file);
            if (folder is null) { reason = InvalidPattern; return false; }
            string? root = null;
            if (spec.Root.Length > 0)
            {
                root = roots.FirstOrDefault(r => IsSameOrUnder(folder, r));
                if (root is null || Path.GetDirectoryName(root) is null) { reason = InvalidPattern; return false; }
            }

            if (Exists(file))
            {
                if (!IsIntactDecoy(state, file)) { reason = NotFabxFile; return false; }
                if (spec.Hidden) HideFromExplorer(file);   // 0.1.0 planted hidden decoys without the system attribute
                reason = null;
                return false;
            }

            foreach (var marker in spec.RealAppMarkers)
                if (PathPattern.Expand(marker, profile).Any(Exists)) { reason = RealAppInstalled; return false; }

            string baseDir;
            if (root is not null)
            {
                if (Exists(root))
                {
                    if (Find(state, root, CreatedKind.Folder) is null) { reason = RootExists; return false; }
                    if (HasForeignEntries(root, new HashSet<string>(state.Inventory.Where(i => i is not null).Select(i => i.Path), StringComparer.OrdinalIgnoreCase)))
                    { reason = ForeignFiles; return false; }
                }
                baseDir = Path.GetDirectoryName(root)!;
            }
            else baseDir = folder;
            if (!Directory.Exists(baseDir)) { reason = NoFolder; return false; }

            var created = Create(spec, file, baseDir, state, nowUtc, out reason);
            if (created) RememberVerified(file, Find(state, file, CreatedKind.File)!.Sha256);
            return created;
        }

        private static bool Create(DecoySpec spec, string file, string baseDir, FabxState state, DateTime nowUtc, out ReasonText? reason)
        {
            var names = file.Substring(baseDir.Length).Trim('\\').Split('\\');
            var opened = new List<(SafeFileHandle Handle, string Path, bool Created)>();
            var success = false;
            try
            {
                var baseHandle = CreateFile(baseDir, FolderAccess, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING,
                    FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
                if (baseHandle.IsInvalid)
                {
                    var error = Marshal.GetLastWin32Error();
                    baseHandle.Dispose();
                    reason = error switch
                    {
                        ERROR_ACCESS_DENIED => NoPermission,
                        ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND => NoFolder,
                        _ => Reasons.SkipCannotOpen.With(new Win32Exception(error).Message),
                    };
                    return false;
                }
                opened.Add((baseHandle, baseDir, false));
                // A link here, or anywhere above (the final path differs), is someone else's redirection.
                if (IsReparsePoint(baseHandle) || !FinalPathIs(baseHandle, baseDir)) { reason = LinkInPath; return false; }

                var parent = baseHandle;
                var parentPath = baseDir;
                for (var i = 0; i < names.Length - 1; i++)
                {
                    var path = Path.Combine(parentPath, names[i]);
                    var create = !Exists(path);
                    var status = OpenRelative(parent, names[i], directory: true, create, hidden: false, out var handle);
                    if (status != 0) { handle.Dispose(); reason = Describe(status); return false; }
                    opened.Add((handle, path, create));
                    if (IsReparsePoint(handle)) { reason = LinkInPath; return false; }
                    if (!FinalPathIs(handle, path)) { reason = PathChanged; return false; }
                    parent = handle;
                    parentPath = path;
                }

                var content = DecoyContent.Create(spec, nowUtc);
                var fileStatus = OpenRelative(parent, names[names.Length - 1], directory: false, create: true, spec.Hidden, out var fileHandle);
                if (fileStatus != 0) { fileHandle.Dispose(); reason = Describe(fileStatus); return false; }
                opened.Add((fileHandle, file, true));
                if (!FinalPathIs(fileHandle, file)) { reason = PathChanged; return false; }
                WriteAll(fileHandle, content);
                BackDate(opened, nowUtc);

                foreach (var (_, path, created) in opened)
                    if (created && !string.Equals(path, file, StringComparison.OrdinalIgnoreCase)) Record(state, path, CreatedKind.Folder, "", nowUtc);
                Record(state, file, CreatedKind.File, Sha256Hex(content), nowUtc);
                success = true;
                reason = null;
                return true;
            }
            finally
            {
                // Undo goes only through the handles of what FABX itself created, newest first.
                for (var i = opened.Count - 1; i >= 0; i--)
                {
                    if (!success && opened[i].Created) MarkForDeletion(opened[i].Handle);
                    opened[i].Handle.Dispose();
                }
            }
        }

        // A decoy dated on the day FABX was installed is the first one a thief skips: it looks as old as 60 to 850 days.
        private const int MinAgeDays = 60;
        private const int MaxFileAgeDays = 850;
        private const int MaxAgeDays = 900;

        /// <summary>
        /// Gives the new file one random moment between 60 and 850 days ago (created, written and read), and the folders FABX made for it
        /// older still (each a little older than what is inside it, never more than 900 days). Through the handles already open, after the
        /// last write: the times then stay. Best effort: a decoy whose times cannot be set is still a decoy.
        /// </summary>
        private static void BackDate(List<(SafeFileHandle Handle, string Path, bool Created)> opened, DateTime nowUtc)
        {
            var moment = nowUtc.AddSeconds(-(MinAgeDays * 86400L + DecoyContent.RandomBelow((MaxFileAgeDays - MinAgeDays) * 86400)));
            SetTimes(opened[opened.Count - 1].Handle, moment);
            var floor = nowUtc.AddDays(-MaxAgeDays);
            for (var i = opened.Count - 2; i >= 1; i--)   // inside out; opened[0] is the folder that already existed
            {
                moment = moment.AddSeconds(-(3600 + DecoyContent.RandomBelow(10 * 86400)));
                if (moment < floor) moment = floor;
                if (opened[i].Created) SetTimes(opened[i].Handle, moment);
            }
        }

        // Attributes 0 and change time 0: left as they are (a hidden decoy stays hidden and system).
        private static void SetTimes(SafeFileHandle handle, DateTime utc)
        {
            var time = utc.ToFileTimeUtc();
            var basic = new FILE_BASIC_INFO { CreationTime = time, LastAccessTime = time, LastWriteTime = time };
            SetFileInformationByHandle(handle, FileBasicInfo, ref basic, Marshal.SizeOf<FILE_BASIC_INFO>());
        }

        /// <summary>Removes every decoy and folder FABX created (uninstall, <c>--retire-decoys</c>).</summary>
        public static RetireReport RetireAll(FabxState state) => Retire(state, _ => true);

        /// <summary>
        /// Deletes the chosen inventory items: a file only if it still has the recorded hash, a folder only
        /// if it is empty, and never a link or anything reached through one (each item is opened without
        /// following links and its final path checked before deleting through that same handle).
        /// What was not deleted leaves the inventory (it is no longer FABX's), except a file that is only
        /// in use right now and the FABX folders that still hold only FABX items: those are retried later.
        /// </summary>
        public static RetireReport Retire(FabxState state, Func<CreatedItem, bool> which)
        {
            var chosen = state.Inventory.Where(i => i is not null && which(i)).ToList();
            var removed = new List<string>();
            var leftAlone = new List<string>();
            var kept = new HashSet<CreatedItem>();
            foreach (var file in chosen.Where(i => i.Kind == CreatedKind.File))
            {
                if (!Exists(file.Path)) continue;
                switch (TryDeleteFile(file.Path, file.Sha256))
                {
                    case Deletion.Done: removed.Add(file.Path); break;
                    case Deletion.InUse: leftAlone.Add(file.Path); kept.Add(file); break;
                    default: leftAlone.Add(file.Path); break;
                }
            }
            var remaining = new HashSet<string>(state.Inventory.Where(i => i is not null && (!chosen.Contains(i) || kept.Contains(i))).Select(i => i.Path), StringComparer.OrdinalIgnoreCase);
            foreach (var folder in chosen.Where(i => i.Kind == CreatedKind.Folder).OrderByDescending(i => i.Path.Count(c => c == '\\')))
            {
                if (!Exists(folder.Path) || TryDeleteEmptyFolder(folder.Path)) continue;
                leftAlone.Add(folder.Path);
                if (IsCleanFabxFolder(folder.Path, remaining))
                {
                    kept.Add(folder);
                    remaining.Add(folder.Path);
                }
            }
            var dropped = new HashSet<CreatedItem>(chosen.Where(i => !kept.Contains(i)));
            state.Inventory.RemoveAll(i => i is null || dropped.Contains(i));
            return new RetireReport(removed, leftAlone);
        }

        private enum Deletion { Done, InUse, NotFabx }

        // Still a real folder (not a link) holding only items the inventory keeps.
        private static bool IsCleanFabxFolder(string path, HashSet<string> remaining)
        {
            try
            {
                var attributes = File.GetAttributes(path);
                return (attributes & FileAttributes.Directory) != 0 && (attributes & FileAttributes.ReparsePoint) == 0 && !HasForeignEntries(path, remaining);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }

        /// <summary>
        /// FABX's root folders (from the inventory) where the real application has appeared: one of the
        /// decoy's markers exists, or the folder holds something FABX did not create.
        /// </summary>
        public static IReadOnlyList<string> RealAppRoots(FabxConfig config, IReadOnlyList<UserProfile> profiles, FabxState state)
        {
            var result = new List<string>();
            var inventory = new HashSet<string>(state.Inventory.Where(i => i is not null).Select(i => i.Path), StringComparer.OrdinalIgnoreCase);
            foreach (var spec in config.Decoys.Where(d => d.Root.Length > 0 && !HasStar(d.Root)))
            {
                foreach (var profile in profiles)
                {
                    foreach (var root in PathPattern.Expand(spec.Root, profile))
                    {
                        if (result.Contains(root, StringComparer.OrdinalIgnoreCase) || Find(state, root, CreatedKind.Folder) is null || !Directory.Exists(root)) continue;
                        try
                        {
                            if (spec.RealAppMarkers.Any(m => PathPattern.Expand(m, profile).Any(Exists)) || HasForeignEntries(root, inventory))
                                result.Add(root);
                        }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { result.Add(root); }   // unreadable: not FABX's anymore
                    }
                }
            }
            return result;
        }

        /// <summary>
        /// The real application has made FABX's decoy folder its own: something FABX did not create is in it.
        /// False if it cannot be read (nothing is retired on a guess).
        /// </summary>
        public static bool IsTakenOver(string root, FabxState state)
        {
            try
            {
                return Directory.Exists(root)
                    && HasForeignEntries(root, new HashSet<string>(state.Inventory.Where(i => i is not null).Select(i => i.Path), StringComparer.OrdinalIgnoreCase));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }

        /// <summary>
        /// Inventory items under a decoy root that is no longer FABX's (the real application took the folder
        /// over, but an item could not be deleted, e.g. it was in use). They are never decoys again, and
        /// retiring them is tried again later.
        /// </summary>
        public static HashSet<string> OrphanItems(FabxConfig config, IReadOnlyList<UserProfile> profiles, FabxState state)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var items = state.Inventory.Where(i => i is not null).ToList();
            foreach (var spec in config.Decoys.Where(d => d.Root.Length > 0 && !HasStar(d.Root)))
                foreach (var profile in profiles)
                    foreach (var root in PathPattern.Expand(spec.Root, profile))
                    {
                        if (Find(state, root, CreatedKind.Folder) is not null) continue;
                        foreach (var item in items)
                            if (!string.Equals(item.Path, root, StringComparison.OrdinalIgnoreCase) && IsSameOrUnder(item.Path, root)) result.Add(item.Path);
                    }
            return result;
        }

        private static Deletion TryDeleteFile(string path, string sha256)
        {
            using var handle = CreateFile(path, GENERIC_READ | DELETE | FILE_READ_ATTRIBUTES, FILE_SHARE_READ, IntPtr.Zero, OPEN_EXISTING,
                FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
            if (handle.IsInvalid) return Marshal.GetLastWin32Error() == ERROR_SHARING_VIOLATION ? Deletion.InUse : Deletion.NotFabx;
            if (IsReparsePoint(handle) || !FinalPathIs(handle, path)) return Deletion.NotFabx;
            try
            {
                var hash = HashOf(handle);
                return sha256.Length > 0 && string.Equals(hash, sha256, StringComparison.OrdinalIgnoreCase) && MarkForDeletion(handle)
                    ? Deletion.Done : Deletion.NotFabx;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Deletion.NotFabx; }
        }

        /// <summary>
        /// The SHA-256 of an open file, that stays open; null when it is bigger than any decoy. The stream does not own the handle: one that did
        /// would close it before the file is marked for deletion, by being disposed or, left undisposed, whenever the garbage collector came by.
        /// </summary>
        internal static string? HashOf(SafeFileHandle handle)
        {
            using var stream = new FileStream(new SafeFileHandle(handle.DangerousGetHandle(), ownsHandle: false), FileAccess.Read, 4096, false);
            if (stream.Length > DecoyContent.MaxSize) return null;
            using var sha = SHA256.Create();
            return string.Concat(sha.ComputeHash(stream).Select(b => b.ToString("X2")));
        }

        private static bool TryDeleteEmptyFolder(string path)
        {
            using var handle = CreateFile(path, FILE_LIST_DIRECTORY | FILE_READ_ATTRIBUTES | DELETE, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING,
                FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
            // Marking a folder that is not empty fails, so nothing inside is ever deleted.
            return !handle.IsInvalid && !IsReparsePoint(handle) && FinalPathIs(handle, path) && IsDirectory(handle) && MarkForDeletion(handle);
        }

        private static bool IsDirectory(SafeFileHandle handle) =>
            GetFileInformationByHandle(handle, out var info) && (info.FileAttributes & (uint)FileAttributes.Directory) != 0;

        private static int OpenRelative(SafeFileHandle parent, string name, bool directory, bool create, bool hidden, out SafeFileHandle handle)
        {
            var buffer = Marshal.StringToHGlobalUni(name);
            var nameAddress = IntPtr.Zero;
            var addRef = false;
            try
            {
                var unicode = new UNICODE_STRING { Length = (ushort)(name.Length * 2), MaximumLength = (ushort)(name.Length * 2), Buffer = buffer };
                nameAddress = Marshal.AllocHGlobal(Marshal.SizeOf<UNICODE_STRING>());
                Marshal.StructureToPtr(unicode, nameAddress, false);
                parent.DangerousAddRef(ref addRef);
                var attributes = new OBJECT_ATTRIBUTES
                {
                    Length = Marshal.SizeOf<OBJECT_ATTRIBUTES>(),
                    RootDirectory = parent.DangerousGetHandle(),
                    ObjectName = nameAddress,
                    Attributes = OBJ_CASE_INSENSITIVE,
                };
                var access = directory ? FolderAccess | DELETE | FILE_WRITE_ATTRIBUTES : GENERIC_WRITE | FILE_READ_ATTRIBUTES | DELETE | SYNCHRONIZE;
                var options = FILE_SYNCHRONOUS_IO_NONALERT | NT_FILE_OPEN_REPARSE_POINT | (directory ? FILE_DIRECTORY_FILE : FILE_NON_DIRECTORY_FILE);
                var fileAttributes = hidden ? HiddenAndSystem : FILE_ATTRIBUTE_NORMAL;
                return NtCreateFile(out handle, access, ref attributes, out _, IntPtr.Zero, fileAttributes,
                    directory ? FILE_SHARE_ALL : 0, create ? NT_FILE_CREATE : NT_FILE_OPEN, options, IntPtr.Zero, 0);
            }
            finally
            {
                if (addRef) parent.DangerousRelease();
                if (nameAddress != IntPtr.Zero) Marshal.FreeHGlobal(nameAddress);
                Marshal.FreeHGlobal(buffer);
            }
        }

        // Explorer shows hidden files to anyone who turned that on (many people do), but it hides protected
        // operating-system files (hidden + system) unless told so separately. Stealers list folders with the
        // file APIs, which return both.
        private const uint HiddenAndSystem = FILE_ATTRIBUTE_HIDDEN | FILE_ATTRIBUTE_SYSTEM;

        /// <summary>
        /// Makes an intact hidden decoy hidden and system, keeping its other attributes and its times.
        /// <list type="bullet">
        /// <item>Opened for attributes only: that open and the attribute change break no oplock, so FABX's own
        /// hold on the decoy keeps running.</item>
        /// <item>Never through a link (the item itself, or anywhere on its path), and never a file with a
        /// second name: FABX runs as SYSTEM in a folder the user controls, so it changes only the file it
        /// planted.</item>
        /// </list>
        /// Best effort: a decoy it cannot change stays as it was.
        /// </summary>
        private static void HideFromExplorer(string path)
        {
            using var handle = CreateFile(path, FILE_READ_ATTRIBUTES | FILE_WRITE_ATTRIBUTES | SYNCHRONIZE, FILE_SHARE_ALL, IntPtr.Zero,
                OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
            if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info)) return;
            if ((info.FileAttributes & (FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_DIRECTORY)) != 0 || info.NumberOfLinks != 1) return;
            if ((info.FileAttributes & HiddenAndSystem) == HiddenAndSystem || !FinalPathIs(handle, path)) return;
            var basic = new FILE_BASIC_INFO { FileAttributes = (info.FileAttributes & ~FILE_ATTRIBUTE_NORMAL) | HiddenAndSystem };
            SetFileInformationByHandle(handle, FileBasicInfo, ref basic, Marshal.SizeOf<FILE_BASIC_INFO>());
        }

        private static ReasonText Describe(int status) => status switch
        {
            STATUS_ACCESS_DENIED => NoPermission,
            STATUS_OBJECT_NAME_COLLISION => PathChanged,
            _ => Reasons.SkipCannotCreate.With(new Win32Exception(RtlNtStatusToDosError(status)).Message),
        };

        private static void WriteAll(SafeFileHandle handle, byte[] content)
        {
            var offset = 0;
            while (offset < content.Length)
            {
                var chunk = offset == 0 ? content : content.Skip(offset).ToArray();
                if (!WriteFile(handle, chunk, chunk.Length, out var written, IntPtr.Zero) || written <= 0)
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                offset += written;
            }
        }

        internal static bool IsReparsePoint(SafeFileHandle handle) =>
            !GetFileInformationByHandle(handle, out var info) || (info.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0;

        /// <summary>True when the open item really is at <paramref name="expected"/> (no link on the way, no rename meanwhile).</summary>
        internal static bool FinalPathIs(SafeFileHandle handle, string expected)
        {
            var buffer = new System.Text.StringBuilder(1024);
            var length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
            if (length == 0 || length >= buffer.Capacity) return false;
            var final = buffer.ToString();
            if (final.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) final = @"\\" + final.Substring(8);
            else if (final.StartsWith(@"\\?\", StringComparison.Ordinal)) final = final.Substring(4);
            return string.Equals(final.TrimEnd('\\'), Path.GetFullPath(expected).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }

        internal static bool MarkForDeletion(SafeFileHandle handle)
        {
            byte delete = 1;
            return SetFileInformationByHandle(handle, FileDispositionInfo, ref delete, 1);
        }

        private static void Record(FabxState state, string path, CreatedKind kind, string sha256, DateTime nowUtc)
        {
            state.Inventory.RemoveAll(i => i is null || string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));
            state.Inventory.Add(new CreatedItem { Path = path, Kind = kind, Sha256 = sha256, CreatedUtc = nowUtc });
        }

        /// <summary>
        /// The file is one FABX created and nobody changed: listed in the inventory with the same hash.
        /// <list type="bullet">
        /// <item>A file bigger than any decoy is not hashed at all (it cannot be one, and hashing it would take long).</item>
        /// <item>A file whose size and write time are those FABX saw when it last hashed it is not opened again.
        /// Opening a decoy would break FABX's own oplock on it and wait the whole hold time for nothing;
        /// reading its attributes does not. Changing the contents needs an open for data, which the oplock
        /// reports as a decoy reader anyway.</item>
        /// </list>
        /// </summary>
        internal static bool IsIntactDecoy(FabxState state, string path)
        {
            var mine = Find(state, path, CreatedKind.File);
            if (mine is null || mine.Sha256.Length == 0) return false;
            long length;
            DateTime lastWriteUtc;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length > DecoyContent.MaxSize) return false;
                length = info.Length;
                lastWriteUtc = info.LastWriteTimeUtc;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
            if (Verified.TryGetValue(path, out var seen) && seen.Length == length && seen.LastWriteUtc == lastWriteUtc)
                return string.Equals(mine.Sha256, seen.Sha256, StringComparison.OrdinalIgnoreCase);
            var sha = ProcessIdentity.Sha256Of(path);
            if (sha.Length > 0) Verified[path] = (length, lastWriteUtc, sha);
            return string.Equals(mine.Sha256, sha, StringComparison.OrdinalIgnoreCase);
        }

        // What FABX saw when it last hashed (or wrote) each decoy: size, write time, hash.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Length, DateTime LastWriteUtc, string Sha256)> Verified =
            new(StringComparer.OrdinalIgnoreCase);

        private static void RememberVerified(string path, string sha256)
        {
            try
            {
                var info = new FileInfo(path);
                if (info.Exists) Verified[path] = (info.Length, info.LastWriteTimeUtc, sha256);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }

        internal static bool IsSameOrUnderFolder(string path, string folder) => IsSameOrUnder(path, folder);

        private static CreatedItem? Find(FabxState state, string path, CreatedKind kind) =>
            state.Inventory.FirstOrDefault(i => i is not null && i.Kind == kind && string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));

        /// <summary>Anything under <paramref name="folder"/> that the inventory does not list. Links are not followed.</summary>
        private static bool HasForeignEntries(string folder, HashSet<string> inventory)
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
            {
                if (!inventory.Contains(entry)) return true;
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.Directory) != 0 && (attributes & FileAttributes.ReparsePoint) == 0 && HasForeignEntries(entry, inventory))
                    return true;
            }
            return false;
        }

        internal static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

        private static bool HasStar(string pattern) => pattern.IndexOf('*') >= 0;

        private static bool IsSameOrUnder(string path, string folder) =>
            string.Equals(path, folder, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

        internal static string Sha256Hex(byte[] content)
        {
            using var sha = SHA256.Create();
            return string.Concat(sha.ComputeHash(content).Select(b => b.ToString("X2")));
        }
    }
}
