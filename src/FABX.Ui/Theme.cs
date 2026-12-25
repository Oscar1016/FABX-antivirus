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
        /// <summary>Behind what a window says.</summary>
        public Color Back { get; private init; }
        /// <summary>Behind the menu of the main window and the button bar of a dialog.</summary>
        public Color Side { get; private init; }
        /// <summary>The page shown in the menu and the selected row of a list.</summary>
        public Color Selected { get; private init; }
        public Color SelectedFore { get; private init; }
        public Color Fore { get; private init; }
        public Color Muted { get; private init; }
        /// <summary>Decorative lines between rows and around notices.</summary>
        public Color Border { get; private init; }
        public Color ControlBorder { get; private init; }
        /// <summary>The state "protected" and the main button of a window: nothing else is filled with it.</summary>
        public Color Accent { get; private init; }
        public Color AccentFore { get; private init; }
        public Color Link { get; private init; }
        /// <summary>What FABX froze, and what may do harm.</summary>
        public Color Danger { get; private init; }
        public Color ButtonBack { get; private init; }
        public Color ButtonFore { get; private init; }
        /// <summary>The text of a button that cannot be pressed right now.</summary>
        public Color Disabled { get; private init; }

        public static readonly Theme Light = new()
        {
            IsDark = false,
            Back = Color.White,
            Side = Color.FromArgb(0xF3, 0xF3, 0xF3),
            Selected = Color.FromArgb(0xE4, 0xE5, 0xE7),
            SelectedFore = Color.FromArgb(0x1B, 0x1B, 0x1F),
            Fore = Color.FromArgb(0x1B, 0x1B, 0x1F),
            Muted = Color.FromArgb(0x5F, 0x63, 0x6B),
            Border = Color.FromArgb(0xE3, 0xE5, 0xE8),
            ControlBorder = Color.FromArgb(0x80, 0x85, 0x8E),
            Accent = Color.FromArgb(0x15, 0x80, 0x3D),
            AccentFore = Color.White,
            Link = Color.FromArgb(0x15, 0x80, 0x3D),
            Danger = Color.FromArgb(0xB4, 0x23, 0x18),
            ButtonBack = Color.White,
            ButtonFore = Color.FromArgb(0x1B, 0x1B, 0x1F),
            Disabled = Color.FromArgb(0x5F, 0x63, 0x6B),
        };

        public static readonly Theme Dark = new()
        {
            IsDark = true,
            Back = Color.FromArgb(0x27, 0x27, 0x2A),
            Side = Color.FromArgb(0x1E, 0x1E, 0x21),
            Selected = Color.FromArgb(0x3A, 0x3A, 0x3F),
            SelectedFore = Color.FromArgb(0xF2, 0xF2, 0xF4),
            Fore = Color.FromArgb(0xF2, 0xF2, 0xF4),
            Muted = Color.FromArgb(0xA6, 0xAA, 0xB3),
            Border = Color.FromArgb(0x40, 0x40, 0x46),
            ControlBorder = Color.FromArgb(0x7C, 0x80, 0x8B),
            Accent = Color.FromArgb(0x4C, 0xC2, 0x7A),
            AccentFore = Color.FromArgb(0x0B, 0x1F, 0x12),
            Link = Color.FromArgb(0x4C, 0xC2, 0x7A),
            Danger = Color.FromArgb(0xFF, 0x7A, 0x6B),
            ButtonBack = Color.FromArgb(0x32, 0x32, 0x36),
            ButtonFore = Color.FromArgb(0xF2, 0xF2, 0xF4),
            Disabled = Color.FromArgb(0xA6, 0xAA, 0xB3),
        };

        /// <summary>Only the user's own system colours, with visible borders.</summary>
        private static Theme FromSystemColors()
        {
            Color C(KnownColor name) => UiEnvironment.SystemColor(name);
            var window = C(KnownColor.Window);
            var text = C(KnownColor.WindowText);
            return new Theme
            {
                IsHighContrast = true,
                Back = window,
                Side = window,
                Selected = C(KnownColor.Highlight),
                SelectedFore = C(KnownColor.HighlightText),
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

        public const string FontName = "Segoe UI";
        public const string StrongFontName = "Segoe UI Semibold";
        /// <summary>The interface's text: 13 pixels at 100 %.</summary>
        public const float TextPoints = 9.75f;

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

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] private static extern int SetWindowTheme(IntPtr hwnd, string? application, string? idList);

        /// <summary>The scroll bars Windows draws in this control, dark in the dark theme. Failure is ignored: they stay light.</summary>
        public void StyleScrollBars(IntPtr hwnd)
        {
            try { SetWindowTheme(hwnd, IsDark ? "DarkMode_Explorer" : null, null); }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        }
    }
}
