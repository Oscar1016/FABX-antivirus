using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace Fabx.Ui
{
    /// <summary>
    /// Keeps several toasts from overlapping: the first sits in the bottom right corner, each new one goes above the ones still open,
    /// and when one closes the rest move down. Use it from the UI thread.
    /// </summary>
    public sealed class ToastStack
    {
        private const int GapUnits = 8;

        private readonly List<ToastForm> _toasts = new();
        private readonly Func<Rectangle> _workingArea;
        private readonly Action<ToastForm> _show;

        /// <param name="workingArea">The area to fill (default: the primary screen's working area).</param>
        /// <param name="show">How a toast is shown (default: <c>Show()</c>, which does not take the focus).</param>
        public ToastStack(Func<Rectangle>? workingArea = null, Action<ToastForm>? show = null)
        {
            _workingArea = workingArea ?? (() => Screen.PrimaryScreen?.WorkingArea ?? SystemInformation.WorkingArea);
            _show = show ?? (toast => toast.Show());
        }

        public int Count => _toasts.Count;

        public void Add(ToastForm toast)
        {
            toast.ManagedPlacement = true;
            toast.StartPosition = FormStartPosition.Manual;
            _toasts.Add(toast);
            void Remove(object? s, EventArgs e) { if (_toasts.Remove(toast)) Reflow(); }
            toast.FormClosed += (s, e) => Remove(s, e);
            toast.Disposed += Remove;
            toast.Shown += (_, _) => Reflow();   // the real size is known now
            Reflow();
            _show(toast);
        }

        private void Reflow()
        {
            if (_toasts.Count == 0) return;
            var first = _toasts[0];
            var positions = Positions(_workingArea(), _toasts.ConvertAll(SizeOf), Margin(first), Gap(first));
            for (var i = 0; i < _toasts.Count; i++)
                if (!_toasts[i].IsDisposed) _toasts[i].Location = positions[i];
        }

        /// <summary>Top left corner of each toast, the first at the bottom right and the rest above it, each pulled to the right edge.</summary>
        public static IReadOnlyList<Point> Positions(Rectangle workingArea, IReadOnlyList<Size> sizes, int margin, int gap)
        {
            var result = new List<Point>();
            var bottom = workingArea.Bottom - margin;
            foreach (var size in sizes)
            {
                result.Add(new Point(workingArea.Right - size.Width - margin, bottom - size.Height));
                bottom -= size.Height + gap;
            }
            return result;
        }

        internal static Size SizeOf(ToastForm toast) =>
            toast.IsHandleCreated && toast.Visible ? toast.Size : toast.GetPreferredSize(Size.Empty);

        internal static int Margin(Form form) => form.LogicalToDeviceUnits(ToastForm.ToastMargin);

        internal static int Gap(Form form) => form.LogicalToDeviceUnits(GapUnits);
    }
}
