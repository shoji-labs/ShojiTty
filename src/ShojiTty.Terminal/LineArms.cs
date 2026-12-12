namespace ShojiTty.Terminal;

/// <summary>
/// The arms of a box-drawing line in a cell: which neighbours it reaches.
/// Lines drawn with <see cref="Canvas.HorizontalRule"/> and
/// <see cref="Canvas.VerticalRule"/> keep theirs, so that
/// <see cref="Surface.JoinRules"/> can turn the cell where two lines meet into
/// a junction (<c>├ ┤ ┬ ┴ ┼</c>), whichever element drew each line.
/// </summary>
[Flags]
public enum LineArms
{
    /// <summary>Not a line.</summary>
    None = 0,

    /// <summary>Reaches the cell above.</summary>
    Up = 1,

    /// <summary>Reaches the cell on the right.</summary>
    Right = 2,

    /// <summary>Reaches the cell below.</summary>
    Down = 4,

    /// <summary>Reaches the cell on the left.</summary>
    Left = 8,
}

internal static class LineGlyphs
{
    // Light box drawing, by arms (Up, Right, Down, Left as bits 0 to 3).
    private static readonly string[] Light =
    [
        " ", "│", "─", "└", "│", "│", "┌", "├",
        "─", "┘", "─", "┴", "┐", "┤", "┬", "┼",
    ];

    public static string For(LineArms arms) => Light[(int)arms & 15];

    public static LineArms Opposite(LineArms arm) => arm switch
    {
        LineArms.Up => LineArms.Down,
        LineArms.Down => LineArms.Up,
        LineArms.Left => LineArms.Right,
        _ => LineArms.Left,
    };
}
