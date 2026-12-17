using ShojiTty.Terminal;

namespace ShojiTty.Controls.Tests;

/// <summary>WinUI's Grid in cells: XAML lengths, cells that overlay, tracks that give their space away, draggable borders.</summary>
public class GridTests
{
    private const int Rows = 20, Columns = 60;
    private const int Border = 1;

    private static (Screen Screen, Grid Grid) NewGrid(Grid grid, int rows = Rows, int columns = Columns)
    {
        var screen = new Screen(rows, columns, new UiThread());
        grid.Bounds = new Rect(0, 0, rows, columns);
        screen.Add(grid);
        screen.UpdateLayout();
        return (screen, grid);
    }

    [Theory]
    [InlineData("*", 1, GridUnitType.Star)]
    [InlineData("2*", 2, GridUnitType.Star)]
    [InlineData(" 0.5* ", 0.5, GridUnitType.Star)]
    [InlineData("Auto", 1, GridUnitType.Auto)]
    [InlineData("auto", 1, GridUnitType.Auto)]
    [InlineData("22", 22, GridUnitType.Pixel)]
    public void Lengths_are_written_as_xaml_writes_them(string text, double value, GridUnitType unit)
    {
        Assert.Equal(new GridLength(value, unit), GridLength.Parse(text));
    }

    [Theory]
    [InlineData("wide")]
    [InlineData("-3")]
    [InlineData("x*")]
    public void A_length_xaml_would_not_take_is_refused(string text)
    {
        Assert.Throws<FormatException>(() => GridLength.Parse(text));
    }

    [Fact]
    public void Definitions_are_a_comma_separated_list()
    {
        const int infoColumns = 22;
        ColumnDefinitionCollection columns = $"*, Auto, {infoColumns}";

        Assert.Equal([GridLength.Star, GridLength.Auto, new GridLength(infoColumns)], columns.Select(c => c.Width));
    }

    [Fact]
    public void Fixed_columns_keep_their_cells_and_star_columns_share_the_rest_by_weight()
    {
        const int fixedColumns = 11;
        var grid = new Grid { ColumnDefinitions = $"*,2*,{fixedColumns}" };
        var (first, second, third) = (new Element(), new Element(), new Element());
        grid.Add(first, 0, 0);
        grid.Add(second, 0, 1);
        grid.Add(third, 0, 2);

        NewGrid(grid);

        var left = Columns - fixedColumns - (2 * Border);
        Assert.Equal(fixedColumns, third.Bounds.Width);
        Assert.Equal(left / 3, first.Bounds.Width);
        Assert.Equal(left - (left / 3), second.Bounds.Width);
        Assert.Equal(first.Bounds.Width + Border, second.Bounds.Column); // a border between each two
        Assert.Equal(Rows, first.Bounds.Height);
    }

    [Fact]
    public void An_auto_row_is_as_tall_as_its_child_wants()
    {
        const int wantedRows = 4;
        var grid = new Grid { RowDefinitions = "*,Auto" };
        var fill = grid.Add(new Element(), 0, 0);
        var footer = grid.Add(new Sized(wantedRows), 1, 0);

        NewGrid(grid);

        Assert.Equal(wantedRows, footer.Bounds.Height);
        Assert.Equal(Rows - wantedRows - Border, fill.Bounds.Height);
    }

    [Fact]
    public void A_track_with_nothing_visible_gives_its_space_away()
    {
        const int programColumns = 30;
        var grid = new Grid { ColumnDefinitions = $"*,{programColumns}" };
        var browser = grid.Add(new Element(), 0, 0);
        var console = grid.Add(new Element(), 0, 1);
        var (screen, _) = NewGrid(grid);
        Assert.Equal(Columns - programColumns - Border, browser.Bounds.Width);

        console.IsVisible = false; // minimised
        screen.UpdateLayout();

        Assert.Equal(Columns, browser.Bounds.Width);
        Assert.Equal(0, grid.ColumnSizes[1]);
    }

    [Fact]
    public void The_top_child_of_a_cell_covers_the_others_which_cannot_be_hit_or_focused()
    {
        var grid = new Grid();
        var browser = grid.Add(new Element { IsFocusable = true }, 0, 0);
        var viewer = grid.Add(new Element { IsFocusable = true }, 0, 0);
        var (screen, _) = NewGrid(grid);

        Assert.True(grid.IsCovered(browser));
        Assert.False(grid.IsCovered(viewer));
        Assert.Same(viewer, screen.Dispatcher.HitTest(0, 0));
        Assert.False(browser.IsEffectivelyVisible);
        screen.Focus.Focus(browser);
        Assert.Null(screen.Focus.Focused);

        grid.Remove(viewer); // the viewer closes: the browser is back at once, before any layout
        screen.Focus.Focus(browser);
        Assert.Same(browser, screen.Focus.Focused);
    }

