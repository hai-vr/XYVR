using System.Text;

namespace XYVR.UI.Terminal;

internal enum Color
{
    Default = 39,
    Red = 31,
    Green = 32,
    Yellow = 33,
    Blue = 94,
    Magenta = 95,
    Cyan = 36,
    Gray = 90,
    /// This one and the next are not basic colors: see Palette.Rgb.
    ChilloutVR = Palette.Rgb | 0xE43600,
    Orange = Palette.Rgb | 0xFF8C00
}

internal static class Palette
{
    /// Flags a Color value as holding a 24-bit color.
    public const int Rgb = 1 << 24;

    /// From #rrggbb.
    public static Color FromHex(string color) => (Color)(Rgb | Convert.ToInt32(color[1..], 16));

    private static readonly bool TrueColor = Environment.GetEnvironmentVariable("COLORTERM") is "truecolor" or "24bit";

    /// The parameters which select this color in an escape sequence.
    public static string Code(Color color)
    {
        var value = (int)color;
        if ((value & Rgb) == 0) return value.ToString();
        if (TrueColor) return $"38;2;{(value >> 16) & 255};{(value >> 8) & 255};{value & 255}";

        // Nearest entry of the 256 color palette, within its 6x6x6 cube.
        static int Level(int channel) => channel < 48 ? 0 : channel < 115 ? 1 : (channel - 35) / 40;
        return $"38;5;{16 + 36 * Level((value >> 16) & 255) + 6 * Level((value >> 8) & 255) + Level(value & 255)}";
    }
}

/// Dim pieces are secondary: they stay weaker than their neighbours, also on the selected row.
internal readonly record struct Span(string Text, Color Color = Color.Default, bool Bold = false, Action? Click = null, bool Dim = false, bool Mark = false, bool Underline = false, bool KeepColor = false);

/// One row of the screen, made of colored pieces.
internal sealed class Line
{
    public readonly List<Span> Spans = [];
    /// What a click anywhere on this row does, unless the piece under the pointer does something else.
    public Action? Click;

    /// The list entry shown on this row, if any.
    public string? EntryKey;

    public Line()
    {
    }

    public Line(string text, Color color = Color.Default, bool bold = false) => Add(text, color, bold);

    public Line Add(string text, Color color = Color.Default, bool bold = false, Action? click = null)
    {
        if (text.Length > 0) Spans.Add(new Span(text, color, bold, click));
        return this;
    }

    /// The piece which names a list entry: it shows that the entry is selected.
    public Line AddMark(string text, Color color = Color.Default, bool bold = false)
    {
        if (text.Length > 0) Spans.Add(new Span(text, color, bold, Mark: true));
        return this;
    }

    /// The same for the name of a person, whose color says something about them: it stays when selected.
    public Line AddNameMark(string text, Color color, bool bold = false)
    {
        if (text.Length > 0) Spans.Add(new Span(text, color, bold, Mark: true, KeepColor: true));
        return this;
    }

    public Line AddDim(string text)
    {
        if (text.Length > 0) Spans.Add(new Span(text, Color.Gray, Dim: true));
        return this;
    }

    public int Width => Spans.Sum(span => Text.Width(span.Text));

    public Action? ClickAt(int column)
    {
        var right = 0;
        foreach (var span in Spans)
        {
            right += Text.Width(span.Text);
            if (column < right) return span.Click ?? Click;
        }

        return Click;
    }

    /// The pieces of this row, each carrying what a click on it does. Used to join two rows side by side.
    public IEnumerable<Span> Spread() => Spans.Select(span => span with { Click = span.Click ?? Click });

    public void RemoveClicks()
    {
        Click = null;
        EntryKey = null;
        for (var i = 0; i < Spans.Count; i++) Spans[i] = Spans[i] with { Click = null };
    }

    /// A copy that is exactly the given number of columns wide.
    public Line Fit(int columns)
    {
        var result = new Line { Click = Click, EntryKey = EntryKey };
        var left = columns;
        foreach (var span in Spans)
        {
            if (left <= 0) break;

            var text = Text.Truncate(span.Text, left);
            result.Spans.Add(span with { Text = text });
            left -= Text.Width(text);
        }

        if (left > 0) result.Add(new string(' ', left));
        return result;
    }
}

