using ShojiTty.Terminal;

namespace ShojiTty.Controls.Tests;

/// <summary>The context menu: placement, keyboard, mouse, closing and focus.</summary>
public class ContextMenuTests
{
    private readonly Screen _screen = new(20, 40, new UiThread());
    private readonly Element _owner;
    private readonly List<string> _chosen = [];

    public ContextMenuTests()
    {
        _owner = _screen.Add(new Element { Name = "owner", Bounds = new Rect(0, 0, 20, 40), IsFocusable = true });
        _screen.Focus.Focus(_owner);
    }

    private ContextMenu Open(int row = 2, int column = 3)
    {
        var menu = new ContextMenu(
        [
            new("Copy", () => _chosen.Add("copy")) { Key = 'c' },
            MenuItem.Separator,
            new("Disabled", () => _chosen.Add("disabled")) { IsEnabled = false },
            new("Delete", () => _chosen.Add("delete")) { Key = 'd' },
        ]);
        menu.Show(_screen, row, column);
        return menu;
    }

    private static KeyInput Key(KeyCode code) => new(code);

    [Fact]
    public void It_opens_where_asked_with_the_focus_and_draws_a_framed_list()
    {
        var menu = Open();
        var surface = new Surface(20, 40);
        _screen.Render(surface);

        Assert.Same(menu, _screen.Focus.Focused);
        Assert.Equal(new Rect(2, 3, 6, 14), menu.Bounds);
        Assert.Equal("┌────────────┐", surface.RowText(2)[3..17]);
        Assert.Equal("│ Copy     c │", surface.RowText(3)[3..17]);
        Assert.Equal("├────────────┤", surface.RowText(4)[3..17]);
        Assert.Equal("│ Delete   d │", surface.RowText(6)[3..17]);
        Assert.Equal(menu.Colors.Selected.Background, surface.StyleAt(3, 5).Background);
        Assert.Equal(menu.Colors.Disabled.Foreground, surface.StyleAt(5, 5).Foreground);
    }

    [Fact]
    public void Closing_returns_the_focus_to_what_had_it_or_to_where_the_app_moved_it()
    {
        var menu = Open();
        Assert.Same(_owner, menu.ReturnFocus);
        menu.Close();
        Assert.Same(_owner, _screen.Focus.Focused);

        var other = _screen.Add(new Element { Name = "other", Bounds = new Rect(0, 0, 1, 1), IsFocusable = true });
        menu = Open();
        menu.ReturnFocus = other; // the app chose another element while the menu held the focus
        menu.Close();
        Assert.Same(other, _screen.Focus.Focused);
    }

    [Fact]
    public void Near_the_edges_it_moves_up_and_left_to_fit()
    {
        var menu = Open(row: 18, column: 35);
        Assert.Equal(new Rect(13, 26, 6, 14), menu.Bounds);
    }

    [Fact]
    public void Down_skips_separators_and_disabled_items_and_Enter_chooses()
    {
        var menu = Open();
        _screen.Dispatch(Key(KeyCode.Down));
        Assert.Equal(3, menu.Selected);

        _screen.Dispatch(Key(KeyCode.Enter));

        Assert.Equal(["delete"], _chosen);
        Assert.False(menu.IsOpen);
        Assert.Same(_owner, _screen.Focus.Focused);       // focus goes back
    }

    [Fact]
    public void Esc_closes_without_choosing()
    {
        var menu = Open();
        _screen.Dispatch(Key(KeyCode.Escape));
        Assert.False(menu.IsOpen);
        Assert.Empty(_chosen);
        Assert.Same(_owner, _screen.Focus.Focused);
    }

    [Fact]
    public void An_items_key_chooses_it_and_other_letters_do_nothing()
    {
        var menu = Open();
        _screen.Dispatch(new KeyInput(KeyCode.Character, 'x'));
        Assert.True(menu.IsOpen);
        _screen.Dispatch(new KeyInput(KeyCode.Character, 'C'));
        Assert.Equal(["copy"], _chosen);
    }

    [Fact]
    public void A_click_chooses_and_a_click_elsewhere_closes()
    {
        Open();
        _screen.Dispatch(new MouseInput(MouseAction.Press, MouseButton.Left, 6, 6));
        _screen.Dispatch(new MouseInput(MouseAction.Release, MouseButton.Left, 6, 6));
        Assert.Equal(["delete"], _chosen);

        var menu = Open();
        _screen.Dispatch(new MouseInput(MouseAction.Press, MouseButton.Left, 15, 30));
        _screen.Dispatch(new MouseInput(MouseAction.Release, MouseButton.Left, 15, 30));
        Assert.False(menu.IsOpen);
        Assert.Equal(["delete"], _chosen);
    }

