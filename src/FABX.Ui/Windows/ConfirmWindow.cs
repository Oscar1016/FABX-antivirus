using System.Drawing;
using System.Windows.Forms;

namespace Fabx.Ui
{
    /// <summary>
    /// The confirmation of the elevated helper: who, where from, signature, hash and what saying yes means. "Cancelar" is the
    /// default button (Enter and Esc both cancel), so nothing is allowed by accident.
    /// </summary>
    public sealed class ConfirmWindow : ThemedForm
    {
        public ConfirmWindow(ConfirmView view, Texts texts, Theme? theme = null) : base(texts, theme)
        {
            Text = Caption;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            TopMost = true;
            StartPosition = FormStartPosition.CenterScreen;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            var column = NewColumn();
            AddHeading(column, view.Title, IconImage(SystemIcons.Shield, 20));
            AddField(column, T.LabelProgram, view.ProgramName);
            AddField(column, T.LabelPath, view.ImagePath);
            AddField(column, T.LabelSigner, view.Signer);
            AddField(column, T.LabelHash, view.Sha256);
            var consequence = AddLabel(column, view.Consequence, bold: true, color: Colors.Danger);
            consequence.Margin = new Padding(0, 8, 0, 4);

            var yes = MakeButton(view.YesText, primary: false);
            yes.Click += (_, _) => Choose(Actions.Yes);
            var cancel = MakeButton(T.ConfirmCancel, primary: true);
            cancel.Click += (_, _) => Choose(Actions.Cancel);
            column.Controls.Add(NewButtonRow(new[] { yes, cancel }));
            Controls.Add(column);

            AcceptButton = cancel;
            CancelButton = cancel;
            ActiveControl = cancel;
        }

        private void AddField(Control parent, string caption, string value)
        {
            AddLabel(parent, caption, color: Colors.Muted).Margin = new Padding(0, 4, 0, 0);
            AddLabel(parent, value);
        }
    }
}
