using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using Xunit;

namespace Fabx.Ui.Tests
{
    /// <summary>The program icon (src/FABX.Ui/fabx.ico) and the metadata every executable carries.</summary>
    public class ExecutableIconTests
    {
        private static readonly int[] IconSizes = { 16, 20, 24, 32, 48, 256 };

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint ExtractIconEx(string file, int index, IntPtr[]? large, IntPtr[]? small, uint count);

        /// <summary>Writes fabx.ico only when FABX_WRITE_ICON names the output file: <c>FABX_WRITE_ICON=src\FABX.Ui\fabx.ico dotnet test tests/FABX.Ui.Tests --filter WriteIcon</c>.</summary>
        [Fact]
        public void WriteIcon()
        {
            var path = Environment.GetEnvironmentVariable("FABX_WRITE_ICON");
            if (string.IsNullOrWhiteSpace(path)) return;
            File.WriteAllBytes(path, BuildIco(IconSizes));
            var (count, sizes) = ReadIcoDirectory(File.ReadAllBytes(path));
            Assert.Equal(IconSizes.Length, count);
            Assert.Equal(IconSizes, sizes);
        }

        [Fact]
        public void BuiltIcoIsValid()
        {
            var (count, sizes) = ReadIcoDirectory(BuildIco(IconSizes));
            Assert.Equal(6, count);
            Assert.Equal(IconSizes, sizes);
        }

        [Theory]
        [InlineData("FABX.Service.exe", "FABX service")]
        [InlineData("FABX.Tray.exe", "FABX tray")]
        [InlineData("FABX.Approve.exe", "FABX approval helper")]
        [InlineData("FABX.FakeStealer.exe", "FABX fake stealer")]
        public void ExecutablesHaveMetadataAndIcon(string exe, string titleStart)
        {
            var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, exe);
            Assert.True(File.Exists(path), path);
            var v = FileVersionInfo.GetVersionInfo(path);
            Assert.Equal("Xia and FABX contributors", v.CompanyName);
            Assert.Equal("FABX", v.ProductName);
            Assert.Contains("Fake Antivirus Blocker by Xia", v.Comments ?? "");
            Assert.StartsWith(titleStart, v.FileDescription);
            Assert.Contains("MIT License", v.LegalCopyright);
            Assert.Equal("0.1.0.0", v.FileVersion);
            Assert.Equal("0.1.0", v.ProductVersion);   // no "+commit" suffix
            Assert.True(ExtractIconEx(path, -1, null, null, 0) > 0, "no embedded icon: " + exe);
        }

        private static byte[] BuildIco(IReadOnlyList<int> sizes)
        {
            var images = new List<byte[]>();
            foreach (var size in sizes)
            {
                using var bitmap = TrayIcons.DrawBitmap(TrayIconState.Normal, size);
                using var ms = new MemoryStream();
                bitmap.Save(ms, ImageFormat.Png);
                images.Add(ms.ToArray());
            }
            using var output = new MemoryStream();
            using var w = new BinaryWriter(output);
            w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)images.Count);
            var offset = 6 + 16 * images.Count;
            for (int i = 0; i < images.Count; i++)
            {
                int s = sizes[i];
                w.Write((byte)(s >= 256 ? 0 : s)); w.Write((byte)(s >= 256 ? 0 : s));
                w.Write((byte)0); w.Write((byte)0);
                w.Write((ushort)1); w.Write((ushort)32);
                w.Write(images[i].Length); w.Write(offset);
                offset += images[i].Length;
            }
            foreach (var image in images) w.Write(image);
            w.Flush();
            return output.ToArray();
        }

        private static (int Count, int[] Sizes) ReadIcoDirectory(byte[] data)
        {
            Assert.Equal(0, BitConverter.ToUInt16(data, 0));
            Assert.Equal(1, BitConverter.ToUInt16(data, 2));
            int count = BitConverter.ToUInt16(data, 4);
            var sizes = new int[count];
            for (int i = 0; i < count; i++)
            {
                int w = data[6 + 16 * i];
                sizes[i] = w == 0 ? 256 : w;
                int length = BitConverter.ToInt32(data, 6 + 16 * i + 8), offset = BitConverter.ToInt32(data, 6 + 16 * i + 12);
                Assert.True(offset + length <= data.Length);
                Assert.Equal(0x89, data[offset]);   // PNG signature
            }
            return (count, sizes);
        }
    }
}
