using System;
using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Fabx.Ui
{
    /// <summary>
    /// The colours of a window: light or dark from Windows' "app mode", or only the system colours while high contrast is on; plus
    /// the Windows 11 corner and title-bar hints. Text pairs keep at least 4.5:1 and control borders 3:1 (ContrastTests).
    /// </summary>
    public sealed class Theme
    {
        public bool IsDark { get; private init; }
        public bool IsHighContrast { get; private init; }
        public Color Back { get; private init; }
        public Color Surface { get; private init; }
        public Color Fore { get; private init; }
        public Color Muted { get; private init; }
        /// <summary>Decorative lines: card edges and separators.</summary>
        public Color Border { get; private init; }
        public Color ControlBorder { get; private init; }
        public Color Accent { get; private init; }
        public Color AccentFore { get; private init; }
        public Color Link { get; private init; }
        public Color Danger { get; private init; }
        public Color ButtonBack { get; private init; }
        public Color ButtonFore { get; private init; }
        /// <summary>The text of a button that cannot be pressed right now.</summary>
        public Color Disabled { get; private init; }
        /// <summary>Start (left) of the main window's header gradient.</summary>
        public Color Header { get; private init; }
        /// <summary>End (right) of the main window's header gradient.</summary>
        public Color HeaderEnd { get; private init; }
        public Color HeaderFore { get; private init; }
        public Color HeaderButtonBack { get; private init; }
        /// <summary>The main window's header when something needs the user (amber) or the service is away (grey), start and end of its gradient.</summary>
        public Color HeaderWarn { get; private init; }
        public Color HeaderWarnEnd { get; private init; }
        public Color HeaderOff { get; private init; }
        public Color HeaderOffEnd { get; private init; }
        public Color Good { get; private init; }
        public Color Warn { get; private init; }

        /// <summary>Opacity (of 255) of the fill behind a card's chip, in the chip's own colour.</summary>
        public const int ChipFillAlpha = 20;

        public static readonly Theme Light = new()
        {
            IsDark = false,
            Back = Color.FromArgb(0xF7, 0xF7, 0xF8),
            Surface = Color.White,
            Fore = Color.FromArgb(0x1B, 0x1B, 0x1F),
            Muted = Color.FromArgb(0x5F, 0x63, 0x6B),
            Border = Color.FromArgb(0xD0, 0xD3, 0xD9),
            ControlBorder = Color.FromArgb(0x80, 0x85, 0x8E),
            Accent = Color.FromArgb(0x15, 0x80, 0x3D),
            AccentFore = Color.White,
            Link = Color.FromArgb(0x15, 0x80, 0x3D),
            Danger = Color.FromArgb(0xB4, 0x23, 0x18),
            ButtonBack = Color.FromArgb(0xEA, 0xEC, 0xF0),
            ButtonFore = Color.FromArgb(0x1B, 0x1B, 0x1F),
            Disabled = Color.FromArgb(0x5F, 0x63, 0x6B),
            Header = Color.FromArgb(0x15, 0x80, 0x3D),
            HeaderEnd = Color.FromArgb(0x13, 0x87, 0x3D),
            HeaderFore = Color.White,
            HeaderButtonBack = Color.White,
            HeaderWarn = Color.FromArgb(0x92, 0x40, 0x0E),
            HeaderWarnEnd = Color.FromArgb(0xB4, 0x53, 0x09),
            HeaderOff = Color.FromArgb(0x4B, 0x55, 0x63),
            HeaderOffEnd = Color.FromArgb(0x6B, 0x72, 0x80),
            Good = Color.FromArgb(0x15, 0x80, 0x3D),
            Warn = Color.FromArgb(0xB4, 0x53, 0x09),
        };

        public static readonly Theme Dark = new()
        {
            IsDark = true,
            Back = Color.FromArgb(0x20, 0x20, 0x24),
            Surface = Color.FromArgb(0x2B, 0x2B, 0x31),
            Fore = Color.FromArgb(0xF2, 0xF2, 0xF4),
            Muted = Color.FromArgb(0xA6, 0xAA, 0xB3),
            Border = Color.FromArgb(0x48, 0x4A, 0x52),
            ControlBorder = Color.FromArgb(0x76, 0x79, 0x84),
            Accent = Color.FromArgb(0x4A, 0xDE, 0x80),
            AccentFore = Color.FromArgb(0x0B, 0x1F, 0x12),
            Link = Color.FromArgb(0x4A, 0xDE, 0x80),
            Danger = Color.FromArgb(0xFF, 0x7A, 0x6B),
            ButtonBack = Color.FromArgb(0x3A, 0x3B, 0x42),
            ButtonFore = Color.FromArgb(0xF2, 0xF2, 0xF4),
            Disabled = Color.FromArgb(0xA6, 0xAA, 0xB3),
            Header = Color.FromArgb(0x14, 0x53, 0x2D),
            HeaderEnd = Color.FromArgb(0x16, 0x65, 0x34),
            HeaderFore = Color.White,
            HeaderButtonBack = Color.White,
            HeaderWarn = Color.FromArgb(0x78, 0x35, 0x0F),
            HeaderWarnEnd = Color.FromArgb(0x92, 0x40, 0x0E),
            HeaderOff = Color.FromArgb(0x37, 0x41, 0x51),
            HeaderOffEnd = Color.FromArgb(0x4B, 0x55, 0x63),
            Good = Color.FromArgb(0x4A, 0xDE, 0x80),
            Warn = Color.FromArgb(0xFB, 0xBF, 0x24),
        };

        /// <summary>Only the user's own system colours, flat (no gradient), with visible borders.</summary>
        private static Theme FromSystemColors()
        {
            Color C(KnownColor name) => UiEnvironment.SystemColor(name);
            var window = C(KnownColor.Window);
            var text = C(KnownColor.WindowText);
            return new Theme
            {
                IsHighContrast = true,
                Back = window,
                Surface = window,
                Fore = text,
                Muted = text,
                Border = text,
                ControlBorder = text,
                Accent = C(KnownColor.Highlight),
                AccentFore = C(KnownColor.HighlightText),
                Link = C(KnownColor.HotTrack),
                Danger = text,
                ButtonBack = C(KnownColor.ButtonFace),
                ButtonFore = C(KnownColor.ControlText),
                Disabled = C(KnownColor.GrayText),
                Header = window,
                HeaderEnd = window,
                HeaderFore = text,
                HeaderButtonBack = C(KnownColor.ButtonFace),
                HeaderWarn = window,
                HeaderWarnEnd = window,
                HeaderOff = window,
                HeaderOffEnd = window,
                Good = text,
                Warn = text,
            };
        }

        private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        /// <summary>High contrast when Windows says so; else dark when <c>AppsUseLightTheme</c> is 0, light when it is 1, missing or unreadable.</summary>
        public static Theme Detect()
        {
            if (UiEnvironment.HighContrast()) return FromSystemColors();
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
                return key?.GetValue("AppsUseLightTheme") is int value && value == 0 ? Dark : Light;
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
            {
                return Light;
            }
        }

        /// <summary>The interface font; <paramref name="textScale"/> is Windows' "text size" factor.</summary>
        public static Font CreateFont(bool bold = false, float textScale = 1f) =>
            new("Segoe UI", 9f * textScale, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);

        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        private const int DwmwaUseImmersiveDarkMode = 20;
        private const int DwmwaWindowCornerPreference = 33;
        private const int DwmwcpRound = 2;

        /// <summary>Rounded corners (Windows 11) and, in the dark theme, a dark title bar. Failure is ignored: older Windows just keeps square corners.</summary>
        public void StyleWindow(IntPtr hwnd)
        {
            try
            {
                var round = DwmwcpRound;
                DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref round, sizeof(int));
                var dark = IsDark ? 1 : 0;
                DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        }
    }
}
