namespace ShojiTty.Terminal;

/// <summary>
/// Cells chosen with the mouse, as Windows Terminal chooses them: from where
/// the button went down (<see cref="Anchor"/>) to where it is
/// (<see cref="Focus"/>), either as lines (the first from the anchor to its
/// end, the rows between whole, the last up to the focus) or, when
/// <see cref="IsBlock"/>, as the rectangle the two cells are corners of.
/// </summary>
/// <param name="Anchor">Where the drag started.</param>
/// <param name="Focus">Where the pointer is.</param>
/// <param name="IsBlock">A rectangle (Ctrl or Alt held at the press) rather than lines.</param>
public sealed record TextSelection(CellPosition Anchor, CellPosition Focus, bool IsBlock)
{
    /// <summary>The first cell, in reading order (for a block: its top-left corner).</summary>
    public CellPosition Start => IsBlock
        ? new CellPosition(Math.Min(Anchor.Row, Focus.Row), Math.Min(Anchor.Column, Focus.Column))
        : Before(Anchor, Focus) ? Anchor : Focus;

    /// <summary>The last cell, in reading order (for a block: its bottom-right corner).</summary>
    public CellPosition End => IsBlock
        ? new CellPosition(Math.Max(Anchor.Row, Focus.Row), Math.Max(Anchor.Column, Focus.Column))
        : Before(Anchor, Focus) ? Focus : Anchor;

    /// <summary>The columns chosen on <paramref name="row"/> of a screen <paramref name="width"/> wide: from, and up to (not included); empty when none.</summary>
    public (int From, int To) ColumnsOn(int row, int width)
    {
        var (start, end) = (Start, End);
        if (row < start.Row || row > end.Row)
        {
            return (0, 0);
        }

        if (IsBlock)
        {
            return (start.Column, Math.Min(width, end.Column + 1));
        }

        var from = row == start.Row ? start.Column : 0;
        var to = row == end.Row ? Math.Min(width, end.Column + 1) : width;
        return (from, Math.Max(from, to));
    }

    /// <summary>Whether a cell is chosen.</summary>
    public bool Contains(int row, int column, int width)
    {
        var (from, to) = ColumnsOn(row, width);
        return column >= from && column < to;
    }

    private static bool Before(CellPosition a, CellPosition b) => a.Row < b.Row || (a.Row == b.Row && a.Column <= b.Column);
}
