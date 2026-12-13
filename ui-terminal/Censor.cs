using System.Text;

namespace XYVR.UI.Terminal;

/// The demonstration mode of the graphical version, for showing the screen to other people.
internal enum CensorMode
{
    Off,
    Everything,

    /// World names stay readable.
    People
}

/// Everything about people goes through here on its way to the screen.
internal sealed partial class Tui
{
    private const string Hidden = "████";

    public CensorMode Censor { get; set; }

    private bool Censored => Censor != CensorMode.Off;

    // What is typed while censored is hidden too, except for commands.
    private bool MaskInput => _prompt is { Secret: true } || (Censored && (_prompt != null || !_input.Value.StartsWith('/')));

    /// For names, identifiers, statuses and links: hidden completely.
    private string Name(string? text) => Censored ? Blocks(Text.Clean(text), false) : Text.Clean(text);

    /// For longer texts: the shape stays, so that it still wraps like text. Not cleaned yet, for Text.Wrap.
    private string Prose(string? text) => Censored ? Blocks(text ?? "", true) : text ?? "";

    private string World(string? text) => Censor == CensorMode.Everything ? Blocks(Text.Clean(text), true) : Text.Clean(text);

    /// Instance names can give away who is there: hidden whenever censored, unlike world names.
    private string Instance(string? text) => Censored ? Blocks(Text.Clean(text), true) : Text.Clean(text);

    private static string Blocks(string text, bool keepSpaces)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (keepSpaces && Rune.IsWhiteSpace(rune)) sb.Append(rune.Value == '\n' ? '\n' : ' ');
            else sb.Append('█', Text.Width(rune));
        }

        return sb.ToString();
    }

    private void ToggleCensor(CensorMode mode)
    {
        Censor = Censor == mode ? CensorMode.Off : mode;
        _message = ""; // It may name someone
        Notify(Censor switch
        {
            CensorMode.Everything => "Censored: people and worlds are hidden.",
            CensorMode.People => "Censored: people are hidden, world names are not.",
            _ => "Censoring is off."
        });
    }
}
