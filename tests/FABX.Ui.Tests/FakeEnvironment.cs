using System;
using System.Drawing;
using System.Windows.Forms;

namespace Fabx.Ui.Tests
{
    /// <summary>
    /// Answers for Windows' accessibility settings and screen while a test runs; dispose to restore. The user's registry and
    /// settings are never touched.
    /// </summary>
    internal sealed class FakeEnvironment : IDisposable
    {
        private readonly Func<object?> _textScale = UiEnvironment.TextScaleValue;
        private readonly Func<bool> _highContrast = UiEnvironment.HighContrast;
        private readonly Func<KnownColor, Color> _systemColor = UiEnvironment.SystemColor;
        private readonly Func<Form, Rectangle> _workingArea = UiEnvironment.WorkingArea;
        private readonly Func<uint?> _messageDuration = UiEnvironment.MessageDurationSeconds;

        /// <summary>A working area no window reaches the edges of, far off screen.</summary>
        public Rectangle Area = new(-30000, -30000, 6000, 5000);
        public bool HighContrast;

        public FakeEnvironment(object? textScale = null, bool highContrast = false)
        {
            HighContrast = highContrast;
            UiEnvironment.TextScaleValue = () => textScale;
            UiEnvironment.HighContrast = () => HighContrast;
            UiEnvironment.WorkingArea = _ => Area;
            UiEnvironment.MessageDurationSeconds = () => 5;
        }

        public void Dispose()
        {
            UiEnvironment.TextScaleValue = _textScale;
            UiEnvironment.HighContrast = _highContrast;
            UiEnvironment.SystemColor = _systemColor;
            UiEnvironment.WorkingArea = _workingArea;
            UiEnvironment.MessageDurationSeconds = _messageDuration;
        }
    }
}
