namespace ShojiTty.Terminal.Tests;

/// <summary>Surface, Canvas and the diff renderer.</summary>
public class SurfaceTests
{
    private const string Csi = "\u001b[";

    private static (Terminal Terminal, MemoryTerminalOutput Output, SurfaceRenderer Renderer) Create(int height = 5, int width = 20)
    {
        var output = new MemoryTerminalOutput();
        var terminal = new Terminal(output, new TerminalSize(width, height));
        return (terminal, output, new SurfaceRenderer(terminal));
    }

    [Fact]
    public void A_canvas_draws_in_its_own_coordinates_and_is_clipped()
    {
        var surface = new Surface(3, 10);
        var window = surface.Canvas.Sub(new Rect(1, 2, 1, 4)); // 4 columns at row 1, column 2
        window.Write(0, 0, "abcdefgh");

        Assert.Equal("          ", surface.RowText(0));
        Assert.Equal("  abcd    ", surface.RowText(1)); // clipped at the window's edge
    }

    [Fact]
    public void A_sub_canvas_cannot_escape_its_parent()
    {
        var surface = new Surface(3, 10);
        var parent = surface.Canvas.Sub(new Rect(0, 0, 3, 5));
        var child = parent.Sub(new Rect(0, 3, 1, 10)); // asks for more than the parent has
        child.Write(0, 0, "XXXXXXXX");
        Assert.Equal("   XX     ", surface.RowText(0));
    }

    [Fact]
    public void Wide_characters_take_two_cells_and_are_never_split()
    {
        var surface = new Surface(1, 5);
        var end = surface.Canvas.Write(0, 0, "日本x");
        Assert.Equal(5, end);
        Assert.Equal("日本x", surface.RowText(0)); // continuation cells hold no text

        var narrow = surface.Canvas.Sub(new Rect(0, 0, 1, 3));
        surface.Clear();
        narrow.Write(0, 0, "日本");
        Assert.Equal("日   ", surface.RowText(0)); // the half that would not fit is a blank
    }

    [Fact]
    public void The_first_render_sends_everything_and_puts_the_cursor_back()
    {
        var (terminal, output, renderer) = Create(height: 2, width: 3);
        var surface = new Surface(2, 3);
        surface.Canvas.Write(0, 0, "abc");
        surface.Canvas.Write(1, 0, "def");

        renderer.Render(surface);

        var frame = Assert.Single(output.FrameTexts);
        Assert.Equal($"{Csi}?25l{Csi}1;1Habc{Csi}2;1Hdef{Csi}?25h{Csi}1;1H", frame);
        Assert.Equal(new CellPosition(0, 0), terminal.Cursor);
    }

    [Fact]
    public void Later_renders_send_only_the_changed_cells()
    {
        var (_, output, renderer) = Create(height: 2, width: 10);
        var surface = new Surface(2, 10);
        surface.Canvas.Write(0, 0, "hello world");
        renderer.Render(surface);
        output.Clear();

        surface.Canvas.Write(0, 6, "there");
        renderer.Render(surface);

        Assert.Equal($"{Csi}?25l{Csi}1;7Hther{Csi}?25h{Csi}1;1H", Assert.Single(output.FrameTexts));
    }

    [Fact]
    public void Nothing_changed_sends_only_the_cursor_housekeeping()
    {
        var (_, output, renderer) = Create();
        var surface = new Surface(5, 20);
        surface.Canvas.Write(0, 0, "x");
        renderer.Render(surface);
        output.Clear();

        renderer.Render(surface);

        Assert.DoesNotContain("x", output.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Style_changes_between_cells_are_minimal_and_restored_at_the_end()
    {
        var (_, output, renderer) = Create(height: 1, width: 6);
        var surface = new Surface(1, 6);
        var yellowOnBlue = new Style { Foreground = Color.BrightYellow, Background = Color.Blue };
        surface.Canvas.Write(0, 0, "ab", yellowOnBlue);
        surface.Canvas.Write(0, 2, "cd", yellowOnBlue with { Foreground = Color.BrightCyan });
        surface.Canvas.Write(0, 4, "ef");

        renderer.Render(surface);

        var frame = output.Text;
        Assert.Contains($"{Csi}93;44mab{Csi}96mcd{Csi}39;49mef", frame); // only what differs between runs
        Assert.DoesNotContain($"{Csi}0m", frame);
    }

    [Fact]
    public void Hyperlinked_cells_are_linked_and_closed()
    {
        var (_, output, renderer) = Create(height: 1, width: 8);
        var surface = new Surface(1, 8);
        var link = new Hyperlink(new Uri("https://example.com/f"), "f1");
        surface.Canvas.Write(0, 0, "file", link: link);
        surface.Canvas.Write(0, 4, "    ");

        renderer.Render(surface);

        Assert.Contains("\u001b]8;id=f1;https://example.com/f\u001b\\file\u001b]8;;\u001b\\    ", output.Text);
    }

    [Fact]
    public void Repair_invalidates_so_the_next_render_is_complete()
    {
        var device = new FakeTerminalDevice();
        var terminal = new Terminal(device, device.Input, new TerminalSize(10, 2));
        var renderer = new SurfaceRenderer(terminal);
        var surface = new Surface(2, 10);
        surface.Canvas.Write(0, 0, "keep");
        renderer.Render(surface);

        terminal.Repair();
        device.Frames.Clear();
        renderer.Render(surface);

        Assert.Contains("keep", device.Frames.Single(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_surface_that_does_not_fit_is_rejected()
    {
        var (_, _, renderer) = Create(height: 5, width: 20);
        Assert.Throws<ArgumentException>(() => renderer.Render(new Surface(6, 20)));
        Assert.Throws<ArgumentException>(() => renderer.Render(new Surface(5, 20), new CellPosition(1, 0)));
    }
}
