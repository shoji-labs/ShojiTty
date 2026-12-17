using ShojiTty.Terminal;

namespace ShojiTty.Controls.Tests;

/// <summary>The screen's content: the element that fills it, under the rest, through every resize.</summary>
public class ScreenContentTests
{
    private const int Rows = 20, Columns = 60;

    [Fact]
    public void The_content_fills_the_screen_and_follows_a_resize()
    {
        const int grownRows = Rows + 5, grownColumns = Columns + 10;
        var screen = new Screen(Rows, Columns, new UiThread());
        var content = new Element();

        screen.Content = content;
        screen.UpdateLayout();
        Assert.Equal(new Rect(0, 0, Rows, Columns), content.Bounds);

        screen.Bounds = new Rect(0, 0, grownRows, grownColumns); // the terminal grew
        screen.UpdateLayout();
        Assert.Equal(new Rect(0, 0, grownRows, grownColumns), content.Bounds);
    }

    [Fact]
    public void The_content_is_under_the_other_children_and_replacing_it_removes_the_old_one()
    {
        var screen = new Screen(Rows, Columns, new UiThread());
        var menu = screen.Add(new Element { Bounds = new Rect(0, 0, Rows, Columns) });
        var first = new Element();
        var second = new Element();

        screen.Content = first;
        screen.UpdateLayout();
        Assert.Same(first, screen.Children[0]);
        Assert.Same(menu, screen.HitTest(0, 0)); // what was added above it stays on top

        screen.Content = second;
        Assert.DoesNotContain(first, screen.Children);
        Assert.Same(second, screen.Children[0]);

        screen.Content = null;
        Assert.DoesNotContain(second, screen.Children);
        Assert.Null(screen.Content);
    }
}
