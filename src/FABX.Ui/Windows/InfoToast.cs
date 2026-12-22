namespace Fabx.Ui
{
    /// <summary>A plain notice (grouped alerts, "FABX no está en marcha"), with at most one button.</summary>
    public sealed class InfoToast : ToastForm
    {
        public InfoToast(string title, string text, Texts texts, string? actionText = null, string actionId = Actions.Close, Theme? theme = null, bool isError = false)
            : base(texts, theme, title, text, actionText == null ? null : new ViewAction(actionId, actionText, NeedsUac: false), isError) { }
    }
}
