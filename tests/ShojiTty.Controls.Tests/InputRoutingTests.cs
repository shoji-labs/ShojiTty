using ShojiTty.Terminal;

namespace ShojiTty.Controls.Tests;

/// <summary>Hit testing, routed events (tunnel then bubble), capture and the wheel.</summary>
public class InputRoutingTests
{
    private static Screen NewScreen() => new(24, 80, new UiThread());

    private static MouseInput Press(int row, int column) => new(MouseAction.Press, MouseButton.Left, row, column);

    [Fact]
    public void Hit_test_finds_the_deepest_element_containing_the_cell()
    {
        var screen = NewScreen();
        var panel = screen.Add(new Element { Name = "panel", Bounds = new Rect(2, 2, 10, 20) });
        var button = panel.Add(new Element { Name = "button", Bounds = new Rect(1, 1, 1, 5) });

        Assert.Same(button, screen.HitTest(3, 4));
        Assert.Same(panel, screen.HitTest(10, 10));
        Assert.Same(screen, screen.HitTest(0, 0));
        Assert.Null(screen.HitTest(30, 0));
    }

    [Fact]
    public void Higher_z_index_wins_and_ties_go_to_the_later_child()
    {
        var screen = NewScreen();
        var low = screen.Add(new Element { Name = "low", Bounds = new Rect(0, 0, 5, 5), ZIndex = 1 });
        screen.Add(new Element { Name = "lower-later", Bounds = new Rect(0, 0, 5, 5), ZIndex = 0 });
        Assert.Same(low, screen.HitTest(1, 1));

        var tie = screen.Add(new Element { Name = "tie-later", Bounds = new Rect(0, 0, 5, 5), ZIndex = 1 });
        Assert.Same(tie, screen.HitTest(1, 1));
    }

    [Fact]
    public void Children_are_clipped_by_their_parent()
    {
        var screen = NewScreen();
        var panel = screen.Add(new Element { Name = "panel", Bounds = new Rect(0, 0, 5, 5) });
        panel.Add(new Element { Name = "overflow", Bounds = new Rect(0, 0, 5, 20) });

        // Outside the panel the overflowing child is not hit.
        Assert.Same(screen, screen.HitTest(1, 10));
    }

    [Fact]
    public void Hidden_elements_are_not_hit()
    {
        var screen = NewScreen();
        var panel = screen.Add(new Element { Bounds = new Rect(0, 0, 5, 5) });
        panel.IsVisible = false;
        Assert.Same(screen, screen.HitTest(1, 1));
    }

    [Fact]
    public void Keys_tunnel_from_the_root_then_bubble_from_the_focused_element()
    {
        var screen = NewScreen();
        var panel = screen.Add(new Element { Name = "panel", Bounds = new Rect(0, 0, 10, 10) });
        var tree = panel.Add(new Element { Name = "tree", Bounds = new Rect(0, 0, 5, 5), IsFocusable = true });
        screen.Focus.Focus(tree);

        var log = new List<string>();
        foreach (var e in new[] { screen, panel, tree })
        {
            e.PreviewKeyPressed += (s, _) => log.Add($"preview:{s}");
            e.KeyPressed += (s, _) => log.Add($"bubble:{s}");
        }

        Assert.False(screen.Dispatch(new KeyInput(KeyCode.Down)));
        Assert.Equal(
            ["preview:Screen", "preview:panel", "preview:tree", "bubble:tree", "bubble:panel", "bubble:Screen"],
            log);
    }

    [Fact]
    public void Handled_stops_the_route()
    {
        var screen = NewScreen();
        var tree = screen.Add(new Element { Name = "tree", Bounds = new Rect(0, 0, 5, 5), IsFocusable = true });
        screen.Focus.Focus(tree);
        var reachedTree = false;
        screen.PreviewKeyPressed += (_, e) => e.Handled = e.Key.Key == KeyCode.F1;
        tree.KeyPressed += (_, _) => reachedTree = true;

        Assert.True(screen.Dispatch(new KeyInput(KeyCode.F1)));
        Assert.False(reachedTree);

        Assert.False(screen.Dispatch(new KeyInput(KeyCode.Down)));
        Assert.True(reachedTree);
    }

    [Fact]
    public void Without_focus_keys_go_to_the_screen()
    {
        var screen = NewScreen();
        Element? target = null;
        screen.KeyPressed += (_, e) => target = e.Target;
        screen.Dispatch(new KeyInput(KeyCode.Enter));
        Assert.Same(screen, target);
    }

    [Fact]
    public void A_click_focuses_the_nearest_focusable_element_at_or_above_the_target()
    {
        var screen = NewScreen();
        var list = screen.Add(new Element { Name = "list", Bounds = new Rect(0, 0, 10, 20), IsFocusable = true });
        list.Add(new Element { Name = "row", Bounds = new Rect(2, 0, 1, 20) });

        screen.Dispatch(Press(2, 3));
        Assert.Same(list, screen.Focus.Focused);
    }

    [Fact]
    public void The_pressed_element_captures_the_mouse_until_release()
    {
        var screen = NewScreen();
        var scrollbar = screen.Add(new Element { Name = "bar", Bounds = new Rect(0, 79, 24, 1) });
        var moves = new List<Element>();
        scrollbar.Mouse += (_, e) => moves.Add(e.Target);

        screen.Dispatch(Press(5, 79));
        Assert.Same(scrollbar, screen.Dispatcher.Captured);

        // Dragging off the scrollbar still reaches it.
        screen.Dispatch(new MouseInput(MouseAction.Move, MouseButton.Left, 10, 40));
        screen.Dispatch(new MouseInput(MouseAction.Release, MouseButton.Left, 10, 40));
        Assert.Equal([scrollbar, scrollbar, scrollbar], moves);
        Assert.Null(screen.Dispatcher.Captured);
    }

    [Fact]
    public void The_wheel_goes_to_the_element_under_the_pointer_without_moving_focus()
    {
        var screen = NewScreen();
        var tree = screen.Add(new Element { Name = "tree", Bounds = new Rect(0, 0, 12, 80), IsFocusable = true });
        var files = screen.Add(new Element { Name = "files", Bounds = new Rect(12, 0, 12, 80), IsFocusable = true });
        screen.Focus.Focus(tree);
        int? delta = null;
        files.Wheel += (_, e) => delta = e.Delta;

        screen.Dispatch(new MouseInput(MouseAction.WheelDown, MouseButton.None, 15, 10));
        Assert.Equal(-1, delta);
        Assert.Same(tree, screen.Focus.Focused);
    }

    [Fact]
    public void Mouse_position_is_reported_relative_to_an_element()
    {
        var screen = NewScreen();
        var panel = screen.Add(new Element { Bounds = new Rect(3, 4, 10, 10) });
        var child = panel.Add(new Element { Bounds = new Rect(1, 2, 5, 5) });
        CellPosition? at = null;
        child.Mouse += (s, e) => at = e.PositionIn((Element)s!);

        screen.Dispatch(Press(5, 8));
        Assert.Equal(new CellPosition(1, 2), at);
    }

    [Fact]
    public void Removing_the_capturing_element_releases_capture()
    {
        var screen = NewScreen();
        var bar = screen.Add(new Element { Bounds = new Rect(0, 0, 5, 5) });
        screen.Dispatch(Press(1, 1));
        screen.Remove(bar);
        Assert.Null(screen.Dispatcher.Captured);
    }
}
