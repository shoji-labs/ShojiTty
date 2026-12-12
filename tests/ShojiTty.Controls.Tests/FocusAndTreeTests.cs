using ShojiTty.Terminal;

namespace ShojiTty.Controls.Tests;

/// <summary>Logical focus, the element tree and rendering.</summary>
public class FocusAndTreeTests
{
    private static Screen NewScreen() => new(24, 80, new UiThread());

    private static (Screen Screen, Element A, Element B, Element C) ThreeFocusable()
    {
        var screen = NewScreen();
        var a = screen.Add(new Element { Name = "a", Bounds = new Rect(0, 0, 5, 80), IsFocusable = true });
        var panel = screen.Add(new Element { Name = "panel", Bounds = new Rect(5, 0, 10, 80) });
        var b = panel.Add(new Element { Name = "b", Bounds = new Rect(0, 0, 5, 80), IsFocusable = true });
        var c = screen.Add(new Element { Name = "c", Bounds = new Rect(15, 0, 5, 80), IsFocusable = true });
        return (screen, a, b, c);
    }

    [Fact]
    public void Focus_order_is_document_order_and_wraps()
    {
        var (screen, a, b, c) = ThreeFocusable();
        Assert.Equal([a, b, c], screen.Focus.FocusOrder());

        screen.Focus.FocusNext();
        Assert.Same(a, screen.Focus.Focused);
        screen.Focus.FocusNext();
        screen.Focus.FocusNext();
        Assert.Same(c, screen.Focus.Focused);
        screen.Focus.FocusNext();
        Assert.Same(a, screen.Focus.Focused);
        screen.Focus.FocusPrevious();
        Assert.Same(c, screen.Focus.Focused);
    }

    [Fact]
    public void Focus_raises_lost_got_and_changed_in_that_order()
    {
        var (screen, a, b, _) = ThreeFocusable();
        screen.Focus.Focus(a);
        var log = new List<string>();
        a.LostFocus += (_, _) => log.Add("a lost");
        b.GotFocus += (_, _) => log.Add("b got");
        screen.Focus.FocusChanged += (_, e) => log.Add($"changed {e.Previous}->{e.Current}");

        screen.Focus.Focus(b);
        Assert.Equal(["a lost", "b got", "changed a->b"], log);
        Assert.True(b.IsFocused);
        Assert.True(b.Parent!.IsFocusWithin);
    }

    [Fact]
    public void Unfocusable_hidden_or_detached_elements_cannot_take_focus()
    {
        var (screen, a, b, _) = ThreeFocusable();
        screen.Focus.Focus(a);

        Assert.False(screen.Focus.Focus(b.Parent!));            // not focusable
        Assert.False(screen.Focus.Focus(new Element { IsFocusable = true })); // not on this screen
        b.Parent!.IsVisible = false;
        Assert.False(screen.Focus.Focus(b));                     // ancestor hidden
        Assert.Same(a, screen.Focus.Focused);
    }

    [Fact]
    public void Hiding_the_focused_subtree_moves_focus_to_the_next_element()
    {
        var (screen, _, b, c) = ThreeFocusable();
        screen.Focus.Focus(b);
        b.Parent!.IsVisible = false;
        Assert.Same(c, screen.Focus.Focused);
    }

    [Fact]
    public void Removing_the_focused_element_moves_focus_on_wrapping_to_earlier_elements()
    {
        var (screen, a, _, c) = ThreeFocusable();
        screen.Focus.Focus(c);
        screen.Remove(c);
        Assert.Same(a, screen.Focus.Focused);
        Assert.Null(c.Parent);
    }

    [Fact]
    public void Removing_the_last_focusable_element_clears_focus()
    {
        var screen = NewScreen();
        var only = screen.Add(new Element { Bounds = new Rect(0, 0, 1, 1), IsFocusable = true });
        screen.Focus.Focus(only);
        screen.Remove(only);
        Assert.Null(screen.Focus.Focused);
    }

    [Fact]
    public void An_element_has_one_parent_and_a_screen_is_always_the_root()
    {
        var screen = NewScreen();
        var child = screen.Add(new Element());
        Assert.Throws<InvalidOperationException>(() => screen.Add(child));
        Assert.Throws<InvalidOperationException>(() => screen.Add(new Screen(1, 1, screen.UiThread)));
    }

    [Fact]
    public void Render_draws_bottom_to_top_clipped_and_skips_hidden_elements()
    {
        var screen = NewScreen();
        screen.Add(new Label("low", 'L') { Bounds = new Rect(0, 0, 1, 10), ZIndex = 0 });
        screen.Add(new Label("top", 'T') { Bounds = new Rect(0, 2, 1, 3), ZIndex = 1 });
        var hidden = screen.Add(new Label("hid", 'H') { Bounds = new Rect(1, 0, 1, 10) });
        hidden.IsVisible = false;
        var panel = screen.Add(new Element { Bounds = new Rect(2, 0, 1, 4) });
        panel.Add(new Label("clip", 'C') { Bounds = new Rect(0, 0, 1, 10) });

        var surface = new Surface(3, 12);
        screen.Render(surface);

        Assert.Equal("LLTTTLLLLL  ", surface.RowText(0));
        Assert.Equal("            ", surface.RowText(1));
        Assert.Equal("CCCC        ", surface.RowText(2));
    }

    /// <summary>A trivial view: fills its bounds with one character.</summary>
    private sealed class Label(string name, char fill) : Element
    {
        public override void Render(Canvas canvas) => canvas.Fill(new Rect(0, 0, canvas.Height, canvas.Width), fill);

        public override string ToString() => name;
    }
}
