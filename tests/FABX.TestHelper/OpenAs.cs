using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Fabx.TestHelper
{
    /// <summary>
    /// Opens a test's own file for reading in the ways Windows allows besides its plain path, as a thief that wants to go unnoticed could:
    /// win32 (the path exactly as given), relative (its name, relative to a handle of its folder), id ("&lt;volume root&gt;|&lt;file number&gt;")
    /// or link ("&lt;file&gt;|&lt;new hard link&gt;"). Reads one byte. Exit 0 if it read it, 2 if it could not.
    /// </summary>
    internal static class OpenAs
    {
        private const uint GenericRead = 0x80000000, ShareAll = 7, OpenExisting = 3, BackupSemantics = 0x02000000;

        public static int Run(string how, string path)
        {
            using var handle = how switch
            {
                "win32" => CreateFileW(path, GenericRead, ShareAll, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero),
                "relative" => OpenRelative(path),
                "id" => OpenByNumber(path),
                "link" => LinkAndOpen(path),
                _ => throw new ArgumentException("unknown way: " + how),
            };
            if (handle.IsInvalid)
            {
                Console.Error.WriteLine("open failed: " + Marshal.GetLastWin32Error());
                return 2;
            }
            var one = new byte[1];
            if (!ReadFile(handle, one, 1, out var read, IntPtr.Zero) || read != 1)
            {
                Console.Error.WriteLine("read failed: " + Marshal.GetLastWin32Error());
                return 2;
            }
            return 0;
        }

        private static SafeFileHandle OpenFolder(string path) =>
            CreateFileW(Path.GetDirectoryName(path)!, GenericRead, ShareAll, IntPtr.Zero, OpenExisting, BackupSemantics, IntPtr.Zero);

        private static SafeFileHandle OpenRelative(string path)
        {
            using var folder = OpenFolder(path);
            if (folder.IsInvalid) throw new Win32Exception();
            var name = Path.GetFileName(path);
            var text = Marshal.StringToHGlobalUni(name);
            var unicode = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>());
            try
            {
                Marshal.StructureToPtr(new UnicodeString { Length = (ushort)(name.Length * 2), MaximumLength = (ushort)(name.Length * 2), Buffer = text }, unicode, false);
                var attributes = new ObjectAttributes
                {
                    Length = Marshal.SizeOf<ObjectAttributes>(),
                    RootDirectory = folder.DangerousGetHandle(),
                    ObjectName = unicode,
                    Attributes = 0x40,   // OBJ_CASE_INSENSITIVE
                };
                // GENERIC_READ | SYNCHRONIZE; FILE_OPEN; FILE_SYNCHRONOUS_IO_NONALERT
                var status = NtCreateFile(out var handle, GenericRead | 0x00100000, ref attributes, out _, IntPtr.Zero, 0, ShareAll, 1, 0x20, IntPtr.Zero, 0);
                if (status != 0) Console.Error.WriteLine("NtCreateFile: 0x" + status.ToString("X8"));
                return handle;
            }
            finally
            {
                Marshal.FreeHGlobal(unicode);
                Marshal.FreeHGlobal(text);
            }
        }

        // "<volume root>|<file number>": the file's own path is never used.
        private static SafeFileHandle OpenByNumber(string text)
        {
            var parts = text.Split('|');
            using var root = CreateFileW(parts[0], 0x80, ShareAll, IntPtr.Zero, OpenExisting, BackupSemantics, IntPtr.Zero);
            if (root.IsInvalid) throw new Win32Exception();
            var id = new FileIdDescriptor { Size = Marshal.SizeOf<FileIdDescriptor>(), Type = 0, FileId = long.Parse(parts[1], CultureInfo.InvariantCulture) };
            return OpenFileById(root, ref id, GenericRead, ShareAll, IntPtr.Zero, 0);
        }

        // "<file>|<new link>": a hard link first, and then only the link is opened.
        private static SafeFileHandle LinkAndOpen(string text)
        {
            var parts = text.Split('|');
            if (!CreateHardLinkW(parts[1], parts[0], IntPtr.Zero)) throw new Win32Exception();
            return CreateFileW(parts[1], GenericRead, ShareAll, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct UnicodeString { public ushort Length, MaximumLength; public IntPtr Buffer; }

        [StructLayout(LayoutKind.Sequential)]
        private struct ObjectAttributes { public int Length; public IntPtr RootDirectory, ObjectName; public uint Attributes; public IntPtr SecurityDescriptor, SecurityQos; }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoStatusBlock { public IntPtr Status, Information; }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct FileIdDescriptor { [FieldOffset(0)] public int Size; [FieldOffset(4)] public int Type; [FieldOffset(8)] public long FileId; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateHardLinkW(string name, string existing, IntPtr security);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadFile(SafeFileHandle file, byte[] buffer, int length, out int read, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeFileHandle OpenFileById(SafeFileHandle volume, ref FileIdDescriptor id, uint access, uint share, IntPtr security, uint flags);

        [DllImport("ntdll.dll")]
        private static extern int NtCreateFile(out SafeFileHandle handle, uint access, ref ObjectAttributes attributes, out IoStatusBlock status,
            IntPtr allocation, uint fileAttributes, uint share, uint disposition, uint options, IntPtr ea, uint eaLength);
    }
}
