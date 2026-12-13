namespace ShojiTty.Terminal;

/// <summary>One cell of a <see cref="ScreenModel"/>: what it shows and how.</summary>
public readonly record struct ScreenCell
{
    internal ScreenCell(GridCell cell, string text)
    {
        Text = text;
        Width = cell.Width;
        var a = cell.Attributes;
        (Foreground, Background, UnderlineColor) = (a.Foreground, a.Background, a.UnderlineColor);
        (Bold, Dim, Italic, Underline, Blink) = (a.Bold, a.Dim, a.Italic, a.Underline, a.Blink);
        (Inverse, Hidden, Strikethrough, Overline) = (a.Inverse, a.Hidden, a.Strikethrough, a.Overline);
    }

    /// <summary>The grapheme shown (a character plus any combining marks); " " when blank, "" for the right half of a wide character.</summary>
    public string Text { get; }

    /// <summary>Cells the character takes: 1, 2 for the left half of a wide character, 0 for its right half.</summary>
    public int Width { get; }

    /// <summary>Foreground colour.</summary>
    public Color Foreground { get; }

    /// <summary>Background colour.</summary>
    public Color Background { get; }

    /// <summary>Underline colour.</summary>
    public Color UnderlineColor { get; }

    /// <summary>Bold (increased intensity).</summary>
    public bool Bold { get; }

    /// <summary>Dim (decreased intensity).</summary>
    public bool Dim { get; }

    /// <summary>Italic.</summary>
    public bool Italic { get; }

    /// <summary>Underline.</summary>
    public bool Underline { get; }

    /// <summary>Blink.</summary>
    public bool Blink { get; }

    /// <summary>Inverse (swap foreground and background).</summary>
    public bool Inverse { get; }

    /// <summary>Hidden (invisible) text.</summary>
    public bool Hidden { get; }

    /// <summary>Strikethrough.</summary>
    public bool Strikethrough { get; }

    /// <summary>Overline.</summary>
    public bool Overline { get; }
}
