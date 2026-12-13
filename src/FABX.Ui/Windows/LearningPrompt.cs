using System.Collections.Generic;

namespace Fabx.Ui
{
    /// <summary>The learning period is over: offers to turn freezing on (diseno 5.5). "Activar" and "Más tarde".</summary>
    public sealed class LearningPrompt : ToastForm
    {
        public LearningPrompt(Texts texts, Theme? theme = null)
            : base(texts, theme, texts.LearningTitle, texts.LearningText, new List<ViewAction>
            {
                new(Actions.Enable, texts.EnableFreezing, NeedsUac: false),
                new(Actions.Later, texts.Later, NeedsUac: false),
            }) { }
    }
}