/// Owns the terminal: switches to the alternate screen, and only rewrites the rows which have changed.
internal sealed class Screen : IDisposable
{
    private const string Esc = "\u001b[";

    private readonly Stream _out = Console.OpenStandardOutput();
    private readonly bool _useColor = string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR"));
    private string[] _previous = [];
    private int _previousWidth;
    private bool _active;

    // On Windows, .NET doesn't pass mouse reports on, so asking for them would only get in the way.
    private bool _mouse = !OperatingSystem.IsWindows();

    /// Whether clicks are reported to us. When off, the terminal selects text as usual.
    public bool Mouse
    {
        get => _mouse;
        set
        {
            _mouse = value && !OperatingSystem.IsWindows();
            if (_active) Write(MouseModes());
        }
    }

    // Either report button presses, in the format with no limit on coordinates, or else only make the wheel send arrow keys.
    private string MouseModes() => _mouse ? $"{Esc}?1007l{Esc}?1000h{Esc}?1006h" : $"{Esc}?1006l{Esc}?1000l{Esc}?1007h";

    public void Enter()
    {
        // Alternate screen and no line wrapping.
        Write($"{Esc}?1049h{Esc}?7l{MouseModes()}{Esc}2J");
        _active = true;
        Invalidate();
    }

    public void Invalidate() => _previous = [];

    public void Draw(IReadOnlyList<Line> rows, int width, (int row, int column)? cursor)
    {
        if (!_active) return;

        // Synchronized output, so that a half-drawn frame is never shown.
        var sb = new StringBuilder($"{Esc}?2026h{Esc}?25l");
        var full = _previous.Length != rows.Count || _previousWidth != width;
        if (full)
        {
            sb.Append($"{Esc}0m{Esc}2J");
            _previous = new string[rows.Count];
            _previousWidth = width;
        }

        for (var i = 0; i < rows.Count; i++)
        {
            var encoded = Encode(rows[i].Fit(width));
            if (!full && _previous[i] == encoded) continue;

            _previous[i] = encoded;
            sb.Append($"{Esc}{i + 1};1H").Append(encoded);
        }

        if (cursor is { } position) sb.Append($"{Esc}{position.row + 1};{position.column + 1}H{Esc}?25h");
        sb.Append($"{Esc}?2026l");
        Write(sb.ToString());
    }

    /// Asks the terminal to put text on the clipboard (OSC 52). This also works over SSH.
    public void CopyToClipboard(string text) => Write($"\u001b]52;c;{Convert.ToBase64String(Encoding.UTF8.GetBytes(text))}\u0007");

    private string Encode(Line line)
    {
        var sb = new StringBuilder();
        foreach (var span in line.Spans)
        {
            sb.Append(Esc).Append('0');
            if (span.Underline) sb.Append(";4");
            if (span.Bold) sb.Append(";1");
            // Gray is dim enough by itself. Elsewhere, such as in the selection color, the faint attribute does it.
            if (span.Dim && span.Color != Color.Gray) sb.Append(";2");
            if (_useColor && span.Color != Color.Default)
            {
                sb.Append(';').Append(Palette.Code(span.Color));
            }
            sb.Append('m').Append(span.Text);
        }

        return sb.Append(Esc).Append("0m").ToString();
    }

    private void Write(string s)
    {
        try
        {
            var bytes = Encoding.UTF8.GetBytes(s);
            _out.Write(bytes, 0, bytes.Length);
            _out.Flush();
        }
        catch (IOException)
        {
            // The terminal went away. We're about to quit anyway.
        }
    }

    public void Dispose()
    {
        if (!_active) return;

        _active = false;
        Write($"{Esc}0m{Esc}?1006l{Esc}?1000l{Esc}?1007l{Esc}?7h{Esc}?25h{Esc}?1049l");
    }
}
