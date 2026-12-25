using System;
using System.Linq;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace Fabx.Ui
{
    /// <summary>
    /// The confirmation of the elevated helper: who, where from, signature, hash and what saying yes means. "Cancelar" is the
    /// default button (Enter and Esc both cancel), so nothing is allowed by accident.
    /// </summary>
    public sealed class ConfirmWindow : ThemedForm
    {
        private readonly Button _yes;
        private readonly Timer _tick = new() { Interval = 100 };

        /// <summary>The delay rule of "yes": enabled about a second after each activation of the window.</summary>
        internal YesGate Gate { get; }

        public ConfirmWindow(ConfirmView view, Texts texts, Theme? theme = null, TimeSpan? yesDelay = null) : base(texts, theme)
        {
            Gate = new YesGate(yesDelay);
            Text = Caption + " — " + view.Title;
            AccessibleDescription = string.Join(" ", view.Facts(T).Select(f => f[0].Text + ": " + f[1].Text + ".")) + " " + view.Consequence;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            TopMost = true;
            StartPosition = FormStartPosition.CenterScreen;
            var column = NewColumn(new Padding(22, 18, 22, 18));
            column.Controls.Add(NewText(view.Title, Look.Heading, width: ContentWidth));
            column.Controls.Add(Below(NewFacts(T.LabelProgram, view.Facts(T)), 12));
            column.Controls.Add(Below(NewText(view.Consequence, Look.Strong, c => c.Danger, ContentWidth), 14));

            var yes = MakeButton(view.YesText);
            yes.Enabled = false;
            NeverByEnter(yes);
            _yes = yes;
            yes.Click += (_, _) => Choose(Actions.Yes);
            var cancel = MakeButton(T.ConfirmCancel, primary: true);
            cancel.Click += (_, _) => Choose(Actions.Cancel);
            BuildDialog(column, line: null, left: null, yes, cancel);

            AcceptButton = cancel;
            CancelButton = cancel;
            ActiveControl = cancel;
            _tick.Tick += (_, _) => RefreshYes(DateTime.UtcNow);
        }

        internal void RefreshYes(DateTime nowUtc) => _yes.Enabled = Gate.IsEnabled(nowUtc);

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            Gate.Activated(DateTime.UtcNow);
            RefreshYes(DateTime.UtcNow);
            _tick.Start();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Announce(AccessibleEvents.SystemAlert);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            Gate.Deactivated();
            _yes.Enabled = false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _tick.Dispose();
            base.Dispose(disposing);
        }
    }
}
