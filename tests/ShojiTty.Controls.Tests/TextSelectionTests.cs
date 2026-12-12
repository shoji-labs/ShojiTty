using ShojiTty.Terminal;

namespace ShojiTty.Controls.Tests;

/// <summary>Choosing text with the mouse, as Windows Terminal does: a drag chooses lines, with Ctrl or Alt a rectangle, and is copied on release.</summary>
public class TextSelectionTests
{
    private const int Height = 6;
    private const int Width = 20;
    private static readonly string[] Lines = ["alpha beta", "gamma delta", "epsilon zeta"];

    private readonly List<string> _copied = [];
    private int _clicks;

    private sealed class Text : Element
    {
        public override void Render(Canvas canvas)
        {
            for (var row = 0; row < Lines.Length; row++)
            {
                canvas.Write(row, 0, Lines[row]);
            }
        }
    }

    private void OnCopied(object? sender, SelectionCopiedEventArgs e) => _copied.Add(e.Text);

    private void OnClick(object? sender, ClickEventArgs e) => _clicks++;

    private static void TakeEveryPress(object? sender, MouseEventArgs e) => e.Handled = true; // a border being dragged, a picture moved

    private (Screen Screen, Surface Surface, Element Text) Sample()
    {
        var screen = new Screen(Height, Width, new UiThread());
        var text = screen.Add(new Text { Bounds = new Rect(0, 0, Height, Width) });
        var surface = new Surface(Height, Width);
        screen.SelectionCopied += OnCopied;
        screen.Render(surface);
        return (screen, surface, text);
    }

    private static void Drag(Screen screen, CellPosition from, CellPosition to, KeyModifiers modifiers = KeyModifiers.None)
    {
        screen.Dispatch(new MouseInput(MouseAction.Press, MouseButton.Left, from.Row, from.Column, modifiers));
        screen.Dispatch(new MouseInput(MouseAction.Move, MouseButton.Left, to.Row, to.Column, modifiers));
        screen.Dispatch(new MouseInput(MouseAction.Release, MouseButton.Left, to.Row, to.Column, modifiers));
    }

    [Fact]
    public void A_drag_chooses_lines_from_where_it_started_to_where_it_ends_and_copies_them()
    {
        var (screen, _, _) = Sample();
        var start = new CellPosition(0, "alpha ".Length);
        var end = new CellPosition(2, "epsilon".Length - 1);

        Drag(screen, start, end);

        Assert.Equal(string.Join(Environment.NewLine, "beta", Lines[1], "epsilon"), Assert.Single(_copied));
    }

    [Theory]
    [InlineData(KeyModifiers.Control)]
    [InlineData(KeyModifiers.Alt)]
    public void With_Ctrl_or_Alt_held_a_drag_chooses_the_rectangle_between_its_corners(KeyModifiers modifiers)
    {
        var (screen, _, _) = Sample();
        var first = 2;
        var last = 4;
        var columns = new List<string>();
        foreach (var line in Lines)
        {
            columns.Add(line[first..(last + 1)]);
        }

        Drag(screen, new CellPosition(Lines.Length - 1, last), new CellPosition(0, first), modifiers);

        Assert.Equal(string.Join(Environment.NewLine, columns), Assert.Single(_copied));
    }

    [Fact]
    public void The_chosen_cells_are_drawn_inverted_until_a_key_and_a_press_without_a_drag_is_still_a_click()
    {
        var (screen, surface, text) = Sample();
        text.Click += OnClick;
        var cell = new CellPosition(1, 1);

        Drag(screen, new CellPosition(cell.Row, 0), new CellPosition(cell.Row, Width - 1));
        screen.Render(surface);
        var shown = surface.StyleAt(cell.Row, cell.Column).Inverse;
        screen.Dispatch(new KeyInput(KeyCode.Down));
        screen.Render(surface);
        var afterKey = surface.StyleAt(cell.Row, cell.Column).Inverse;
        screen.Dispatch(new MouseInput(MouseAction.Press, MouseButton.Left, cell.Row, cell.Column));
        screen.Dispatch(new MouseInput(MouseAction.Release, MouseButton.Left, cell.Row, cell.Column));

        Assert.True(shown);
        Assert.False(afterKey);
        Assert.Equal(1, _clicks);
    }

    [Fact]
    public void A_drag_an_element_takes_chooses_nothing()
    {
        var (screen, _, text) = Sample();
        text.Mouse += TakeEveryPress;

        Drag(screen, new CellPosition(0, 0), new CellPosition(Lines.Length - 1, Width - 1));

        Assert.Null(screen.Selection);
        Assert.Empty(_copied);
    }
}
