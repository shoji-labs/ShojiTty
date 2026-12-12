namespace ShojiTty.Terminal;

/// <summary>
/// A change to text attributes. Every attribute is independent and either set
/// or <see langword="null"/> ("inherit": leave it as it is).
/// </summary>
/// <remarks>
/// Pushing a style changes only the attributes it sets, and disposing the
/// scope restores exactly those, using targeted resets (e.g. SGR 39 for the
/// foreground), never a global reset that would also clear attributes set by
/// an outer scope.
/// </remarks>
public readonly record struct Style
{
    /// <summary>Foreground colour.</summary>
    public Color? Foreground { get; init; }

    /// <summary>Background colour.</summary>
    public Color? Background { get; init; }

    /// <summary>Underline colour.</summary>
    public Color? UnderlineColor { get; init; }

    /// <summary>Bold (increased intensity).</summary>
    public bool? Bold { get; init; }

    /// <summary>Dim (decreased intensity).</summary>
    public bool? Dim { get; init; }

    /// <summary>Italic.</summary>
    public bool? Italic { get; init; }

    /// <summary>Underline.</summary>
    public bool? Underline { get; init; }

    /// <summary>Blink.</summary>
    public bool? Blink { get; init; }

    /// <summary>Inverse (swap foreground and background).</summary>
    public bool? Inverse { get; init; }

    /// <summary>Hidden (invisible) text.</summary>
    public bool? Hidden { get; init; }

    /// <summary>Strikethrough.</summary>
    public bool? Strikethrough { get; init; }

    /// <summary>Overline.</summary>
    public bool? Overline { get; init; }

    /// <summary>A style that sets the foreground and, optionally, the background.</summary>
    public static Style Colors(Color foreground, Color? background = null) =>
        new() { Foreground = foreground, Background = background };

    /// <summary>The attributes that result from applying this style on top of <paramref name="current"/>.</summary>
    internal TextAttributes ApplyTo(TextAttributes current) => new()
    {
        Foreground = Foreground ?? current.Foreground,
        Background = Background ?? current.Background,
        UnderlineColor = UnderlineColor ?? current.UnderlineColor,
        Bold = Bold ?? current.Bold,
        Dim = Dim ?? current.Dim,
        Italic = Italic ?? current.Italic,
        Underline = Underline ?? current.Underline,
        Blink = Blink ?? current.Blink,
        Inverse = Inverse ?? current.Inverse,
        Hidden = Hidden ?? current.Hidden,
        Strikethrough = Strikethrough ?? current.Strikethrough,
        Overline = Overline ?? current.Overline,
    };
}

/// <summary>The concrete value of every text attribute, as the terminal currently has it.</summary>
internal readonly record struct TextAttributes
{
    public Color Foreground { get; init; }
    public Color Background { get; init; }
    public Color UnderlineColor { get; init; }
    public bool Bold { get; init; }
    public bool Dim { get; init; }
    public bool Italic { get; init; }
    public bool Underline { get; init; }
    public bool Blink { get; init; }
    public bool Inverse { get; init; }
    public bool Hidden { get; init; }
    public bool Strikethrough { get; init; }
    public bool Overline { get; init; }

    /// <summary>The terminal's power-on defaults: what SGR 0 produces.</summary>
    public static TextAttributes Defaults => default;
}
