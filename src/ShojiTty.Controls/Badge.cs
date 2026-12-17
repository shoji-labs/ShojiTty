using ShojiTty.Terminal;

namespace ShojiTty.Controls;

/// <summary>
/// A short text shown over the screen in a frame, centred on an area: a
/// number over each pane (tmux's display-panes), a count, a state. It does
/// not take the focus or the mouse; the host closes it. Digits can be drawn
/// large, in block glyphs five rows tall, to be read from across the room.
/// </summary>
public sealed class Badge : Element
{
    // A large digit: three cells wide, five rows tall, a blank column between two.
    private const int GlyphWidth = 3;
    private const int GlyphRows = 5;
    private const int GlyphGap = 1;

    // The frame, and a cell of room each side of the text inside it.
    private const int FrameCells = 2;
    private const int Padding = 1;

    private static readonly string[][] Digits =
    [
        ["███", "█ █", "█ █", "█ █", "███"],
        [" █ ", "██ ", " █ ", " █ ", "███"],
        ["███", "  █", "███", "█  ", "███"],
        ["███", "  █", "███", "  █", "███"],
        ["█ █", "█ █", "███", "  █", "  █"],
        ["███", "█  ", "███", "  █", "███"],
        ["███", "█  ", "███", "█ █", "███"],
        ["███", "  █", "  █", "  █", "  █"],
        ["███", "█ █", "███", "█ █", "███"],
        ["███", "█ █", "███", "  █", "███"],
    ];

    private Screen? _shownOn;

    /// <summary>A badge showing <paramref name="text"/>.</summary>
    public Badge(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Text = text;
        // Over the screen's content, under a menu opened over it.
        ZIndex = int.MaxValue - 1;
    }

    /// <summary>The text shown.</summary>
    public string Text { get; }

    /// <summary>Whether digits are drawn large; set only when <see cref="Text"/> is all digits, else it is shown as written.</summary>
    public bool IsLarge { get; init; }

    /// <summary>Its colours: the frame and the text.</summary>
    public Style Style { get; init; } = Style.Colors(Color.BrightWhite, Color.Blue);

    /// <summary>Whether it is on a screen.</summary>
    public bool IsOpen => _shownOn is not null;

    private bool DrawsLarge => IsLarge && Text.Length > 0 && Text.All(char.IsAsciiDigit);

    /// <summary>Rows and columns it takes, frame included.</summary>
    public (int Height, int Width) Measure()
    {
        var (rows, columns) = DrawsLarge
            ? (GlyphRows, (Text.Length * GlyphWidth) + ((Text.Length - 1) * GlyphGap))
            : (1, TextCells.Width(Text));
        return (rows + FrameCells, columns + FrameCells + (2 * Padding));
    }

    /// <summary>Shows it on <paramref name="screen"/>, centred on <paramref name="area"/> and kept on the screen.</summary>
    public void Show(Screen screen, Rect area)
    {
        ArgumentNullException.ThrowIfNull(screen);
        var (height, width) = Measure();
        var bounds = screen.Bounds;
        height = Math.Min(height, bounds.Height);
        width = Math.Min(width, bounds.Width);
        var top = Math.Clamp(area.Row + ((area.Height - height) / 2), 0, bounds.Height - height);
        var left = Math.Clamp(area.Column + ((area.Width - width) / 2), 0, bounds.Width - width);
        Bounds = new Rect(top, left, height, width);
        if (_shownOn is null)
        {
            _shownOn = screen;
            screen.Add(this);
        }
    }

    /// <summary>Takes it off the screen.</summary>
    public void Close()
    {
        if (_shownOn is { } screen)
        {
            _shownOn = null;
            screen.Remove(this);
        }
    }

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        var width = canvas.Width;
        var height = canvas.Height;
        canvas.Clear(Style);
        canvas.Write(0, 0, "┌" + new string('─', width - FrameCells) + "┐", Style);
        for (var row = 1; row < height - 1; row++)
        {
            canvas.Write(row, 0, "│", Style);
            canvas.Write(row, width - 1, "│", Style);
        }

        canvas.Write(height - 1, 0, "└" + new string('─', width - FrameCells) + "┘", Style);
        var column = 1 + Padding;
        if (!DrawsLarge)
        {
            canvas.Write(1, column, Text, Style);
            return;
        }

        foreach (var digit in Text)
        {
            var glyph = Digits[digit - '0'];
            for (var row = 0; row < GlyphRows && row + 1 < height - 1; row++)
            {
                canvas.Write(row + 1, column, glyph[row], Style);
            }

            column += GlyphWidth + GlyphGap;
        }
    }
}
