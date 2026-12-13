using System.Windows.Forms;

namespace Fabx.Ui
{
    /// <summary>A short themed message with one "Entendido" button (the helper's errors and "ya no está pendiente"); it decides nothing.</summary>
    public sealed class MessageWindow : ThemedForm
    {
        public MessageWindow(string message, Texts texts, Theme? theme = null) : base(texts, theme)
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
            AddHeading(column, Caption, ShieldImage(20));
            AddLabel(column, message);
            var ok = MakeButton(T.Understood, primary: true);
            ok.Click += (_, _) => { Choose(Actions.Close); Close(); };
            column.Controls.Add(NewButtonRow(new[] { ok }));
            Controls.Add(column);

            AcceptButton = ok;
            CancelButton = ok;
            ActiveControl = ok;
        }
    }
}
