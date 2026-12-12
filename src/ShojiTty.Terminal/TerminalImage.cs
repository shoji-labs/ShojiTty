namespace ShojiTty.Terminal;

/// <summary>
/// A picture in at most 256 colours, for the terminal to draw in a rectangle
/// of cells (CLAUDE.md, "Images in the viewer"): as a Sixel image where the
/// terminal draws them (<see cref="Canvas.Image"/>), else as half blocks, two
/// pixels a cell, in 24-bit colour.
/// </summary>
/// <remarks>
/// Made once and never changed, so the renderer can tell a new picture from
/// the one already on screen by reference, and encode it once.
/// </remarks>
public sealed class TerminalImage
{
    private readonly byte[] _pixels;
    private string? _sixel;

    /// <summary>A picture of <paramref name="width"/> by <paramref name="height"/> pixels, each an index into <paramref name="palette"/> (row by row).</summary>
    public TerminalImage(int width, int height, IReadOnlyList<Color> palette, byte[] pixels)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentNullException.ThrowIfNull(palette);
        ArgumentNullException.ThrowIfNull(pixels);
        ArgumentOutOfRangeException.ThrowIfZero(palette.Count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(palette.Count, 256);
        ArgumentOutOfRangeException.ThrowIfNotEqual(pixels.Length, width * height);
        if (palette.Any(c => c.Kind != ColorKind.Rgb))
        {
            throw new ArgumentException("The palette's colours are RGB.", nameof(palette));
        }

        if (pixels.Any(p => p >= palette.Count))
        {
            throw new ArgumentException("A pixel past the palette.", nameof(pixels));
        }

        Width = width;
        Height = height;
        Palette = palette;
        _pixels = pixels;
    }

    /// <summary>Pixels across.</summary>
    public int Width { get; }

    /// <summary>Pixels down.</summary>
    public int Height { get; }

    /// <summary>The colours, all RGB.</summary>
    public IReadOnlyList<Color> Palette { get; }

    /// <summary>The palette index of a pixel.</summary>
    public byte IndexAt(int x, int y) => _pixels[(y * Width) + x];

    /// <summary>The colour of a pixel.</summary>
    public Color At(int x, int y) => Palette[IndexAt(x, y)];

    /// <summary>The picture as a Sixel image, encoded the first time it is drawn.</summary>
    internal string Sixel => _sixel ??= VtSixel.Encode(this);
}