    [Fact]
    public void A_child_uncovered_is_laid_out_anew_in_the_same_place()
    {
        var grid = new Grid();
        var console = grid.Add(new Element(), 0, 0);
        var viewer = grid.Add(new Element(), 0, 0);
        var (screen, _) = NewGrid(grid);
        var updates = 0;
        console.LayoutUpdated += (_, _) => updates++;

        grid.Remove(viewer);
        screen.UpdateLayout();

        Assert.Equal(1, updates); // its pane redraws what the viewer covered
    }

    [Fact]
    public void A_window_below_another_uses_its_title_bar_as_the_border()
    {
        const int programRows = 8;
        var grid = new Grid { RowDefinitions = $"*,{programRows}" };
        var browser = grid.Add(new Element(), 0, 0);
        var console = grid.Add(new Window(new Element(), "eXecute"), 1, 0);

        NewGrid(grid);

        Assert.Equal(Rows - programRows, browser.Bounds.Height); // no row spent on a line
        Assert.Equal(browser.Bounds.Height, console.Bounds.Row);
    }

    [Fact]
    public void Without_borders_the_tracks_touch_and_nothing_drags()
    {
        const int statusRows = 1;
        var grid = new Grid { RowDefinitions = $"*,{statusRows}", ShowBorders = false };
        var panes = grid.Add(new Element(), 0, 0);
        var status = grid.Add(new Element(), 1, 0);
        var (screen, _) = NewGrid(grid);
        var statusRow = Rows - statusRows;
        const int column = Columns / 2;

        Assert.Equal(statusRow, panes.Bounds.Height); // no row spent on a line
        Assert.Equal(statusRow, status.Bounds.Row);
        Assert.Equal(statusRows, status.Bounds.Height);

        screen.Dispatch(new MouseInput(MouseAction.Press, MouseButton.Left, statusRow, column));
        screen.Dispatch(new MouseInput(MouseAction.Move, MouseButton.Left, statusRow - 1, column));
        screen.Dispatch(new MouseInput(MouseAction.Release, MouseButton.Left, statusRow - 1, column));
        screen.UpdateLayout();

        Assert.Equal(statusRows, status.Bounds.Height);
        Assert.Equal(new GridLength(statusRows), grid.RowDefinitions[1].Height);
    }

    [Fact]
    public void Dragging_a_border_resizes_the_fixed_track_and_the_star_one_takes_the_rest()
    {
        const int infoColumns = 22, moved = 5;
        var grid = new Grid { ColumnDefinitions = $"*,{infoColumns}" };
        var directory = grid.Add(new Element(), 0, 0);
        var info = grid.Add(new Element(), 0, 1);
        var (screen, _) = NewGrid(grid);
        var border = directory.Bounds.Width;
        const int row = Rows / 2;

        screen.Dispatch(new MouseInput(MouseAction.Press, MouseButton.Left, row, border));
        screen.Dispatch(new MouseInput(MouseAction.Move, MouseButton.Left, row, border - moved));
        screen.Dispatch(new MouseInput(MouseAction.Release, MouseButton.Left, row, border - moved));
        screen.UpdateLayout();

        Assert.Equal(infoColumns + moved, info.Bounds.Width);
        Assert.Equal(new GridLength(infoColumns + moved), grid.ColumnDefinitions[1].Width);
        Assert.Equal(GridLength.Star, grid.ColumnDefinitions[0].Width);
    }

    [Fact]
    public void Changing_the_definitions_moves_the_cells_without_taking_children_out()
    {
        // The session's tiles: the programs below the browser on 16:9, beside it on 32:9.
        const int half = 10;
        var grid = new Grid { RowDefinitions = $"*,{half}" };
        var browser = grid.Add(new Element(), 0, 0);
        var console = grid.Add(new Element(), 1, 0);
        var (screen, _) = NewGrid(grid);
        Assert.Equal(0, console.Bounds.Column);

        grid.RowDefinitions = "*";
        grid.ColumnDefinitions = $"*,{half}";
        Grid.SetRow(console, 0);
        Grid.SetColumn(console, 1);
        screen.UpdateLayout();

        Assert.Same(grid, console.Parent);
        Assert.Equal(half, console.Bounds.Width);
        Assert.Equal(Rows, console.Bounds.Height);
        Assert.Equal(Columns - half - Border, browser.Bounds.Width);
    }

    [Fact]
    public void A_cell_past_the_last_track_is_the_last_one()
    {
        var grid = new Grid { ColumnDefinitions = "*" };
        var placed = grid.Add(new Element(), 0, 3);

        NewGrid(grid);

        Assert.Equal(Columns, placed.Bounds.Width);
    }

    private sealed class Sized(int rows) : Element
    {
        protected override Size MeasureOverride(Size availableSize) => new(availableSize.Width, rows);
    }
}
