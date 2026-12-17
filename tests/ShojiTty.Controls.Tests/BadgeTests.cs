using ShojiTty.Terminal;

namespace ShojiTty.Controls.Tests;

/// <summary>The badge: placement over an area, large digits, closing, and the focus it leaves alone.</summary>
public class BadgeTests
{
    private const int ScreenRows = 20, ScreenColumns = 40;
    private readonly Screen _screen = new(ScreenRows, ScreenColumns, new UiThread());
    private readonly Element _owner;

    public BadgeTests()
    {
        _owner = _screen.Add(new Element { Name = "owner", Bounds = new Rect(0, 0, ScreenRows, ScreenColumns), IsFocusable = true });
        _screen.Focus.Focus(_owner);
    }

    private Surface Drawn()
    {
        var surface = new Surface(ScreenRows, ScreenColumns);
        _screen.Render(surface);
        return surface;
    }

    [Fact]
    public void A_short_text_is_framed_and_centred_on_the_area()
    {
        const string text = "busy";
        var area = new Rect(0, 0, 10, 20);
        const int frame = 2, padding = 1;
        var width = text.Length + frame + (2 * padding);
        const int height = 3;
        var top = (area.Height - height) / 2;
        var left = (area.Width - width) / 2;
        var badge = new Badge(text);

        badge.Show(_screen, area);

        var surface = Drawn();
        Assert.Equal(new Rect(top, left, height, width), badge.Bounds);
        Assert.Equal("┌──────┐", surface.RowText(top)[left..(left + width)]);
        Assert.Equal($"│ {text} │", surface.RowText(top + 1)[left..(left + width)]);
        Assert.Equal(badge.Style.Background, surface.StyleAt(top + 1, left + 2).Background);
    }

    [Fact]
    public void Large_digits_are_block_glyphs_five_rows_tall()
    {
        const string number = "10";
        const int glyphRows = 5, frame = 2, glyphWidth = 3, gap = 1, padding = 1;
        var badge = new Badge(number) { IsLarge = true };

        badge.Show(_screen, new Rect(0, 0, ScreenRows, ScreenColumns));

        var (height, width) = badge.Measure();
        Assert.Equal(glyphRows + frame, height);
        Assert.Equal((2 * glyphWidth) + gap + frame + (2 * padding), width);
        var surface = Drawn();
        var inside = badge.Bounds.Column + 1 + padding;
        Assert.Equal(" █  ███", surface.RowText(badge.Bounds.Row + 1)[inside..(inside + (2 * glyphWidth) + gap)]);
        Assert.Equal("███ ███", surface.RowText(badge.Bounds.Row + glyphRows)[inside..(inside + (2 * glyphWidth) + gap)]);
    }

    [Fact]
    public void It_keeps_to_the_screen_leaves_the_focus_and_goes_when_closed()
    {
        var badge = new Badge("7") { IsLarge = true };
        var offTheEdge = new Rect(ScreenRows - 1, ScreenColumns - 1, 1, 1);

        badge.Show(_screen, offTheEdge);

        Assert.True(badge.IsOpen);
        Assert.True(badge.Bounds.Row + badge.Bounds.Height <= ScreenRows);
        Assert.True(badge.Bounds.Column + badge.Bounds.Width <= ScreenColumns);
        Assert.Same(_owner, _screen.Focus.Focused);

        badge.Close();

        Assert.False(badge.IsOpen);
        Assert.DoesNotContain("█", string.Concat(Enumerable.Range(0, ScreenRows).Select(Drawn().RowText)), StringComparison.Ordinal);
    }
}
