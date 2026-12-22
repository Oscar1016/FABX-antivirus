using System;
using System.Drawing;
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
            AccessibleDescription = string.Join(" ", new[]
            {
                T.LabelProgram + ": " + view.ProgramName + ".", T.LabelPath + ": " + view.ImagePath + ".", T.LabelSigner + ": " + view.Signer + ".",
                T.LabelHash + ": " + view.Sha256 + ".", view.Consequence,
            });
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            TopMost = true;
            StartPosition = FormStartPosition.CenterScreen;
            var column = NewColumn();
            AddHeading(column, view.Title, MakePicture(IconImage(SystemIcons.Shield, 20)));
            AddField(column, T.LabelProgram, view.ProgramName);
            AddField(column, T.LabelPath, view.ImagePath);
            AddField(column, T.LabelSigner, view.Signer);
            AddField(column, T.LabelHash, view.Sha256);
            var consequence = AddLabel(column, view.Consequence, bold: true, color: c => c.Danger);
            consequence.Margin = new Padding(0, 8, 0, 4);

            var yes = MakeButton(view.YesText, primary: false);
            yes.Enabled = false;
            NeverByEnter(yes);
            _yes = yes;
            yes.Click += (_, _) => Choose(Actions.Yes);
            var cancel = MakeButton(T.ConfirmCancel, primary: true);
            cancel.Click += (_, _) => Choose(Actions.Cancel);
            column.Controls.Add(NewButtonRow(new[] { yes, cancel }));
            Controls.Add(column);
            EndBuild(column);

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

        private void AddField(Control parent, string caption, string value)
        {
            AddLabel(parent, caption, color: c => c.Muted).Margin = new Padding(0, 4, 0, 0);
            AddLabel(parent, value);
        }
    }
}
