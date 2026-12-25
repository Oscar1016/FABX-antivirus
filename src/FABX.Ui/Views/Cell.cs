namespace Fabx.Ui
{
    /// <summary>How a text stands out: red is only for what FABX froze or what may do harm.</summary>
    public enum Tone { Normal, Strong, Muted, Danger }

    /// <summary>One cell of a table.</summary>
    public sealed record Cell(string Text, Tone Tone = Tone.Normal);
}
