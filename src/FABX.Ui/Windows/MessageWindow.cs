using System.Drawing;
using System.Windows.Forms;

namespace Fabx.Ui
{
    /// <summary>A short themed message with one "Entendido" button (the helper's errors and "ya no está pendiente"); it decides nothing.</summary>
    public sealed class MessageWindow : ThemedForm
    {
        protected override int ContentWidth => 400;

        public MessageWindow(string message, Texts texts, Theme? theme = null) : base(texts, theme)
        {
            Text = Caption + " — " + T.MessageTitle;
            AccessibleDescription = message;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            TopMost = true;
            StartPosition = FormStartPosition.CenterScreen;
            var column = NewColumn(new Padding(22, 20, 22, 20));
            column.MinimumSize = new Size(340, 0);   // a short message is not a tiny window
            column.Controls.Add(NewText(message, width: ContentWidth));
            var ok = MakeButton(T.Understood, primary: true);
            ok.Click += (_, _) => { Choose(Actions.Close); Close(); };
            BuildDialog(column, line: null, left: null, ok);

            AcceptButton = ok;
            CancelButton = ok;
            ActiveControl = ok;
        }

        protected override void OnShown(System.EventArgs e)
        {
            base.OnShown(e);
            Announce(AccessibleEvents.SystemAlert);
        }
    }
}
