using ShojiTty.Terminal;

namespace ShojiTty.Controls.Tests;

/// <summary>Left, right and double clicks, and the wheel.</summary>
public class ClickAndWheelTests
{
    private readonly FakeClock _clock = new();

    private Screen NewScreen() => new(24, 80, new UiThread(), _clock);

    private static MouseInput Down(MouseButton button, int row, int column) => new(MouseAction.Press, button, row, column);

    private static MouseInput Up(MouseButton button, int row, int column) => new(MouseAction.Release, button, row, column);

    private static void ClickAt(Screen screen, MouseButton button, int row, int column)
    {
        screen.Dispatch(Down(button, row, column));
        screen.Dispatch(Up(button, row, column));
    }

    [Theory]
    [InlineData(MouseButton.Left)]
    [InlineData(MouseButton.Right)]
    [InlineData(MouseButton.Middle)]
    public void A_press_and_release_on_the_same_element_is_a_click_with_its_button(MouseButton button)
    {
        var screen = NewScreen();
        var list = screen.Add(new Element { Name = "list", Bounds = new Rect(0, 0, 10, 20) });
        var row = list.Add(new Element { Name = "row", Bounds = new Rect(3, 0, 1, 20) });
        var clicks = new List<ClickEventArgs>();
        list.Click += (_, e) => clicks.Add(e);

        ClickAt(screen, button, 3, 5);

        var click = Assert.Single(clicks);
        Assert.Equal(button, click.Button);
        Assert.Equal(1, click.ClickCount);
        Assert.Same(row, click.Target);                   // bubbled up from the row to the list
        Assert.Equal(new CellPosition(0, 5), click.PositionIn(row));
    }

    [Fact]
    public void Releasing_elsewhere_is_not_a_click()
    {
        var screen = NewScreen();
        var a = screen.Add(new Element { Bounds = new Rect(0, 0, 5, 5) });
        screen.Add(new Element { Bounds = new Rect(10, 0, 5, 5) });
        var clicked = false;
        a.Click += (_, _) => clicked = true;

        screen.Dispatch(Down(MouseButton.Left, 1, 1));
        screen.Dispatch(Up(MouseButton.Left, 11, 1));
        Assert.False(clicked);
    }

    [Fact]
    public void Releasing_on_a_child_of_the_pressed_element_is_a_click()
    {
        var screen = NewScreen();
        var panel = screen.Add(new Element { Bounds = new Rect(0, 0, 10, 10) });
        panel.Add(new Element { Bounds = new Rect(5, 0, 1, 10) });
        var clicked = false;
        panel.Click += (_, _) => clicked = true;

        screen.Dispatch(Down(MouseButton.Left, 1, 1));   // on the panel
        screen.Dispatch(Up(MouseButton.Left, 5, 1));     // on its child
        Assert.True(clicked);
    }

    [Fact]
    public void A_handled_release_suppresses_the_click()
    {
        var screen = NewScreen();
        var a = screen.Add(new Element { Bounds = new Rect(0, 0, 5, 5) });
        var clicked = false;
        a.Mouse += (_, e) => e.Handled = e.Action == MouseAction.Release;
        a.Click += (_, _) => clicked = true;

        ClickAt(screen, MouseButton.Left, 1, 1);
        Assert.False(clicked);
    }

    [Fact]
    public void Two_quick_clicks_on_the_same_cell_are_a_double_click()
    {
        var screen = NewScreen();
        var a = screen.Add(new Element { Bounds = new Rect(0, 0, 5, 5) });
        var counts = new List<int>();
        a.Click += (_, e) => counts.Add(e.ClickCount);

        ClickAt(screen, MouseButton.Left, 1, 1);
        _clock.Advance(TimeSpan.FromMilliseconds(200));
        ClickAt(screen, MouseButton.Left, 1, 1);
        _clock.Advance(TimeSpan.FromMilliseconds(200));
        ClickAt(screen, MouseButton.Left, 1, 1);

        Assert.Equal([1, 2, 3], counts);
    }

    [Fact]
    public void Slow_moved_or_other_button_clicks_start_a_new_count()
    {
        var screen = NewScreen();
        var a = screen.Add(new Element { Bounds = new Rect(0, 0, 5, 5) });
        var counts = new List<(MouseButton, int)>();
        a.Click += (_, e) => counts.Add((e.Button, e.ClickCount));

        ClickAt(screen, MouseButton.Left, 1, 1);
        _clock.Advance(TimeSpan.FromMilliseconds(600));          // too slow
        ClickAt(screen, MouseButton.Left, 1, 1);
        _clock.Advance(TimeSpan.FromMilliseconds(100));
        ClickAt(screen, MouseButton.Left, 1, 2);                 // another cell
        _clock.Advance(TimeSpan.FromMilliseconds(100));
        ClickAt(screen, MouseButton.Right, 1, 2);                // another button

        Assert.Equal([(MouseButton.Left, 1), (MouseButton.Left, 1), (MouseButton.Left, 1), (MouseButton.Right, 1)], counts);
    }

