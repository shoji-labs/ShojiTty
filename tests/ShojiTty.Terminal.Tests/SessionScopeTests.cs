namespace ShojiTty.Terminal.Tests;

/// <summary>Session scopes: state that outlives a frame, always restored.</summary>
public class SessionScopeTests
{
    private const string Csi = "\u001b[";
    private const string Osc = "\u001b]";

    private static (Terminal Terminal, MemoryTerminalOutput Output) Create(int height = 24)
    {
        var output = new MemoryTerminalOutput();
        return (new Terminal(output, new TerminalSize(80, height)), output);
    }

    [Fact]
    public void A_scroll_region_is_set_and_reset_and_homes_the_cursor()
    {
        var (terminal, output) = Create();
        using (var region = terminal.SetScrollRegion(10, 23))
        {
            Assert.Equal($"{Csi}11;24r", output.Text);
            Assert.Equal(new CellPosition(0, 0), terminal.Cursor);
        }

        Assert.Equal($"{Csi}11;24r{Csi}r", output.Text);
    }

    [Fact]
    public void A_scroll_region_can_be_maximised_and_restored()
    {
        var (terminal, output) = Create();
        using (var region = terminal.SetScrollRegion(10, 23))
        {
            region.Move(1, 23);  // maximise
            region.Move(10, 23); // restore
        }

        Assert.Equal([$"{Csi}11;24r", $"{Csi}2;24r", $"{Csi}11;24r", $"{Csi}r"], output.FrameTexts);
    }

    [Fact]
    public void A_region_needs_two_rows_inside_the_screen()
    {
        var (terminal, _) = Create(height: 10);
        Assert.Throws<ArgumentException>(() => terminal.SetScrollRegion(5, 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => terminal.SetScrollRegion(0, 10));
    }

    [Fact]
    public void The_alternate_screen_starts_cleared_with_its_own_margins()
    {
        var (terminal, output) = Create();
        using (var region = terminal.SetScrollRegion(5, 20))
        {
            using (terminal.UseAlternateScreen())
            {
                Assert.Equal($"{Csi}?1049h{Csi}1;1H{Csi}2J", output.FrameTexts.Last());
                using var tx = terminal.BeginWrite();
                tx.MoveTo(23, 0);
                tx.NewLine(); // no region on the alternate screen: bottom row, no move
                Assert.Equal(new CellPosition(23, 0), tx.Cursor);
            }

            Assert.Equal($"{Csi}?1049l", output.FrameTexts.Last());
        }
    }

    [Fact]
    public void A_second_UseAlternateScreen_while_it_is_in_use_throws_and_sends_nothing()
    {
        var (terminal, output) = Create();
        using var alt = terminal.UseAlternateScreen();
        var frames = output.Frames.Count;

        var ex = Assert.Throws<InvalidOperationException>(() => terminal.UseAlternateScreen());

        Assert.Contains("already in use", ex.Message);
        Assert.Contains(nameof(SessionScopeTests) + ".cs:", ex.Message); // where the first one was opened
        Assert.Equal(frames, output.Frames.Count);
    }

    [Fact]
    public void The_alternate_screen_can_be_entered_again_after_leaving_it()
    {
        var (terminal, output) = Create();
        using (terminal.UseAlternateScreen())
        {
        }

        using (terminal.UseAlternateScreen())
        {
        }

        Assert.Equal(4, output.Frames.Count); // enter, leave, enter, leave
    }

    [Fact]
    public void Mouse_reporting_enables_the_encoding_after_the_mode_and_disables_it_first()
    {
        var (terminal, output) = Create();
        using (terminal.EnableMouse(MouseTracking.Buttons))
        {
        }

        Assert.Equal([$"{Csi}?1000h{Csi}?1006h", $"{Csi}?1006l{Csi}?1000l"], output.FrameTexts);
    }

    [Fact]
    public void Session_scopes_must_close_in_reverse_order()
    {
        var (terminal, _) = Create();
        var outer = terminal.EnableMouse();
        var inner = terminal.HideCursor();
        Assert.Throws<InvalidOperationException>(outer.Dispose);
        inner.Dispose();
        outer.Dispose();
    }

    [Fact]
    public void Disposing_the_terminal_closes_everything_in_reverse_in_one_frame()
    {
        var (terminal, output) = Create();
        terminal.UseAlternateScreen();
        terminal.SetScrollRegion(2, 20);
        terminal.EnableMouse();
        terminal.HideCursor();
        output.Clear();

        terminal.Dispose();

        Assert.Equal(
            [$"{Csi}?25h{Csi}?1006l{Csi}?1000l{Csi}r{Csi}?1049l"],
            output.FrameTexts);
    }

    [Fact]
    public void A_session_scope_cannot_be_opened_inside_a_transaction()
    {
        var (terminal, _) = Create();
        using var tx = terminal.BeginWrite();
        Assert.Throws<InvalidOperationException>(() => terminal.EnableMouse());
    }
}
