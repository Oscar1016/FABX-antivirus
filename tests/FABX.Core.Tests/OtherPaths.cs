using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Fabx.Core.Tests
{
    /// <summary>The other names Windows gives to a test's own file, or lets any user give it.</summary>
    internal static class OtherPaths
    {
        public static string Short(string path)
        {
            var text = new StringBuilder(1024);
            if (GetShortPathNameW(path, text, text.Capacity) == 0) throw new Win32Exception();
            return text.ToString();
        }

        /// <summary>\\?\Volume{guid}\</summary>
        public static string VolumeOf(string root)
        {
            var text = new StringBuilder(100);
            if (!GetVolumeNameForVolumeMountPointW(root, text, text.Capacity)) throw new Win32Exception();
            return text.ToString();
        }

        /// <summary>\Device\HarddiskVolumeN</summary>
        public static string DeviceOf(string root)
        {
            var text = new StringBuilder(1024);
            if (QueryDosDeviceW(root.TrimEnd('\\'), text, text.Capacity) == 0) throw new Win32Exception();
            return text.ToString();
        }

        public static long NumberOf(string path)
        {
            // Only its attributes: this does not read the file.
            using var file = CreateFileW(path, 0x80, 7, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (file.IsInvalid || !GetFileInformationByHandle(file, out var info)) throw new Win32Exception();
            return ((long)info.IndexHigh << 32) | info.IndexLow;
        }

        public static string Junction(string junction, string target)
        {
            Cmd($"mklink /J \"{junction}\" \"{target}\"");
            return junction;
        }

        /// <summary>A free drive letter for a folder ("R:"), until <see cref="Unsubst"/>.</summary>
        public static string Subst(string folder)
        {
            var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToList();
            var letter = "RSTUVWXYZQPONMLKJIHGF".First(c => !used.Contains(c)) + ":";
            Cmd($"subst {letter} \"{folder}\"");
            return letter;
        }

        public static void Unsubst(string letter) => Cmd($"subst {letter} /d");

        private static void Cmd(string arguments)
        {
            using var p = Process.Start(new ProcessStartInfo("cmd.exe", "/d /c " + arguments) { UseShellExecute = false, CreateNoWindow = true })!;
            p.WaitForExit();
            if (p.ExitCode != 0) throw new InvalidOperationException("cmd /c " + arguments + ": exit code " + p.ExitCode);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileInformation
        {
            public uint Attributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
            public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetShortPathNameW(string path, StringBuilder text, int size);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetVolumeNameForVolumeMountPointW(string root, StringBuilder text, int size);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int QueryDosDeviceW(string name, StringBuilder text, int size);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation info);
    }
}
