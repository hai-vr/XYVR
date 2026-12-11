namespace XYVR.UI.Terminal;

internal readonly record struct Mouse(int Button, int X, int Y, bool Pressed);

/// .NET's key reader doesn't know about mouse reports: they arrive as ordinary keys, one per character.
/// This picks the reports (SGR format: ESC [ &lt; button ; column ; row M) out of the stream of keys.
internal sealed class MouseDecoder(Action<ConsoleKeyInfo> onKey, Action<Mouse> onMouse)
{
    private readonly List<ConsoleKeyInfo> _pending = [];
    private DateTime _lastReceived;

    public void Feed(ConsoleKeyInfo key)
    {
        var c = key.KeyChar;
        var belongs = _pending.Count switch
        {
            0 => c == '\u001b',
            1 => c == '[',
            2 => c == '<',
            < 24 => char.IsAsciiDigit(c) || c is ';' or 'M' or 'm',
            _ => false
        };

        if (!belongs)
        {
            // It was not a mouse report after all: hand the keys over as they were.
            if (_pending.Count == 0) onKey(key);
            else
            {
                Flush();
                Feed(key);
            }

            return;
        }

        _pending.Add(key);
        _lastReceived = DateTime.UtcNow;
        if (_pending.Count <= 3 || c is not ('M' or 'm')) return;

        var parts = string.Concat(_pending.Skip(3).SkipLast(1).Select(k => k.KeyChar)).Split(';');
        _pending.Clear();
        if (parts.Length == 3 && int.TryParse(parts[0], out var button) && int.TryParse(parts[1], out var column) && int.TryParse(parts[2], out var row))
        {
            onMouse(new Mouse(button, column - 1, row - 1, c == 'M'));
        }
    }

    /// A lone Escape key looks like the start of a report. Returns true if keys were handed over.
    public bool FlushIfStale()
    {
        if (_pending.Count == 0 || DateTime.UtcNow - _lastReceived < TimeSpan.FromMilliseconds(50)) return false;

        Flush();
        return true;
    }

    private void Flush()
    {
        var keys = _pending.ToArray();
        _pending.Clear();
        foreach (var key in keys) onKey(key);
    }
}
