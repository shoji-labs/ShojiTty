namespace ShojiTty.Terminal.Tests;

// Design goal (user, 2026-10-25): one write to the real console per frame,
// however many parts drew it.
public class FrameHoldTests
{
    private const int Width = 40;
    private const int Height = 10;

    [Fact]
    public void Transactions_while_held_reach_the_terminal_as_one_write_on_flush()
    {
        var output = new MemoryTerminalOutput();
        using var term = new Terminal(output, new TerminalSize(Width, Height));
        var first = "tree";
        var second = "pane";
        using var hold = term.HoldFrames();
        using (var tx = term.BeginWrite())
        {
            tx.Write(first);
        }

        using (var tx = term.BeginWrite())
        {
            tx.Write(second);
        }

        Assert.Empty(output.Frames);
        term.Flush();
        var frame = Assert.Single(output.FrameTexts);
        Assert.Contains(first + second, frame, StringComparison.Ordinal);
    }

    [Fact]
    public void The_model_follows_each_held_transaction()
    {
        using var term = new Terminal(new MemoryTerminalOutput(), new TerminalSize(Width, Height));
        var row = 3;
        var column = 5;
        using var hold = term.HoldFrames();
        using (var tx = term.BeginWrite())
        {
            tx.MoveTo(row, column);
        }

        Assert.Equal(new CellPosition(row, column), term.Cursor);
    }

    [Fact]
    public void Disposing_the_hold_sends_what_it_held()
    {
        var output = new MemoryTerminalOutput();
        using var term = new Terminal(output, new TerminalSize(Width, Height));
        var text = "held";
        var hold = term.HoldFrames();
        using (var tx = term.BeginWrite())
        {
            tx.Write(text);
        }

        hold.Dispose();
        Assert.Contains(text, Assert.Single(output.FrameTexts), StringComparison.Ordinal);
    }

    [Fact]
    public void A_flush_with_nothing_held_writes_nothing()
    {
        var output = new MemoryTerminalOutput();
        using var term = new Terminal(output, new TerminalSize(Width, Height));
        using var hold = term.HoldFrames();
        term.Flush();
        Assert.Empty(output.Frames);
    }

    [Fact]
    public void Disposing_the_terminal_sends_what_is_held_with_its_closing_frame()
    {
        var output = new MemoryTerminalOutput();
        var term = new Terminal(output, new TerminalSize(Width, Height));
        var text = "last";
        _ = term.HoldFrames();
        using (var tx = term.BeginWrite())
        {
            tx.Write(text);
        }

        term.Dispose();
        Assert.Contains(text, Assert.Single(output.FrameTexts), StringComparison.Ordinal);
    }

    [Fact]
    public void Rendering_an_unchanged_surface_sends_nothing()
    {
        var output = new MemoryTerminalOutput();
        using var term = new Terminal(output, new TerminalSize(Width, Height));
        var renderer = new SurfaceRenderer(term);
        var surface = new Surface(Height, Width);
        surface.Canvas.Write(0, 0, "tree", Style.Colors(Color.BrightCyan, Color.Black));
        renderer.Render(surface);
        output.Clear();
        renderer.Render(surface);
        Assert.Empty(output.Frames);
    }

    [Fact]
    public void Flush_inside_an_open_transaction_throws()
    {
        using var term = new Terminal(new MemoryTerminalOutput(), new TerminalSize(Width, Height));
        using var hold = term.HoldFrames();
        using var tx = term.BeginWrite();
        Assert.Throws<InvalidOperationException>(term.Flush);
    }
}
