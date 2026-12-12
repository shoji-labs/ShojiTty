using System.Text;

namespace ShojiTty.Terminal;

/// <summary>
/// The width of <b>plain text</b> in terminal cells, and truncation to a
/// number of cells. Wide characters (CJK, wide emoji) count two, combining
/// marks zero.
/// </summary>
/// <remarks>
/// Never use it on text that contains escape sequences (e.g. a prompt's
/// output): those are long in characters and short, or empty, on screen.
/// Such text is not measured at all; it is drawn as an overlay that the
/// renderer clips by restoring what lies beyond its area.
/// </remarks>
public static class TextCells
{
    /// <summary>Cells <paramref name="text"/> occupies.</summary>
    public static int Width(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var width = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            width += CellWidth.Of(rune);
        }

        return width;
    }

    /// <summary>Cells one character takes: 2 wide, 0 combining, 1 otherwise.</summary>
    public static int Width(Rune rune) => CellWidth.Of(rune);

    /// <summary>
    /// <paramref name="text"/> cut to at most <paramref name="cells"/> cells,
    /// ending with <paramref name="ellipsis"/> when it was cut. A wide
    /// character that would straddle the limit is dropped whole.
    /// </summary>
    public static string Truncate(string text, int cells, string ellipsis = "…")
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(ellipsis);
        if (cells <= 0)
        {
            return string.Empty;
        }

        if (Width(text) <= cells)
        {
            return text;
        }

        var room = cells - Width(ellipsis);
        if (room < 0)
        {
            return string.Empty;
        }

        var result = new StringBuilder();
        var used = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var width = CellWidth.Of(rune);
            if (used + width > room)
            {
                break;
            }

            result.Append(rune.ToString());
            used += width;
        }

        return result.Append(ellipsis).ToString();
    }
}
