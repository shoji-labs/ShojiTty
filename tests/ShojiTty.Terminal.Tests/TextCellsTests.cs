namespace ShojiTty.Terminal.Tests;

/// <summary>Plain-text width in cells, from Unicode's East Asian Width data.</summary>
public class TextCellsTests
{
    [Theory]
    [InlineData("abc", 3)]
    [InlineData("├──∆!", 5)]           // box drawing and the status marks: one cell each
    [InlineData("⠋▅", 2)]              // braille spinner, eighth block
    [InlineData("⏳⌛⚡⌚", 8)]         // the wide emoji measured in ConPTY
    [InlineData("日本", 4)]
    [InlineData("é", 1)]         // e + combining acute
    public void Width_counts_cells(string text, int cells) => Assert.Equal(cells, TextCells.Width(text));

    [Theory]
    [InlineData("ShojiTty.Controls", 8, "ShojiTt…")]
    [InlineData("short", 8, "short")]
    [InlineData("日本語の名前", 5, "日本…")]   // a wide character never straddles the limit
    [InlineData("abc", 0, "")]
    public void Truncate_cuts_by_cells_with_an_ellipsis(string text, int cells, string expected) =>
        Assert.Equal(expected, TextCells.Truncate(text, cells));
}
