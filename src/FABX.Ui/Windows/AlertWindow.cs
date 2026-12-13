using System.Drawing;
using System.Windows.Forms;

namespace Fabx.Ui
{
    /// <summary>The big alert for a frozen group (diseno 5.6): always on top and active, with the two buttons and "Ver detalles".</summary>
    public sealed class AlertWindow : ThemedForm
    {
        private readonly Button _block;
        private readonly Button _allow;
        private readonly TextBox _details;
        private readonly Button _toggle;

        public AlertWindow(FreezeAlertView view, Texts texts, Theme? theme = null) : base(texts, theme)
        {
            Text = view.Title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            TopMost = true;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            var column = NewColumn();
            AddLabel(column, view.Title, bold: true);
            for (var i = 0; i < view.Lines.Count; i++) AddLabel(column, view.Lines[i], bold: i == 0);
            if (view.Warning != null) AddLabel(column, view.Warning, bold: true, color: Colors.Danger);

            _block = MakeButton(view.Block.Text, primary: true, uac: view.Block.NeedsUac);
            _block.Click += (_, _) => Choose(view.Block.Id);
            _allow = MakeButton(view.Allow.Text, primary: false, uac: view.Allow.NeedsUac);
            _allow.Click += (_, _) => Choose(view.Allow.Id);
            column.Controls.Add(NewButtonRow(new[] { _block, _allow }));

            _details = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Text = view.Details,
                Visible = false,
                Size = new Size(TextWidth, 150),
                BackColor = Colors.Surface,
                ForeColor = Colors.Fore,
                BorderStyle = BorderStyle.FixedSingle,
            };
            _toggle = MakeButton(T.ViewDetails, primary: false);
            _toggle.Click += (_, _) =>
            {
                _details.Visible = !_details.Visible;
                _toggle.Text = _details.Visible ? T.HideDetails : T.ViewDetails;
            };
            column.Controls.Add(_toggle);
            column.Controls.Add(_details);
            Controls.Add(column);
            // The first focus is on something harmless: a stray Enter or space must never close or approve a program.
            ActiveControl = _toggle;
        }

        /// <summary>Esc closes the window without deciding: the program stays frozen and pending.</summary>
        protected override bool EscapeCloses => true;

        /// <summary>Blocks both buttons while the tray calls the service (the answer comes later), so one click is one request.</summary>
        public void SetBusy(bool busy)
        {
            _block.Enabled = !busy;
            _allow.Enabled = !busy;
        }
    }
}
