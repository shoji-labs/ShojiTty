namespace ShojiTty.Terminal.Tests;

/// <summary>The cursor model must match the terminal exactly, or scrolling breaks.</summary>
public class CursorTests
{
    private static Terminal Create(int width = 10, int height = 5) =>
        new(new MemoryTerminalOutput(), new TerminalSize(width, height));

    [Fact]
    public void Writing_advances_the_column()
    {
        using var terminal = Create();
        using var tx = terminal.BeginWrite();
        tx.MoveTo(1, 2);
        tx.Write("abc");
        Assert.Equal(new CellPosition(1, 5), tx.Cursor);
    }

    [Fact]
    public void The_last_column_leaves_a_pending_wrap_that_the_next_character_resolves()
    {
        using var terminal = Create(width: 10);
        using var tx = terminal.BeginWrite();
        tx.MoveTo(0, 8);
        tx.Write("ab");
        Assert.Equal(new CellPosition(0, 9), tx.Cursor); // stays in the last column
        tx.Write("c");
        Assert.Equal(new CellPosition(1, 1), tx.Cursor); // wrapped, then printed
    }

    [Fact]
    public void Moving_clears_a_pending_wrap()
    {
        using var terminal = Create(width: 10);
        using var tx = terminal.BeginWrite();
        tx.MoveTo(0, 9);
        tx.Write("x");
        tx.MoveTo(2, 0);
        tx.Write("y");
        Assert.Equal(new CellPosition(2, 1), tx.Cursor);
    }

    [Fact]
    public void Wide_characters_take_two_cells_and_wrap_whole()
    {
        using var terminal = Create(width: 10);
        using var tx = terminal.BeginWrite();
        tx.MoveTo(0, 0);
        tx.Write("日本");
        Assert.Equal(new CellPosition(0, 4), tx.Cursor);
        tx.MoveTo(0, 9);
        tx.Write("語"); // does not fit in the last cell: wraps first
        Assert.Equal(new CellPosition(1, 2), tx.Cursor);
    }

    [Fact]
    public void Combining_marks_take_no_cells()
    {
        using var terminal = Create();
        using var tx = terminal.BeginWrite();
        tx.Write("é"); // e + combining acute
        Assert.Equal(new CellPosition(0, 1), tx.Cursor);
    }

    [Fact]
    public void NewLine_on_the_region_bottom_scrolls_and_keeps_the_row()
    {
        using var terminal = Create(height: 10);
        using var region = terminal.SetScrollRegion(4, 8);
        using var tx = terminal.BeginWrite();
        tx.MoveTo(8, 3);
        tx.NewLine();
        Assert.Equal(new CellPosition(8, 0), tx.Cursor);
    }

    [Fact]
    public void NewLine_inside_the_region_moves_down()
    {
        using var terminal = Create(height: 10);
        using var region = terminal.SetScrollRegion(4, 8);
        using var tx = terminal.BeginWrite();
        tx.MoveTo(5, 3);
        tx.NewLine();
        Assert.Equal(new CellPosition(6, 0), tx.Cursor);
    }

    [Fact]
    public void Control_characters_are_not_text()
    {
        using var terminal = Create();
        using var tx = terminal.BeginWrite();
        Assert.Throws<ArgumentException>(() => tx.Write("a\nb"));
        Assert.Throws<ArgumentException>(() => tx.Write("\u001b[2J"));
    }

    [Fact]
    public void MoveTo_rejects_positions_outside_the_screen()
    {
        using var terminal = Create(width: 10, height: 5);
        using var tx = terminal.BeginWrite();
        Assert.Throws<ArgumentOutOfRangeException>(() => tx.MoveTo(5, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => tx.MoveTo(0, 10));
    }
}
