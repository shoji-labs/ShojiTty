using ShojiTty.Terminal;

namespace ShojiTty.Controls.Tests;

/// <summary>Arrow keys, Tab, Enter, Esc (Back) and gamepad intents.</summary>
public class NavigationTests
{
    /// <summary>
    /// A ZTW-like layout:
    /// <code>
    ///  tree (0,0 12x50)    | stats (0,50 12x30)
    ///  files (12,0 10x80)
    ///  prompt (22,0 2x80)
    /// </code>
    /// </summary>
    private static (Screen Screen, Element Tree, Element Stats, Element Files, Element Prompt) Layout()
    {
        var screen = new Screen(24, 80, new UiThread());
        var tree = screen.Add(new Element { Name = "tree", Bounds = new Rect(0, 0, 12, 50), IsFocusable = true });
        var stats = screen.Add(new Element { Name = "stats", Bounds = new Rect(0, 50, 12, 30), IsFocusable = true });
        var files = screen.Add(new Element { Name = "files", Bounds = new Rect(12, 0, 10, 80), IsFocusable = true });
        var prompt = screen.Add(new Element { Name = "prompt", Bounds = new Rect(22, 0, 2, 80), IsFocusable = true });
        return (screen, tree, stats, files, prompt);
    }

    private static KeyInput Key(KeyCode code, KeyModifiers mods = KeyModifiers.None) => new(code, '\0', mods);

    [Fact]
    public void Unhandled_arrows_move_focus_geometrically()
    {
        var (screen, tree, stats, files, prompt) = Layout();
        screen.Focus.Focus(tree);

        screen.Dispatch(Key(KeyCode.Right));
        Assert.Same(stats, screen.Focus.Focused);
        screen.Dispatch(Key(KeyCode.Down));
        Assert.Same(files, screen.Focus.Focused);
        screen.Dispatch(Key(KeyCode.Down));
        Assert.Same(prompt, screen.Focus.Focused);
        screen.Dispatch(Key(KeyCode.Up));
        Assert.Same(files, screen.Focus.Focused);
        screen.Dispatch(Key(KeyCode.Up));
        Assert.Same(tree, screen.Focus.Focused);          // in line, and first in document order
        screen.Dispatch(Key(KeyCode.Left));
        Assert.Same(tree, screen.Focus.Focused);          // nothing to the left: stays
    }

    [Fact]
    public void Elements_in_line_win_over_nearer_ones_off_to_the_side()
    {
        var screen = new Screen(40, 80, new UiThread());
        var from = screen.Add(new Element { Bounds = new Rect(0, 0, 2, 10), IsFocusable = true });
        screen.Add(new Element { Name = "near-but-aside", Bounds = new Rect(3, 40, 2, 10), IsFocusable = true });
        var below = screen.Add(new Element { Name = "far-below", Bounds = new Rect(20, 5, 2, 10), IsFocusable = true });
        screen.Focus.Focus(from);

        Assert.True(screen.Focus.MoveFocus(NavigationAction.Down));
        Assert.Same(below, screen.Focus.Focused);
    }

    [Fact]
    public void Elements_sharing_a_border_row_are_still_neighbours()
    {
        var screen = new Screen(24, 80, new UiThread());
        var top = screen.Add(new Element { Bounds = new Rect(0, 0, 13, 80), IsFocusable = true });
        var bottom = screen.Add(new Element { Bounds = new Rect(12, 0, 12, 80), IsFocusable = true }); // overlaps row 12
        screen.Focus.Focus(top);
        Assert.True(screen.Focus.MoveFocus(NavigationAction.Down));
        Assert.Same(bottom, screen.Focus.Focused);
    }

    [Fact]
    public void A_list_that_handles_arrows_keeps_focus_until_its_edge()
    {
        var (screen, tree, _, files, _) = Layout();
        screen.Focus.Focus(tree);
        var cursor = 0;
        const int last = 2;
        tree.Navigate += (_, e) =>
        {
            if (e.Action == NavigationAction.Down && cursor < last)
            {
                cursor++;
                e.Handled = true;
            }
        };

        screen.Dispatch(Key(KeyCode.Down));
        screen.Dispatch(Key(KeyCode.Down));
        Assert.Same(tree, screen.Focus.Focused);
        Assert.Equal(2, cursor);

        screen.Dispatch(Key(KeyCode.Down));               // at the edge: unhandled, focus moves on
        Assert.Same(files, screen.Focus.Focused);
    }

