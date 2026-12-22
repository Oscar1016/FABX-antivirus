using System.Windows.Forms;

namespace Fabx.Ui
{
    /// <summary>A short themed message with one "Entendido" button (the helper's errors and "ya no está pendiente"); it decides nothing.</summary>
    public sealed class MessageWindow : ThemedForm
    {
        public MessageWindow(string message, Texts texts, Theme? theme = null) : base(texts, theme)
        {
            Text = Caption + " — " + T.MessageTitle;
            AccessibleDescription = message;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            TopMost = true;
            StartPosition = FormStartPosition.CenterScreen;
            var column = NewColumn();
            AddHeading(column, Caption, MakeLogo(20));
            AddLabel(column, message);
            var ok = MakeButton(T.Understood, primary: true);
            ok.Click += (_, _) => { Choose(Actions.Close); Close(); };
            column.Controls.Add(NewButtonRow(new[] { ok }));
            Controls.Add(column);
            EndBuild(column);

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
