using System.Text;

namespace XYVR.UI.Terminal;

/// The text field at the bottom of the screen.
internal sealed class LineEditor
{
    private readonly StringBuilder _text = new();

    public int Cursor { get; private set; }
    public string Value => _text.ToString();
    public bool IsEmpty => _text.Length == 0;

    public void Clear() => Set("");

    public void MoveTo(int index) => Cursor = Math.Clamp(index, 0, _text.Length);

    public void Set(string value)
    {
        _text.Clear().Append(value);
        Cursor = _text.Length;
    }

    /// Returns true if the key was meant for the text field.
    public bool Handle(ConsoleKeyInfo key)
    {
        var control = (key.Modifiers & ConsoleModifiers.Control) != 0;
        switch (key.Key)
        {
            case ConsoleKey.Backspace when control:
            case ConsoleKey.W when control:
                var start = Cursor;
                while (start > 0 && _text[start - 1] == ' ') start--;
                while (start > 0 && _text[start - 1] != ' ') start--;
                _text.Remove(start, Cursor - start);
                Cursor = start;
                return true;
            case ConsoleKey.Backspace:
                var removed = Previous();
                _text.Remove(Cursor - removed, removed);
                Cursor -= removed;
                return true;
            case ConsoleKey.Delete:
                _text.Remove(Cursor, Next());
                return true;
            case ConsoleKey.LeftArrow:
                Cursor -= Previous();
                return true;
            case ConsoleKey.RightArrow:
                Cursor += Next();
                return true;
            case ConsoleKey.A when control:
            case ConsoleKey.Home when !IsEmpty:
                Cursor = 0;
                return true;
            case ConsoleKey.E when control:
            case ConsoleKey.End when !IsEmpty:
                Cursor = _text.Length;
                return true;
            case ConsoleKey.U when control:
                Clear();
                return true;
        }

        if (control || char.IsControl(key.KeyChar)) return false;

        _text.Insert(Cursor++, key.KeyChar);
        return true;
    }

    // Characters outside the BMP, such as emoji, are two chars long.
    private int Previous() => Cursor >= 2 && char.IsSurrogatePair(_text[Cursor - 2], _text[Cursor - 1]) ? 2 : Cursor > 0 ? 1 : 0;

    private int Next() => Cursor + 1 < _text.Length && char.IsSurrogatePair(_text[Cursor], _text[Cursor + 1]) ? 2 : Cursor < _text.Length ? 1 : 0;
}
