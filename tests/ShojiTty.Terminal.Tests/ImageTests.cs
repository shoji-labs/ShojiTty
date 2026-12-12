namespace ShojiTty.Terminal.Tests;

/// <summary>Pictures: Sixel encoding, and image cells on the surface (drawn once, never cut).</summary>
public class ImageTests
{
    private const string Dcs = "\u001bP";
    private const string St = "\u001b\\";
    private const string Header = Dcs + "0;1;0q";
    private const char AllSix = '~';    // 63 + 0b111111: the column's six pixels
    private const char TopOnly = '@';   // 63 + 0b000001
    private const char NoPixel = '?';   // 63: none
    private const string NextBand = "-";
    private const string BandStart = "$";
    private const byte Red = 0;
    private const byte Blue = 1;
    private const byte Full = 255;
    private const byte None = 0;
    private const int Percent = 100;
    private const int PictureWidth = 2;
    private const int PictureHeight = 7;
    private const int ScreenHeight = 5;
    private const int ScreenWidth = 20;

    private static readonly Rect Area = new(Row: 1, Column: 3, Height: 2, Width: 4);

    private static readonly Color[] RedAndBlue = [Color.FromRgb(Full, None, None), Color.FromRgb(None, None, Full)];

    private static TerminalImage Columns(int width, int height, params byte[] columnColours)
    {
        var pixels = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                pixels[(y * width) + x] = columnColours[x % columnColours.Length];
            }
        }

        return new TerminalImage(width, height, RedAndBlue, pixels);
    }

    [Fact]
    public void A_picture_is_a_Sixel_string_palette_first_then_bands_six_pixels_high_colour_by_colour()
    {
        var width = 2;
        var height = 7; // one full band, then one row
        var image = Columns(width, height, Red, Blue);

        var sixel = image.Sixel;

        var palette = $"#{Red};2;{Percent};{None};{None}#{Blue};2;{None};{None};{Percent}";
        var firstBand = $"#{Red}{AllSix}{BandStart}#{Blue}{NoPixel}{AllSix}{NextBand}";
        var lastRow = $"#{Red}{TopOnly}{BandStart}#{Blue}{NoPixel}{TopOnly}{NextBand}";
        Assert.Equal($"{Header}\"1;1;{width};{height}{palette}{firstBand}{lastRow}{St}", sixel);
    }

    [Fact]
    public void Long_runs_of_one_column_value_are_repeated_not_written_out()
    {
        var width = 10;
        var bandHeight = 6;
        var image = Columns(width, bandHeight, Red);

        Assert.Contains($"#{Red}!{width}{AllSix}{NextBand}", image.Sixel, StringComparison.Ordinal);
    }

    [Fact]
    public void A_palette_must_be_RGB_and_hold_every_pixel()
    {
        var one = 1;
        byte pastThePalette = 2;
        Assert.Throws<ArgumentException>(() => new TerminalImage(one, one, [Color.Red], [Red]));
        Assert.Throws<ArgumentException>(() => new TerminalImage(one, one, RedAndBlue, [pastThePalette]));
    }

    private static (MemoryTerminalOutput Output, SurfaceRenderer Renderer) Renderer(int height, int width)
    {
        var output = new MemoryTerminalOutput();
        return (output, new SurfaceRenderer(new Terminal(output, new TerminalSize(width, height))));
    }

    [Fact]
    public void A_picture_is_sent_when_it_is_new_in_its_place_and_not_again()
    {
        var (output, renderer) = Renderer(ScreenHeight, ScreenWidth);
        var image = Columns(PictureWidth, PictureHeight, Red, Blue);

        var surface = new Surface(ScreenHeight, ScreenWidth);
        surface.Canvas.Image(Area, image);
        renderer.Render(surface);
        var sent = output.Text;
        output.Clear();

        var again = new Surface(ScreenHeight, ScreenWidth);
        again.Canvas.Image(Area, image);
        renderer.Render(again);

        Assert.Contains(image.Sixel, sent, StringComparison.Ordinal);
        Assert.DoesNotContain(image.Sixel, output.Text, StringComparison.Ordinal); // the same picture in the same place stays
    }

    [Fact]
    public void A_picture_partly_covered_is_not_drawn_and_its_cells_are_blanks_that_erase_it()
    {
        var (output, renderer) = Renderer(ScreenHeight, ScreenWidth);
        var image = Columns(PictureWidth, PictureHeight, Red, Blue);
        var menu = "menu";

        var shown = new Surface(ScreenHeight, ScreenWidth);
        shown.Canvas.Image(Area, image);
        renderer.Render(shown);
        output.Clear();

        var covered = new Surface(ScreenHeight, ScreenWidth);
        covered.Canvas.Image(Area, image);
        covered.Canvas.Write(Area.Row, Area.Column + 1, menu); // a menu drawn over part of it
        renderer.Render(covered);

        Assert.DoesNotContain(image.Sixel, output.Text, StringComparison.Ordinal);
        Assert.Contains(menu, output.Text, StringComparison.Ordinal);
        var blank = " ";
        Assert.Equal(blank, covered.RowText(Area.Bottom - 1).Substring(Area.Column, 1)); // the rest blank, written over the picture
    }

    [Fact]
    public void The_renderer_says_when_a_render_took_a_picture_off_the_screen()
    {
        var (_, renderer) = Renderer(ScreenHeight, ScreenWidth);
        var image = Columns(PictureWidth, PictureHeight, Red, Blue);
        var withPicture = new Surface(ScreenHeight, ScreenWidth);
        withPicture.Canvas.Image(Area, image);

        renderer.Render(withPicture);
        Assert.False(renderer.PictureRemoved);

        var replaced = new Surface(ScreenHeight, ScreenWidth); // another picture in its place: drawn there, not removed
        replaced.Canvas.Image(Area, Columns(PictureWidth, PictureHeight, Blue, Red));
        renderer.Render(replaced);
        Assert.False(renderer.PictureRemoved);

        renderer.Render(new Surface(ScreenHeight, ScreenWidth));
        Assert.True(renderer.PictureRemoved);

        renderer.Render(new Surface(ScreenHeight, ScreenWidth));
        Assert.False(renderer.PictureRemoved);
    }

    [Fact]
    public void Sending_the_cells_again_leaves_a_picture_still_in_its_place()
    {
        // The repaint after a picture leaves the screen sent the new one twice.
        var (output, renderer) = Renderer(ScreenHeight, ScreenWidth);
        var image = Columns(PictureWidth, PictureHeight, Red, Blue);
        var text = "name";
        Surface Frame()
        {
            var surface = new Surface(ScreenHeight, ScreenWidth);
            surface.Canvas.Write(0, 0, text);
            surface.Canvas.Image(Area, image);
            return surface;
        }

        renderer.Render(Frame());
        output.Clear();

        renderer.InvalidateCells();
        renderer.Render(Frame());

        Assert.Contains(text, output.Text, StringComparison.Ordinal);       // the cells, again
        Assert.DoesNotContain(image.Sixel, output.Text, StringComparison.Ordinal);
        output.Clear();

        renderer.Invalidate();                                              // nothing known: the picture too
        renderer.Render(Frame());
        Assert.Contains(image.Sixel, output.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_picture_is_drawn_with_no_scroll_region_which_comes_back_after_it()
    {
        // A console's prompt set its rows as the region; a thumbnail beside it
        // ending on the bottom margin scrolled the console up with every draw.
        const string csi = "\u001b[";
        const int screenRows = 32, screenColumns = 219, regionTop = 15, regionBottom = 27, imageRow = 17, imageColumn = 124;
        var output = new MemoryTerminalOutput();
        using var terminal = new Terminal(output, new TerminalSize(screenColumns, screenRows));
        var image = Columns(PictureWidth, PictureHeight, Red, Blue);
        using var region = terminal.SetScrollRegion(regionTop, regionBottom);
        output.Clear();

        using (var tx = terminal.BeginWrite())
        {
            tx.DrawImage(imageRow, imageColumn, image);
        }

        var whole = $"{csi}r";
        var place = $"{csi}{imageRow + 1};{imageColumn + 1}H";
        var back = $"{csi}{regionTop + 1};{regionBottom + 1}r";
        Assert.Equal(whole + place + image.Sixel + back, output.Text);
    }

    [Fact]
    public void A_picture_that_does_not_fit_its_canvas_is_not_placed()
    {
        var image = Columns(PictureWidth, PictureHeight, Red, Blue);
        var surface = new Surface(ScreenHeight, ScreenWidth);
        var small = surface.Canvas.Sub(Area with { Row = 0, Column = 0 });

        small.Image(Area with { Row = 0, Column = 0, Height = Area.Height + 1 }, image);

        Assert.Empty(surface.Images);
    }
}
