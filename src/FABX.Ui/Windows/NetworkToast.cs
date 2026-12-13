namespace Fabx.Ui
{
    /// <summary>"‹programa› es nuevo y no está firmado. Lo he dejado sin internet." with its buttons (diseno 5.4). Does not block.</summary>
    public sealed class NetworkToast : ToastForm
    {
        public NetworkToast(NoticeView view, Texts texts, Theme? theme = null)
            : base(texts, theme, view.ProgramName, view.Text, view.Actions) { }
    }
}
