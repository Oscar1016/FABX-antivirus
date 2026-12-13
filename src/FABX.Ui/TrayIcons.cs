using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Fabx.Ui
{
    /// <summary>The tray shield, drawn with GDI+ at run time (no image files): blue, with a red dot when something waits, grey when offline.</summary>
    public static class TrayIcons
    {
        public static readonly IReadOnlyList<int> Sizes = new[] { 16, 20, 24, 32 };

        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr handle);

        /// <summary>The caller owns the icon: disposing it destroys the native handle.</summary>
        public static Icon Create(TrayIconState state, int size)
        {
            using var bitmap = DrawBitmap(state, size);
            var hicon = bitmap.GetHicon();
            try
            {
                // Icon.FromHandle does not own the handle; the clone is a copy that does, so the original can be destroyed now.
                using var borrowed = Icon.FromHandle(hicon);
                return (Icon)borrowed.Clone();
            }
            finally { DestroyIcon(hicon); }
        }

        public static Bitmap DrawBitmap(TrayIconState state, int size)
        {
            var bitmap = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bitmap);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            var body = state == TrayIconState.Offline ? Color.FromArgb(0x8A, 0x8F, 0x98) : Color.FromArgb(0x1F, 0x5F, 0xD6);
            var edge = state == TrayIconState.Offline ? Color.FromArgb(0x5F, 0x63, 0x6B) : Color.FromArgb(0x13, 0x3F, 0x94);
            float s = size;
            using (var shield = new GraphicsPath())
            {
                // Flat top with a small notch, straight sides, a point at the bottom.
                shield.AddPolygon(new[]
                {
                    new PointF(s * 0.50f, s * 0.06f), new PointF(s * 0.88f, s * 0.20f), new PointF(s * 0.88f, s * 0.52f),
                    new PointF(s * 0.50f, s * 0.95f), new PointF(s * 0.12f, s * 0.52f), new PointF(s * 0.12f, s * 0.20f),
                });
                using var fill = new SolidBrush(body);
                using var pen = new Pen(edge, Math.Max(1f, s / 16f));
                g.FillPath(fill, shield);
                g.DrawPath(pen, shield);
            }
            using (var shine = new SolidBrush(Color.FromArgb(70, Color.White)))
                g.FillPolygon(shine, new[] { new PointF(s * 0.50f, s * 0.12f), new PointF(s * 0.82f, s * 0.24f), new PointF(s * 0.82f, s * 0.40f), new PointF(s * 0.50f, s * 0.34f) });
            if (state == TrayIconState.Attention)
            {
                var d = s * 0.42f;
                var rect = new RectangleF(s - d, s - d, d, d);
                using var dot = new SolidBrush(Color.FromArgb(0xE5, 0x2A, 0x1F));
                using var ring = new Pen(Color.White, Math.Max(1f, s / 16f));
                g.FillEllipse(dot, rect);
                g.DrawEllipse(ring, rect);
            }
            return bitmap;
        }
    }
}
