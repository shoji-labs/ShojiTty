namespace ShojiTty.Controls;

/// <summary>A width and a height in cells, as WinUI's <c>Size</c> (width first): what layout offers and wants.</summary>
/// <param name="Width">Columns.</param>
/// <param name="Height">Rows.</param>
public readonly record struct Size(int Width, int Height)
{
    /// <summary>Nothing.</summary>
    public static Size Empty { get; } = new(0, 0);
}
