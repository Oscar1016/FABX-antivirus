using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Fabx.Ui
{
    /// <summary>
    /// What the windows ask Windows about (accessibility settings, screen, colours). Read only; the fields are there so tests and
    /// the gallery can answer instead of the machine they run on.
    /// </summary>
    internal static class UiEnvironment
    {
        /// <summary>The "Text size" setting: <c>TextScaleFactor</c>, a DWORD from 100 to 225 (percent); null when not set.</summary>
        public static Func<object?> TextScaleValue = ReadTextScale;
        public static Func<bool> HighContrast = () => SystemInformation.HighContrast;
        /// <summary>The colours of the high-contrast theme.</summary>
        public static Func<KnownColor, Color> SystemColor = Color.FromKnownColor;
        /// <summary>The working area of the screen a window is on.</summary>
        public static Func<Form, Rectangle> WorkingArea = ScreenArea;
        /// <summary>Windows' "show notifications for" time; null when it cannot be read.</summary>
        public static Func<uint?> MessageDurationSeconds = ReadMessageDuration;

        /// <summary>The text size as a factor, 1 when unset or not a value Windows would write.</summary>
        public static float TextScale()
        {
            var value = TextScaleValue();
            return value is int percent && percent >= 100 && percent <= 225 ? percent / 100f : 1f;
        }

        private static object? ReadTextScale()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Accessibility");
                return key?.GetValue("TextScaleFactor");
            }
            catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException) { return null; }
        }

        private static Rectangle ScreenArea(Form form) =>
            form.IsHandleCreated && form.Visible ? Screen.FromHandle(form.Handle).WorkingArea
            : Screen.PrimaryScreen?.WorkingArea ?? SystemInformation.WorkingArea;

        private const uint SpiGetMessageDuration = 0x2016;

        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
        private static extern bool SystemParametersInfo(uint action, uint param, out uint value, uint winIni);

        private static uint? ReadMessageDuration() => SystemParametersInfo(SpiGetMessageDuration, 0, out var seconds, 0) ? seconds : null;
    }
}
