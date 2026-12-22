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
            var offline = state == TrayIconState.Offline;
            var bitmap = DrawLogo(size, inverted: false,
                offline ? Color.FromArgb(0x8A, 0x8F, 0x98) : Color.FromArgb(0x16, 0xA3, 0x4A),
                offline ? Color.FromArgb(0x5F, 0x63, 0x6B) : Color.FromArgb(0x0F, 0x7A, 0x37));
            using var g = Graphics.FromImage(bitmap);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = size;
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

        /// <summary>
        /// The badge alone: a rounded square with an X. <paramref name="inverted"/> paints a white square with a coloured X
        /// (for the green header of the main window); otherwise a coloured square with a white X.
        /// </summary>
        public static Bitmap DrawLogo(int size, bool inverted) =>
            DrawLogo(size, inverted, Color.FromArgb(0x16, 0xA3, 0x4A), Color.FromArgb(0x0F, 0x7A, 0x37));

        /// <summary>The badge in two given colours (high contrast).</summary>
        public static Bitmap DrawLogo(int size, Color body, Color cross) => DrawLogo(size, false, body, body, cross);

        private static Bitmap DrawLogo(int size, bool inverted, Color body, Color edge, Color? crossColor = null)
        {
            var bitmap = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bitmap);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            float s = size;
            var radius = s * 0.22f;
            var box = new RectangleF(s * 0.06f, s * 0.06f, s * 0.88f, s * 0.88f);
            using (var badge = new GraphicsPath())
            {
                var d = radius * 2;
                badge.AddArc(box.Left, box.Top, d, d, 180, 90);
                badge.AddArc(box.Right - d, box.Top, d, d, 270, 90);
                badge.AddArc(box.Right - d, box.Bottom - d, d, d, 0, 90);
                badge.AddArc(box.Left, box.Bottom - d, d, d, 90, 90);
                badge.CloseFigure();
                using var fill = new SolidBrush(inverted ? Color.White : body);
                g.FillPath(fill, badge);
                if (!inverted)
                {
                    using var pen = new Pen(edge, Math.Max(1f, s / 16f));
                    g.DrawPath(pen, badge);
                }
            }
            using (var cross = new Pen(crossColor ?? (inverted ? body : Color.White), s * 0.16f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawLine(cross, s * 0.30f, s * 0.30f, s * 0.70f, s * 0.70f);
                g.DrawLine(cross, s * 0.70f, s * 0.30f, s * 0.30f, s * 0.70f);
            }
            return bitmap;
        }
    }
}