    [Fact]
    public void Double_click_time_is_adjustable()
    {
        var screen = NewScreen();
        screen.Dispatcher.DoubleClickTime = TimeSpan.FromSeconds(1);
        var a = screen.Add(new Element { Bounds = new Rect(0, 0, 5, 5) });
        var last = 0;
        a.Click += (_, e) => last = e.ClickCount;

        ClickAt(screen, MouseButton.Left, 1, 1);
        _clock.Advance(TimeSpan.FromMilliseconds(900));
        ClickAt(screen, MouseButton.Left, 1, 1);
        Assert.Equal(2, last);
    }

    [Fact]
    public void Click_has_a_preview_pass_that_can_intercept()
    {
        var screen = NewScreen();
        var a = screen.Add(new Element { Bounds = new Rect(0, 0, 5, 5) });
        var clicked = false;
        screen.PreviewClick += (_, e) => e.Handled = e.Button == MouseButton.Right;
        a.Click += (_, _) => clicked = true;

        ClickAt(screen, MouseButton.Right, 1, 1);
        Assert.False(clicked);
        ClickAt(screen, MouseButton.Left, 1, 1);
        Assert.True(clicked);
    }

    [Fact]
    public void Right_click_focuses_too()
    {
        var screen = NewScreen();
        var a = screen.Add(new Element { Bounds = new Rect(0, 0, 5, 5), IsFocusable = true });
        ClickAt(screen, MouseButton.Right, 1, 1);
        Assert.Same(a, screen.Focus.Focused);
    }

    [Fact]
    public void A_new_press_resets_a_capture_whose_release_was_lost()
    {
        var screen = NewScreen();
        var a = screen.Add(new Element { Bounds = new Rect(0, 0, 5, 5) });
        var b = screen.Add(new Element { Bounds = new Rect(10, 0, 5, 5) });
        var clicked = false;
        b.Click += (_, _) => clicked = true;

        screen.Dispatch(Down(MouseButton.Left, 1, 1));   // release never arrives
        ClickAt(screen, MouseButton.Left, 11, 1);
        Assert.True(clicked);
        Assert.Null(screen.Dispatcher.Captured);
        Assert.NotNull(a);
    }

    [Theory]
    [InlineData(MouseAction.WheelUp, 1)]
    [InlineData(MouseAction.WheelDown, -1)]
    public void The_wheel_reports_a_delta_and_bubbles_until_handled(MouseAction action, int expected)
    {
        var screen = NewScreen();
        var list = screen.Add(new Element { Bounds = new Rect(0, 0, 10, 20) });
        list.Add(new Element { Bounds = new Rect(2, 0, 1, 20) });
        var log = new List<string>();
        screen.PreviewWheel += (_, _) => log.Add("preview");
        list.Wheel += (_, e) =>
        {
            log.Add($"list {e.Delta}");
            e.Handled = true;
        };
        screen.Wheel += (_, _) => log.Add("screen");

        Assert.True(screen.Dispatch(new MouseInput(action, MouseButton.None, 2, 3)));
        Assert.Equal(["preview", $"list {expected}"], log);
    }

    [Fact]
    public void The_wheel_does_not_raise_raw_mouse_events_and_ignores_capture()
    {
        var screen = NewScreen();
        var a = screen.Add(new Element { Bounds = new Rect(0, 0, 5, 5) });
        var b = screen.Add(new Element { Bounds = new Rect(10, 0, 5, 5) });
        var raw = 0;
        Element? wheeled = null;
        a.Mouse += (_, _) => raw++;
        b.Wheel += (s, _) => wheeled = (Element)s!;

        screen.Dispatch(Down(MouseButton.Left, 1, 1));   // a captures
        screen.Dispatch(new MouseInput(MouseAction.WheelDown, MouseButton.None, 11, 1));
        Assert.Same(b, wheeled);
        Assert.Equal(1, raw);                            // only the press
    }

    [Fact]
    public void Wheel_carries_modifiers_for_horizontal_or_zoom_bindings()
    {
        var screen = NewScreen();
        KeyModifiers? mods = null;
        screen.Wheel += (_, e) => mods = e.Modifiers;
        screen.Dispatch(new MouseInput(MouseAction.WheelUp, MouseButton.None, 0, 0, KeyModifiers.Shift));
        Assert.Equal(KeyModifiers.Shift, mods);
    }

    /// <summary>A clock the test moves by hand.</summary>
    private sealed class FakeClock : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public void Advance(TimeSpan by) => _ticks += by.Ticks;
    }
}
