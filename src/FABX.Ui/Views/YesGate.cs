using System;

namespace Fabx.Ui
{
    /// <summary>
    /// When the confirmation's "yes" may be pressed: only a while after the window became the active one, and again after every
    /// re-activation. A program that pops a window over the confirmation, or clicks the instant it appears, never finds it enabled.
    /// Pure (the clock is a parameter) so the rule is tested without windows.
    /// </summary>
    public sealed class YesGate
    {
        public static readonly TimeSpan DefaultDelay = TimeSpan.FromSeconds(1);

        private readonly TimeSpan _delay;
        private DateTime? _activatedUtc;

        public YesGate(TimeSpan? delay = null) { _delay = delay ?? DefaultDelay; }

        public void Activated(DateTime nowUtc) => _activatedUtc = nowUtc;

        public void Deactivated() => _activatedUtc = null;

        public bool IsEnabled(DateTime nowUtc) => _activatedUtc is { } since && nowUtc - since >= _delay;
    }
}