    [Fact]
    public void A_letter_without_an_item_of_its_own_selects_the_next_item_starting_with_it_and_tells()
    {
        const string first = "Reg:", second = "Remote", other = "Env:";
        var menu = new ContextMenu([new(other), new(first), new(second)]);
        menu.Show(_screen, 2, 3);
        var moves = 0;
        menu.SelectionChanged += (s, e) => moves++;

        _screen.Dispatch(new KeyInput(KeyCode.Character, 'r'));
        Assert.Equal(first, menu.Items[menu.Selected].Label);
        _screen.Dispatch(new KeyInput(KeyCode.Character, 'R'));
        Assert.Equal(second, menu.Items[menu.Selected].Label);
        _screen.Dispatch(new KeyInput(KeyCode.Character, 'r'));   // round again

        Assert.Equal(first, menu.Items[menu.Selected].Label);
        Assert.Equal(3, moves);
        Assert.Empty(_chosen); // selecting is not choosing
    }

    [Fact]
    public void An_entry_with_entries_of_its_own_expands_in_place_and_folds_again()
    {
        const string group = "Layouts", first = "Even", second = "Tiled", after = "Close";
        const int groupRow = 0, firstChild = 1, rowsFolded = 2, frameRows = 2;
        var menu = new ContextMenu(
        [
            new(group) { Children = [new(first, () => _chosen.Add(first)), new(second, () => _chosen.Add(second))] },
            new(after, () => _chosen.Add(after)),
        ]);
        menu.Show(_screen, 2, 3);
        var foldedHeight = menu.Bounds.Height;

        _screen.Dispatch(Key(KeyCode.Enter));            // choosing the group expands it

        Assert.True(menu.IsOpen);
        Assert.True(menu.IsExpanded(groupRow));
        Assert.Equal([group, first, second, after], menu.Items.Select(item => item.Label));
        Assert.Equal(foldedHeight + 2, menu.Bounds.Height);
        var surface = new Surface(20, 40);
        _screen.Render(surface);
        var labelColumn = menu.Bounds.Column + 2;
        var childIndent = 2;
        Assert.Equal(first, surface.RowText(menu.Bounds.Row + 1 + firstChild)[(labelColumn + childIndent)..(labelColumn + childIndent + first.Length)]);
        Assert.Contains("▾", surface.RowText(menu.Bounds.Row + 1 + groupRow));

        _screen.Dispatch(Key(KeyCode.Down));
        _screen.Dispatch(Key(KeyCode.Left));             // Left on an entry of the group folds the group

        Assert.False(menu.IsExpanded(groupRow));
        Assert.Equal(rowsFolded + frameRows, menu.Bounds.Height);
        Assert.Equal(groupRow, menu.Selected);
        _screen.Dispatch(Key(KeyCode.Right));
        _screen.Dispatch(Key(KeyCode.Down));
        _screen.Dispatch(Key(KeyCode.Enter));
        Assert.Equal([first], _chosen);
    }

    [Fact]
    public void Labels_that_mark_keys_show_the_key_in_its_colour_and_are_chosen_by_it()
    {
        const string marked = "&Create window", shown = "Create window", braced = "{Space} Next layout";
        var menu = new ContextMenu([new(marked, () => _chosen.Add(shown)), new(braced, () => _chosen.Add(braced))]) { LabelsMarkKeys = true };
        menu.Show(_screen, 2, 3);
        menu.Select(1);
        var surface = new Surface(20, 40);
        _screen.Render(surface);
        var labelRow = menu.Bounds.Row + 1;
        var labelColumn = menu.Bounds.Column + 2;

        Assert.Equal(shown, surface.RowText(labelRow)[labelColumn..(labelColumn + shown.Length)]);
        Assert.Equal(menu.Colors.Key.Foreground, surface.StyleAt(labelRow, labelColumn).Foreground);
        Assert.Equal(menu.Colors.Normal.Foreground, surface.StyleAt(labelRow, labelColumn + 1).Foreground);

        _screen.Dispatch(new KeyInput(KeyCode.Character, 'c'));
        Assert.Equal([shown], _chosen);
    }
}
