using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Fabx.Ui
{
    /// <summary>What a window lends to the parts FABX draws by hand: its theme, its scale and its fonts (the window owns and disposes them).</summary>
    internal sealed class Look
    {
        private readonly Func<Theme> _theme;
        private readonly Func<float, int> _px;

        public Look(Func<Theme> theme, Func<float, int> px) { _theme = theme; _px = px; }

        public Theme Theme => _theme();
        /// <summary>A logical size in the window's pixels.</summary>
        public int Px(float logical) => _px(logical);

        public Font Small { get; init; } = null!;
        public Font Text { get; init; } = null!;
        public Font Strong { get; init; } = null!;
        /// <summary>The heading of a dialog.</summary>
        public Font Heading { get; init; } = null!;
        /// <summary>The heading of a page of the main window.</summary>
        public Font Title { get; init; } = null!;
        /// <summary>Windows' own icons; null when this Windows has none (then only the words show).</summary>
        public Font? Icons { get; init; }

        public Color Of(Tone tone) => tone switch
        {
            Tone.Muted => Theme.Muted,
            Tone.Danger => Theme.Danger,
            _ => Theme.Fore,
        };
    }

    /// <summary>Text and shapes, measured the way they are drawn.</summary>
    internal static class Draw
    {
        private const TextFormatFlags Plain = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        /// <summary>Wraps between words and, when one word (a path, a hash) is wider than the room, inside it: nothing is cut.</summary>
        private const TextFormatFlags Wrap = Plain | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl;

        // Without a device to measure on, TextRenderer forgets NoPadding and every text comes out some pixels wider than it is drawn.
        [ThreadStatic] private static Graphics? _device;
        private static Graphics Device => _device ??= Graphics.FromHwnd(IntPtr.Zero);

        public static Size Measure(string text, Font font) =>
            TextRenderer.MeasureText(Device, text, font, new Size(int.MaxValue, int.MaxValue), Plain | TextFormatFlags.SingleLine);

        /// <summary>The height of the text wrapped at this width.</summary>
        public static int Height(string text, Font font, int width) =>
            Math.Max(font.Height, TextRenderer.MeasureText(Device, text, font, new Size(Math.Max(10, width), int.MaxValue), Wrap).Height);

        public static void Wrapped(Graphics g, string text, Font font, Rectangle area, Color color, bool right = false) =>
            TextRenderer.DrawText(g, text, font, area, color, Wrap | (right ? TextFormatFlags.Right : TextFormatFlags.Left));

        /// <summary>One line, centred in the height of the area; what does not fit ends in "…".</summary>
        public static void Line(Graphics g, string text, Font font, Rectangle area, Color color, TextFormatFlags extra = TextFormatFlags.Left) =>
            TextRenderer.DrawText(g, text, font, area, color, Plain | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | extra);

        public static Color Blend(Color top, Color bottom, double amount) => Color.FromArgb(
            (int)Math.Round(top.R * amount + bottom.R * (1 - amount)),
            (int)Math.Round(top.G * amount + bottom.G * (1 - amount)),
            (int)Math.Round(top.B * amount + bottom.B * (1 - amount)));

        /// <summary>Smooth shapes whose straight edges fall on whole pixels.</summary>
        public static void Smooth(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half;
        }

        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            var d = Math.Max(1f, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
            var path = new GraphicsPath();
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        /// <summary>A line of this width inside the edges of the box.</summary>
        public static void Outline(Graphics g, Rectangle box, float radius, Color color, float width)
        {
            var inside = RectangleF.Inflate(box, -width / 2, -width / 2);
            if (inside.Width <= 0 || inside.Height <= 0) return;
            using var path = RoundRect(inside, Math.Max(0.5f, radius - width / 2));
            using var pen = new Pen(color, width);
            g.DrawPath(pen, path);
        }

        /// <summary>A check mark inside this square.</summary>
        public static void Check(Graphics g, RectangleF r, Color color, float width)
        {
            using var pen = RoundPen(color, width);
            g.DrawLines(pen, new[] { At(r, 0.26f, 0.52f), At(r, 0.43f, 0.68f), At(r, 0.74f, 0.34f) });
        }

        public static PointF At(RectangleF r, float x, float y) => new(r.X + r.Width * x, r.Y + r.Height * y);

        public static Pen RoundPen(Color color, float width) => new(color, width) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };

        /// <summary>The colour a control stands on: that of the nearest parent that is not see-through.</summary>
        public static Color Behind(Control control)
        {
            var parent = control.Parent;
            while (parent != null && parent.BackColor.A < 255) parent = parent.Parent;
            return parent?.BackColor ?? control.BackColor;
        }
    }
}
