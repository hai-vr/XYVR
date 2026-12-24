using System.Globalization;
using System.Text;

namespace XYVR.UI.Terminal;

/// Measuring and cleaning text before it goes to the terminal.
internal static class Text
{
    // Names, bios and notes come from other people. Never let them send control sequences to the terminal.
    public static string Clean(string? input)
    {
        if (string.IsNullOrEmpty(input)) return "";

        input = ComposeHangul(input);
        var sb = new StringBuilder(input.Length);
        foreach (var rune in input.EnumerateRunes())
        {
            var v = rune.Value;
            if (v is '\n' or '\r' or '\t' or 0x2028 or 0x2029) sb.Append(' ');
            else if (Rune.IsControl(rune)) continue;
            // Invisible fillers, used to pad names. Terminals disagree on how wide they are, which would shift the rest
            // of the line, so they become ordinary spaces of their nominal width.
            else if (v is 0x115F or 0x3164) sb.Append("  ");
            else if (v == 0xFFA0) sb.Append(' ');
            // A Hangul vowel or final consonant which isn't part of a syllable, often used in emoticons. Terminals disagree
            // on their width too, so they are shown as the same letter standing alone.
            else if (v is >= 0x1161 and <= 0x1175) sb.Append((char)(0x314F + v - 0x1161));
            else if (v is >= 0x11A8 and <= 0x11C2) sb.Append(FinalConsonants[v - 0x11A8]);
            // The other ones without a width: the Hangul vowel filler and archaic letters, and the soft hyphen which some
            // terminals do show.
            else if (v is >= 0x1160 and <= 0x11FF or >= 0xD7B0 and <= 0xD7FF or 0x00AD) continue;
            // Bidirectional overrides would reorder the rest of the line. Joiners and variation selectors are
            // dropped because terminals disagree on how wide the combined result is.
            else if (v is >= 0x202A and <= 0x202E or >= 0x2066 and <= 0x2069 or 0x200D or 0xFE0F) continue;
            else sb.Append(rune.ToString());
        }

        return sb.ToString();
    }

    private const string FinalConsonants = "ㄱㄲㄳㄴㄵㄶㄷㄹㄺㄻㄼㄽㄾㄿㅀㅁㅂㅄㅅㅆㅇㅈㅊㅋㅌㅍㅎ";

    /// Syllables which are spelled letter by letter become single characters, whose width everyone agrees on.
    private static string ComposeHangul(string input)
    {
        if (!input.Any(c => c is >= 'ᄀ' and <= 'ᇿ')) return input;

        try
        {
            return input.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            return input; // Invalid surrogate pairs
        }
    }

    public static int Width(string text)
    {
        var total = 0;
        foreach (var rune in text.EnumerateRunes()) total += Width(rune);
        return total;
    }

    public static int Width(Rune rune)
    {
        var v = rune.Value;
        if (v < 0x300) return 1;

        var category = Rune.GetUnicodeCategory(rune);
        if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format) return 0;

        return IsWide(v) ? 2 : 1;
    }

    private static bool IsWide(int v) => v is
        >= 0x1100 and <= 0x115F or >= 0x2E80 and <= 0x303E or >= 0x3041 and <= 0x33FF or >= 0x3400 and <= 0x4DBF or
        >= 0x4E00 and <= 0x9FFF or >= 0xA000 and <= 0xA4CF or >= 0xAC00 and <= 0xD7A3 or >= 0xF900 and <= 0xFAFF or
        >= 0xFE10 and <= 0xFE19 or >= 0xFE30 and <= 0xFE6F or >= 0xFF00 and <= 0xFF60 or >= 0xFFE0 and <= 0xFFE6 or
        >= 0x1F300 and <= 0x1F64F or >= 0x1F680 and <= 0x1F6FF or >= 0x1F900 and <= 0x1F9FF or >= 0x1FA70 and <= 0x1FAFF or
        >= 0x1F7E0 and <= 0x1F7EB or >= 0x1F1E6 and <= 0x1F1FF or >= 0x20000 and <= 0x3FFFD or
        0x231A or 0x231B or >= 0x23E9 and <= 0x23EC or 0x23F0 or 0x23F3 or 0x25FD or 0x25FE or 0x2614 or 0x2615 or
        >= 0x2648 and <= 0x2653 or 0x267F or 0x2693 or 0x26A1 or 0x26AA or 0x26AB or 0x26BD or 0x26BE or 0x26C4 or 0x26C5 or
        0x26CE or 0x26D4 or 0x26EA or 0x26F2 or 0x26F3 or 0x26F5 or 0x26FA or 0x26FD or 0x2705 or 0x270A or 0x270B or 0x2728 or
        0x274C or 0x274E or >= 0x2753 and <= 0x2755 or 0x2757 or >= 0x2795 and <= 0x2797 or 0x27B0 or 0x27BF or
        0x2B1B or 0x2B1C or 0x2B50 or 0x2B55 or 0x1F004 or 0x1F0CF or 0x1F18E or >= 0x1F191 and <= 0x1F19A;

    /// Cuts the text so that it fits in the given number of columns.
    public static string Bytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var unit = 0;
        double value = bytes;
        for (; value >= 999.5 && unit < units.Length - 1; unit++) value /= 1000;
        return value.ToString(unit > 0 && value < 9.95 ? "0.0" : "0", System.Globalization.CultureInfo.InvariantCulture) + " " + units[unit];
    }

    public static string Truncate(string text, int columns)
    {
        if (columns <= 0) return "";
        if (Width(text) <= columns) return text;

        var sb = new StringBuilder();
        var used = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var w = Width(rune);
            if (used + w > columns - 1) break;
            sb.Append(rune.ToString());
            used += w;
        }

        return sb.Append('…').ToString();
    }

    public static IEnumerable<string> Wrap(string? text, int columns)
    {
        columns = Math.Max(2, columns);
        foreach (var paragraph in (text ?? "").Replace("\r", "").Split('\n'))
        {
            var line = new StringBuilder();
            var used = 0;
            foreach (var word in Clean(paragraph).Split(' '))
            {
                var width = Width(word);
                if (used > 0 && used + 1 + width > columns)
                {
                    yield return line.ToString();
                    line.Clear();
                    used = 0;
                }

                if (used > 0)
                {
                    line.Append(' ');
                    used++;
                }

                // Words longer than a line (links, languages without spaces) are broken anywhere.
                foreach (var rune in word.EnumerateRunes())
                {
                    var w = Width(rune);
                    if (used + w > columns)
                    {
                        yield return line.ToString();
                        line.Clear();
                        used = 0;
                    }

                    line.Append(rune.ToString());
                    used += w;
                }
            }

            yield return line.ToString();
        }
    }
}
