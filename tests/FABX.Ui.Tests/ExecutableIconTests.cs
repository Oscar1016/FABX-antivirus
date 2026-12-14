using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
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

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, IntPtr[] icons, uint[]? ids, uint count, uint flags);

        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr handle);

        /// <summary>Writes fabx.ico only when FABX_WRITE_ICON names the output file: <c>FABX_WRITE_ICON=src\FABX.Ui\fabx.ico dotnet test tests/FABX.Ui.Tests --filter WriteIcon</c>.</summary>
        [Fact]
        public void WriteIcon()
        {
            var path = Environment.GetEnvironmentVariable("FABX_WRITE_ICON");
            if (string.IsNullOrWhiteSpace(path)) return;
            File.WriteAllBytes(path, BuildIco(IconSizes));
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
            var version = typeof(ExecutableIconTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "ExpectedVersion").Value!;
            Assert.Equal(version + ".0", v.FileVersion);
            Assert.Equal(version, v.ProductVersion);   // no "+commit" suffix
            Assert.True(ExtractIconEx(path, -1, null, null, 0) > 0, "no embedded icon: " + exe);

            // The embedded 32 px icon is the one in fabx.ico, pixel for pixel.
            var ico = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fabx.ico");
            Assert.True(File.Exists(ico), ico);
            var handles = new IntPtr[1];
            Assert.Equal(1u, PrivateExtractIcons(path, 0, 32, 32, handles, null, 1, 0));
            try
            {
                using var embedded = Icon.FromHandle(handles[0]);
                using var expected = new Icon(ico, 32, 32);
                using var a = ToArgb(embedded.ToBitmap());
                using var b = ToArgb(expected.ToBitmap());
                Assert.Equal(Pixels(b), Pixels(a));
            }
            finally { DestroyIcon(handles[0]); }
        }

        private static Bitmap ToArgb(Bitmap source)
        {
            var copy = new Bitmap(32, 32, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(copy);
            g.Clear(Color.Transparent);
            g.DrawImageUnscaled(source, 0, 0);
            return copy;
        }

        private static int[] Pixels(Bitmap bitmap) =>
            Enumerable.Range(0, 32 * 32).Select(i => bitmap.GetPixel(i % 32, i / 32).ToArgb()).ToArray();

        /// <summary>16 to 48 px as 32-bit BMP (DIB) entries with an AND mask, 256 px as PNG (the safest layout for every Windows shell).</summary>
        private static byte[] BuildIco(IReadOnlyList<int> sizes)
        {
            var images = new List<byte[]>();
            foreach (var size in sizes)
            {
                using var bitmap = TrayIcons.DrawBitmap(TrayIconState.Normal, size);
                using var ms = new MemoryStream();
                if (size >= 256) bitmap.Save(ms, ImageFormat.Png);
                else WriteDib(ms, bitmap, size);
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

        private static void WriteDib(Stream stream, Bitmap bitmap, int size)
        {
            using var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            w.Write(40); w.Write(size); w.Write(size * 2);   // BITMAPINFOHEADER: height covers the XOR bitmap and the AND mask
            w.Write((ushort)1); w.Write((ushort)32); w.Write(0); w.Write(0);
            w.Write(0); w.Write(0); w.Write(0); w.Write(0);
            for (int y = size - 1; y >= 0; y--)   // bottom-up BGRA
                for (int x = 0; x < size; x++) w.Write(bitmap.GetPixel(x, y).ToArgb());
            var maskRow = new byte[((size + 31) / 32) * 4];   // all zero: the alpha channel does the masking
            for (int y = 0; y < size; y++) w.Write(maskRow);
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
                if (sizes[i] == 256) Assert.Equal(0x89, data[offset]);   // PNG signature
                else
                {
                    Assert.Equal(40, BitConverter.ToInt32(data, offset));                   // BITMAPINFOHEADER
                    Assert.Equal(sizes[i], BitConverter.ToInt32(data, offset + 4));
                    Assert.Equal(sizes[i] * 2, BitConverter.ToInt32(data, offset + 8));      // XOR bitmap plus AND mask
                    Assert.Equal(32, BitConverter.ToUInt16(data, offset + 14));
                    Assert.Equal(40 + sizes[i] * sizes[i] * 4 + sizes[i] * (((sizes[i] + 31) / 32) * 4), length);
                }
            }
            return (count, sizes);
        }
    }
}