    [Fact]
    public void A_handled_key_never_becomes_navigation()
    {
        var (screen, tree, _, _, _) = Layout();
        screen.Focus.Focus(tree);
        var navigated = false;
        tree.KeyPressed += (_, e) => e.Handled = e.Key.Key == KeyCode.Down;
        tree.Navigate += (_, _) => navigated = true;

        screen.Dispatch(Key(KeyCode.Down));
        Assert.False(navigated);
        Assert.Same(tree, screen.Focus.Focused);
    }

    [Fact]
    public void Modified_arrows_are_not_navigation()
    {
        var (screen, tree, _, _, _) = Layout();
        screen.Focus.Focus(tree);
        Assert.False(screen.Dispatch(Key(KeyCode.Right, KeyModifiers.Control)));
        Assert.Same(tree, screen.Focus.Focused);
    }

    [Fact]
    public void Explicit_neighbours_override_the_geometry()
    {
        var (screen, tree, _, _, prompt) = Layout();
        tree.Navigation.Down = prompt;
        screen.Focus.Focus(tree);
        screen.Dispatch(Key(KeyCode.Down));
        Assert.Same(prompt, screen.Focus.Focused);
    }

    [Fact]
    public void An_explicit_neighbour_that_cannot_take_focus_blocks_that_direction()
    {
        var (screen, tree, _, files, _) = Layout();
        tree.Navigation.Down = files;
        files.IsVisible = false;
        screen.Focus.Focus(tree);
        Assert.False(screen.Focus.MoveFocus(NavigationAction.Down));
        Assert.Same(tree, screen.Focus.Focused);
    }

    [Fact]
    public void Tab_and_shift_tab_follow_focus_order()
    {
        var (screen, tree, stats, _, prompt) = Layout();
        screen.Focus.Focus(tree);
        screen.Dispatch(Key(KeyCode.Tab));
        Assert.Same(stats, screen.Focus.Focused);
        screen.Dispatch(Key(KeyCode.Tab, KeyModifiers.Shift));
        screen.Dispatch(Key(KeyCode.Tab, KeyModifiers.Shift));
        Assert.Same(prompt, screen.Focus.Focused);
    }

    [Theory]
    [InlineData(KeyCode.Escape, NavigationAction.Back)]
    [InlineData(KeyCode.Enter, NavigationAction.Accept)]
    public void Esc_is_back_and_enter_is_accept_with_no_default_action(KeyCode key, NavigationAction expected)
    {
        var (screen, tree, _, _, _) = Layout();
        screen.Focus.Focus(tree);
        NavigationAction? seen = null;
        screen.Navigate += (_, e) => seen = e.Action;  // bubbles to the root

        Assert.False(screen.Dispatch(Key(key)));
        Assert.Equal(expected, seen);
        Assert.Same(tree, screen.Focus.Focused);
    }

    [Fact]
    public void A_dialog_handles_back_in_preview()
    {
        var (screen, tree, _, _, _) = Layout();
        screen.Focus.Focus(tree);
        var closed = false;
        screen.PreviewNavigate += (_, e) =>
        {
            if (e.Action == NavigationAction.Back)
            {
                closed = e.Handled = true;
            }
        };

        Assert.True(screen.Dispatch(Key(KeyCode.Escape)));
        Assert.True(closed);
    }

    [Fact]
    public void Gamepad_intents_navigate_exactly_like_keys()
    {
        var (screen, tree, stats, files, _) = Layout();
        screen.Focus.Focus(tree);
        InputEvent? origin = null;
        tree.Navigate += (_, e) => origin = e.Origin;

        screen.Dispatch(new NavigationInput(NavigationAction.Right));
        Assert.IsType<NavigationInput>(origin);
        Assert.Same(stats, screen.Focus.Focused);
        screen.Dispatch(new NavigationInput(NavigationAction.Down));
        Assert.Same(files, screen.Focus.Focused);
        screen.Dispatch(new NavigationInput(NavigationAction.Previous));
        Assert.Same(stats, screen.Focus.Focused);
    }

    [Fact]
    public void With_nothing_focused_navigation_focuses_the_first_element()
    {
        var (screen, tree, _, _, _) = Layout();
        screen.Dispatch(Key(KeyCode.Down));
        Assert.Same(tree, screen.Focus.Focused);
    }

    [Fact]
    public void Hidden_elements_are_skipped()
    {
        var (screen, tree, _, files, prompt) = Layout();
        files.IsVisible = false;
        screen.Focus.Focus(tree);
        screen.Dispatch(Key(KeyCode.Down));
        Assert.Same(prompt, screen.Focus.Focused);
    }
}
