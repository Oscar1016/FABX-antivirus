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

        private static void AtLeast(double minimum, Color fore, Color back, string what) =>
            Assert.True(Ratio(fore, back) >= minimum, $"{what}: {Ratio(fore, back):0.00}:1 (needs {minimum}:1)");

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Text_is_readable_against_what_is_behind_it(bool dark)
        {
            var t = dark ? Theme.Dark : Theme.Light;
            foreach (var (back, name) in new[] { (t.Back, "Back"), (t.Side, "Side") })
            {
                AtLeast(4.5, t.Fore, back, "Fore on " + name);
                AtLeast(4.5, t.Muted, back, "Muted on " + name);
                AtLeast(4.5, t.Danger, back, "Danger on " + name);
                AtLeast(4.5, t.Link, back, "Link on " + name);
                AtLeast(4.5, t.Disabled, back, "Disabled on " + name);
            }
            AtLeast(4.5, t.SelectedFore, t.Selected, "selected");
            AtLeast(4.5, t.ButtonFore, t.ButtonBack, "button");
            AtLeast(4.5, t.AccentFore, t.Accent, "highlighted button");
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Control_borders_and_the_focus_ring_stand_out(bool dark)
        {
            var t = dark ? Theme.Dark : Theme.Light;
            foreach (var back in new[] { t.Back, t.Side })
            {
                AtLeast(3, t.ControlBorder, back, "button border");
                AtLeast(3, t.Accent, back, "highlighted button edge");
                AtLeast(3, t.Fore, back, "focus ring");
                AtLeast(3, t.Danger, back, "the mark of something frozen");
                AtLeast(3, t.Muted, back, "the mark of a service that is away");
            }
            AtLeast(3, t.Accent, t.Selected, "the bar of the page shown");
        }
    }
}
