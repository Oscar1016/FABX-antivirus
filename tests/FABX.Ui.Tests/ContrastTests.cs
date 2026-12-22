using System;
using System.Drawing;
using Xunit;

namespace Fabx.Ui.Tests
{
    /// <summary>WCAG 2.x contrast of the theme's colour pairs: 4.5:1 for text, 3:1 for control borders and the focus ring.</summary>
    public class ContrastTests
    {
        private static double Luminance(Color c)
        {
            static double Channel(int v) { var s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
            return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        }

        private static double Ratio(Color a, Color b)
        {
            var (x, y) = (Luminance(a), Luminance(b));
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }

        private static Color Over(Color top, int alpha, Color bottom) => Color.FromArgb(
            (top.R * alpha + bottom.R * (255 - alpha) + 127) / 255,
            (top.G * alpha + bottom.G * (255 - alpha) + 127) / 255,
            (top.B * alpha + bottom.B * (255 - alpha) + 127) / 255);

        private static void AtLeast(double minimum, Color fore, Color back, string what) =>
            Assert.True(Ratio(fore, back) >= minimum, $"{what}: {Ratio(fore, back):0.00}:1 (needs {minimum}:1)");

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Text_is_readable_against_what_is_behind_it(bool dark)
        {
            var t = dark ? Theme.Dark : Theme.Light;
            foreach (var (back, name) in new[] { (t.Back, "Back"), (t.Surface, "Surface") })
            {
                AtLeast(4.5, t.Fore, back, "Fore on " + name);
                AtLeast(4.5, t.Muted, back, "Muted on " + name);
                AtLeast(4.5, t.Danger, back, "Danger on " + name);
                AtLeast(4.5, t.Link, back, "Link on " + name);
            }
            AtLeast(4.5, t.ButtonFore, t.ButtonBack, "button");
            AtLeast(4.5, t.AccentFore, t.Accent, "highlighted button");
            foreach (var (chip, name) in new[] { (t.Good, "Good"), (t.Warn, "Warn"), (t.Muted, "Muted") })
                AtLeast(4.5, chip, Over(chip, Theme.ChipFillAlpha, t.Surface), name + " chip");
            foreach (var (start, end, name) in new[] { (t.Header, t.HeaderEnd, "protected"), (t.HeaderWarn, t.HeaderWarnEnd, "attention"), (t.HeaderOff, t.HeaderOffEnd, "offline") })
            {
                // Every point of the gradient: the detail line may be anywhere over it.
                for (var i = 0; i <= 10; i++) AtLeast(4.5, t.HeaderFore, Over(end, i * 255 / 10, start), $"header text, {name}, {i * 10}%");
                AtLeast(4.5, start, t.HeaderButtonBack, "header button, " + name);
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Control_borders_and_the_focus_ring_stand_out(bool dark)
        {
            var t = dark ? Theme.Dark : Theme.Light;
            foreach (var back in new[] { t.Back, t.Surface })
            {
                AtLeast(3, t.ControlBorder, back, "button border");
                AtLeast(3, t.Accent, back, "highlighted button edge");
                AtLeast(3, t.Fore, back, "focus ring");
            }
            foreach (var colour in new[] { t.Header, t.HeaderEnd, t.HeaderWarn, t.HeaderWarnEnd, t.HeaderOff, t.HeaderOffEnd })
                AtLeast(3, t.HeaderFore, colour, "focus ring on the header");
        }
    }
}
