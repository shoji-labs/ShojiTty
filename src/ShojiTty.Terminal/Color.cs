namespace ShojiTty.Terminal;

/// <summary>How a <see cref="Color"/> is specified.</summary>
public enum ColorKind
{
    /// <summary>The terminal's default colour for that attribute.</summary>
    Default,

    /// <summary>One of the 16 basic colours, in ANSI order (0 black, 1 red ... 7 white, 8–15 bright).</summary>
    Basic,

    /// <summary>An entry of the 256-colour palette.</summary>
    Indexed,

    /// <summary>A 24-bit colour.</summary>
    Rgb,
}

/// <summary>A terminal colour: the default, a basic (16-colour) or 256-colour palette entry, or 24-bit RGB.</summary>
public readonly record struct Color
{
    private readonly byte _kind; // one byte, so that a cell of a screen is small and has no padding

    private Color(ColorKind kind, byte index, byte r, byte g, byte b)
    {
        _kind = (byte)kind;
        Index = index;
        R = r;
        G = g;
        B = b;
    }

    /// <summary>How this colour is specified.</summary>
    public ColorKind Kind => (ColorKind)_kind;

    /// <summary>The palette index for <see cref="ColorKind.Basic"/> (0–15) and <see cref="ColorKind.Indexed"/> (0–255).</summary>
    public byte Index { get; }

    /// <summary>Red component for <see cref="ColorKind.Rgb"/>.</summary>
    public byte R { get; }

    /// <summary>Green component for <see cref="ColorKind.Rgb"/>.</summary>
    public byte G { get; }

    /// <summary>Blue component for <see cref="ColorKind.Rgb"/>.</summary>
    public byte B { get; }

    /// <summary>The terminal's default colour.</summary>
    public static Color Default => default;

    /// <summary>A basic colour, 0–15 in ANSI order.</summary>
    public static Color Basic(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index, 15);
        return new Color(ColorKind.Basic, (byte)index, 0, 0, 0);
    }

    /// <summary>An entry of the 256-colour palette.</summary>
    public static Color Indexed(byte index) => new(ColorKind.Indexed, index, 0, 0, 0);

    /// <summary>A 24-bit colour.</summary>
    public static Color FromRgb(byte r, byte g, byte b) => new(ColorKind.Rgb, 0, r, g, b);

#pragma warning disable CS1591 // The names are the documentation.
    public static Color Black => Basic(0);
    public static Color Red => Basic(1);
    public static Color Green => Basic(2);
    public static Color Yellow => Basic(3);
    public static Color Blue => Basic(4);
    public static Color Magenta => Basic(5);
    public static Color Cyan => Basic(6);
    public static Color White => Basic(7);
    public static Color BrightBlack => Basic(8);
    public static Color BrightRed => Basic(9);
    public static Color BrightGreen => Basic(10);
    public static Color BrightYellow => Basic(11);
    public static Color BrightBlue => Basic(12);
    public static Color BrightMagenta => Basic(13);
    public static Color BrightCyan => Basic(14);
    public static Color BrightWhite => Basic(15);
#pragma warning restore CS1591

    /// <inheritdoc/>
    public override string ToString() => Kind switch
    {
        ColorKind.Default => "Default",
        ColorKind.Basic => $"Basic({Index})",
        ColorKind.Indexed => $"Indexed({Index})",
        _ => $"Rgb({R},{G},{B})",
    };
}
