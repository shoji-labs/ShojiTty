using ShojiTty.Terminal;

namespace ShojiTty.Controls.Tests;

/// <summary>A job's progress: a bar of a fixed width, its percent at a fixed place, blending with the fill.</summary>
public sealed class ProgressBarTests
{
    private const int Rows = 1;
    private const int Columns = 30;
    private static readonly Style Bar = Style.Colors(Color.BrightCyan, Color.Black);

    private static Surface Draw(int percent, out int end)
    {
        var surface = new Surface(Rows, Columns);
        end = ProgressBar.Draw(surface.Canvas, 0, 0, percent, Bar);
        return surface;
    }

    private static bool IsFilled(Surface surface, int column) => surface.StyleAt(0, column).Inverse is true;

    [Fact]
    public void It_is_always_as_wide_with_the_percent_at_the_same_place()
    {
        var shares = new[] { 0, 5, 25, 99, 100 };
        var places = shares.Select(p =>
        {
            var row = Draw(p, out var end).RowText(0);
            Assert.Equal(ProgressBar.Width, end);
            return row.IndexOf('%', StringComparison.Ordinal);
        }).Distinct();

        var empty = "[      0%    ]"; // the percent right-aligned in four cells, in the middle
        Assert.Single(places);
        Assert.Equal(empty, Draw(0, out _).RowText(0)[..ProgressBar.Width]);
    }

    [Fact]
    public void The_fill_is_the_bar_colour_as_background_and_grows_with_the_percent()
    {
        var quarter = 25;
        var full = 100;
        var (first, last) = (1, ProgressBar.Inside);

        var started = Draw(quarter, out _);
        var done = Draw(full, out _);

        Assert.True(IsFilled(started, first));
        Assert.False(IsFilled(started, last));
        Assert.All(Enumerable.Range(first, ProgressBar.Inside), c => Assert.True(IsFilled(done, c)));
    }

    [Fact]
    public void At_50_percent_the_text_switches_colours_where_the_fill_reaches_it()
    {
        var half = 50;
        var surface = Draw(half, out _);
        var row = surface.RowText(0);
        var (five, zero) = (row.IndexOf('5', StringComparison.Ordinal), row.IndexOf('0', StringComparison.Ordinal));

        Assert.True(IsFilled(surface, five)); // on the fill: the bar's colours reversed
        Assert.False(IsFilled(surface, zero)); // past it: the bar's own colours
    }
}
