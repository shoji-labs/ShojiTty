using System.Buffers;
using System.Text;

namespace ShojiTty.Terminal.Tests;

/// <summary>The terminal pane's proxy: a program's viewport mapped onto a rectangle of the real terminal.</summary>
public class ViewportProxyTests
{
    private const string E = "\u001b";

    // A 10 × 4 pane at row 5, column 20 (0-based) of the real terminal.
    private static ViewportProxy Pane() => new(top: 5, left: 20, rows: 4, columns: 10);

    private static (string Console, string Replies) Run(ViewportProxy proxy, string output)
    {
        var console = new ArrayBufferWriter<byte>();
        var replies = new ArrayBufferWriter<byte>();
        proxy.Output(Encoding.UTF8.GetBytes(output), console, replies);
        return (Encoding.UTF8.GetString(console.WrittenSpan), Encoding.UTF8.GetString(replies.WrittenSpan));
    }

    private static string Begin(ViewportProxy proxy)
    {
        var console = new ArrayBufferWriter<byte>();
        proxy.Begin(console);
        return Encoding.UTF8.GetString(console.WrittenSpan);
    }

    [Fact]
    public void Positions_are_moved_into_the_pane()
    {
        var proxy = Pane();

        var (console, _) = Run(proxy, $"{E}[2;3Hx");

        Assert.Equal($"{E}[7;23Hx", console);   // (2,3) of the program = (6,22) 0-based = (7,23) 1-based
        Assert.Equal((2, 4), proxy.Cursor);
    }

    [Fact]
    public void A_console_row_and_column_written_as_a_pane_sequence_lands_in_the_pane()
    {
        const int row = 1, column = 2; // 0-based, as a console's CursorTop and CursorLeft
        var proxy = Pane();

        Run(proxy, PaneSequences.MoveTo(row, column));

        Assert.Equal((proxy.Top + row, proxy.Left + column), proxy.TerminalCursor);
    }

    [Fact]
    public void Positions_beyond_the_viewport_stop_at_its_edge()
    {
        var proxy = Pane();

        Run(proxy, $"{E}[99;99H");

        Assert.Equal((4, 10), proxy.Cursor);
        Assert.Equal((8, 29), proxy.TerminalCursor);
    }

    [Fact]
    public void Text_wraps_at_the_pane_edge_not_the_terminal_edge()
    {
        var proxy = Pane();

        var (console, _) = Run(proxy, "0123456789AB");

        Assert.Equal($"0123456789{E}[7;21HAB", console);
        Assert.Equal((2, 3), proxy.Cursor);
    }

    [Fact]
    public void A_line_feed_on_the_bottom_margin_lets_the_terminal_scroll_the_region()
    {
        var proxy = Pane();
        Run(proxy, $"{E}[4;1H");

        var (console, _) = Run(proxy, "\n");

        Assert.Contains("\n", console, StringComparison.Ordinal);
        Assert.Equal((4, 1), proxy.Cursor);
        Assert.Contains($"{E}[6;9r", Begin(proxy), StringComparison.Ordinal);   // the margins are the pane's rows
    }

    [Fact]
    public void A_line_feed_elsewhere_is_a_move_not_a_newline()
    {
        var proxy = Pane();

        var (console, _) = Run(proxy, "\n");

        Assert.DoesNotContain("\n", console, StringComparison.Ordinal);
        Assert.Equal($"{E}[7;21H", console);
    }

    [Fact]
    public void The_programs_scroll_region_is_translated()
    {
        var proxy = Pane();

        var (console, _) = Run(proxy, $"{E}[1;3r");

        Assert.StartsWith($"{E}[6;8r", console, StringComparison.Ordinal);
        Assert.Contains($"{E}[6;8r", Begin(proxy), StringComparison.Ordinal);

        Run(proxy, $"{E}[r");                    // reset = the whole viewport = the pane
        Assert.Contains($"{E}[6;9r", Begin(proxy), StringComparison.Ordinal);
    }

    [Fact]
    public void The_programs_left_and_right_margins_are_translated()
    {
        var proxy = Pane();

        var (console, _) = Run(proxy, $"{E}[?69h{E}[3;6s");

        Assert.Contains($"{E}[?69h{E}[23;26s", console, StringComparison.Ordinal);   // columns 3..6 of the program = 23..26
        Assert.True(proxy.ProgramHorizontalMargins);
        Assert.Contains($"{E}[23;26s", Begin(proxy), StringComparison.Ordinal);
    }

    [Fact]
    public void Text_wraps_at_the_programs_right_margin()
    {
        var proxy = Pane();
        Run(proxy, $"{E}[?69h{E}[3;6s{E}[1;3H");

        Run(proxy, "abcdef\r");

        Assert.Equal((2, 3), proxy.Cursor);   // wrapped after column 6, and CR went back to the left margin
    }

    [Fact]
    public void Clearing_the_screen_erases_only_the_pane()
    {
        var proxy = Pane();

        var (console, _) = Run(proxy, $"{E}[2J");

        Assert.DoesNotContain($"{E}[2J", console, StringComparison.Ordinal);
        for (var row = 6; row <= 9; row++)
        {
            Assert.Contains($"{E}[{row};21H{E}[10X", console, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Erasing_to_the_end_of_the_line_stops_at_the_pane_edge()
    {
        var proxy = Pane();

        var (console, _) = Run(proxy, $"{E}[1;7H{E}[K");

        Assert.Contains($"{E}[6;27H{E}[4X", console, StringComparison.Ordinal);
        Assert.DoesNotContain($"{E}[K", console, StringComparison.Ordinal);
    }

    [Fact]
    public void Queries_are_answered_from_the_viewport()
    {
        var proxy = Pane();

        var (_, replies) = Run(proxy, $"{E}[3;5H{E}[6n{E}[c{E}[18t");

        Assert.Equal($"{E}[3;5R{E}[?1;2c{E}[8;4;10t", replies);
    }

    [Fact]
    public void Modes_that_would_change_the_terminal_are_recorded_not_passed()
    {
        var proxy = Pane();

        var (console, _) = Run(proxy, $"{E}[?1000h{E}[?1006h{E}[?1004h{E}[?9001h{E}[?1h{E}[?2004h{E}[?25l");

        Assert.Equal(string.Empty, console);
        Assert.True(proxy.WantsMouse);
        Assert.True(proxy.WantsFocus);
        Assert.True(proxy.ApplicationCursorKeys);
        Assert.True(proxy.BracketedPaste);
        Assert.False(proxy.CursorVisible);
    }

    [Fact]
    public void The_alternate_screen_is_the_pane()
    {
        var proxy = Pane();

        var (console, _) = Run(proxy, $"{E}[?1049h");

        Assert.DoesNotContain("1049", console, StringComparison.Ordinal);
        Assert.Contains($"{E}[9;21H{E}[10X", console, StringComparison.Ordinal);
        Assert.True(proxy.AlternateScreen);
    }

    [Fact]
    public void Unknown_sequences_are_dropped()
    {
        var proxy = Pane();

        var (console, _) = Run(proxy, $"{E}P1$r{E}\\{E}]777;notify;x{E}\\{E}[5i{E}#8a");

        Assert.Equal("a", console);
    }

    [Fact]
    public void The_rendition_is_replayed_after_the_ui_drew()
    {
        var proxy = Pane();
        Run(proxy, $"{E}[1m{E}[38;5;202m{E}[0;4m");

        var begin = Begin(proxy);

        Assert.Contains($"{E}[0m{E}[4m", begin, StringComparison.Ordinal);
        Assert.DoesNotContain("38;5;202", begin, StringComparison.Ordinal);
    }

    [Fact]
    public void Progress_reports_are_read_not_passed()
    {
        var proxy = Pane();
        var changes = 0;
        proxy.Changed += (_, _) => changes++;

        var (console, _) = Run(proxy, $"{E}]9;4;1;42{E}\\");

        Assert.Equal(string.Empty, console);
        Assert.Equal(ProgressState.Normal, proxy.Progress);
        Assert.Equal(42, proxy.ProgressPercent);
        Assert.Equal(1, changes);

        Run(proxy, $"{E}]9;4;0\a");
        Assert.Equal(ProgressState.Hidden, proxy.Progress);
    }

    [Fact]
    public void The_title_is_kept_for_the_frame()
    {
        var proxy = Pane();

        var (console, _) = Run(proxy, $"{E}]0;vim README.md\a");

        Assert.Equal(string.Empty, console);
        Assert.Equal("vim README.md", proxy.Title);
    }

    [Fact]
    public void Hyperlinks_pass_through()
    {
        var (console, _) = Run(Pane(), $"{E}]8;;https://example.com\aX{E}]8;;\a");

        Assert.Equal($"{E}]8;;https://example.com{E}\\X{E}]8;;{E}\\", console);
    }

    [Fact]
    public void A_hyperlink_cut_short_does_not_swallow_the_next_lines()
    {
        var proxy = Pane();

        var (console, _) = Run(proxy, $"a{E}]8;;C:\\some\\long\\pa\r\nnext");

        Assert.EndsWith("next", console, StringComparison.Ordinal);
        Assert.DoesNotContain("long", console, StringComparison.Ordinal);
        Assert.Equal((2, 5), proxy.Cursor);
    }

    [Fact]
    public void A_sequence_split_between_reads_is_carried_over()
    {
        var proxy = Pane();

        var first = Run(proxy, $"{E}[2;").Console;
        var second = Run(proxy, "3H").Console;

        Assert.Equal(string.Empty, first);
        Assert.Equal($"{E}[7;23H", second);
    }

    [Fact]
    public void Wide_characters_count_two_cells()
    {
        var proxy = Pane();

        Run(proxy, "a中");

        Assert.Equal((1, 4), proxy.Cursor);
    }

    [Fact]
    public void Mouse_reports_are_moved_into_the_viewport_only_when_asked_for()
    {
        var proxy = Pane();
        var program = new ArrayBufferWriter<byte>();
        Assert.False(proxy.Input($"{E}[<0;23;7M", program));   // not asked for: dropped

        Run(proxy, $"{E}[?1000h{E}[?1006h");
        Assert.True(proxy.Input($"{E}[<0;23;7M", program));
        Assert.False(proxy.Input($"{E}[<0;5;7M", program));    // outside the pane

        Assert.Equal($"{E}[<0;3;2M", Encoding.UTF8.GetString(program.WrittenSpan));
    }

    [Fact]
    public void The_wheel_is_a_report_when_asked_for_arrows_on_the_alternate_screen_and_nothing_at_a_prompt()
    {
        const int terminalRow = 6, terminalColumn = 22;          // inside Pane(): its row 2, column 3 (1-based)
        const int wheelUpCode = 64, viewportRow = 2, viewportColumn = 3;
        string Sent(ViewportProxy proxy, MouseAction action)
        {
            var program = new ArrayBufferWriter<byte>();
            proxy.Wheel(new MouseInput(action, MouseButton.None, terminalRow, terminalColumn), program);
            return Encoding.UTF8.GetString(program.WrittenSpan);
        }

        var prompt = Pane();
        Assert.Equal(string.Empty, Sent(prompt, MouseAction.WheelUp)); // a prompt on the main screen: nothing to scroll for it

        var fullScreen = Pane();
        Run(fullScreen, $"{E}[?1049h");
        Assert.Equal($"{E}[A", Sent(fullScreen, MouseAction.WheelUp));   // alternate scroll: Up
        Assert.Equal($"{E}[B", Sent(fullScreen, MouseAction.WheelDown)); // and Down

        var withMouse = Pane();
        Run(withMouse, $"{E}[?1049h{E}[?1000h{E}[?1006h");
        Assert.Equal($"{E}[<{wheelUpCode};{viewportColumn};{viewportRow}M", Sent(withMouse, MouseAction.WheelUp));
    }

    [Fact]
    public void Cursor_keys_follow_the_programs_mode()
    {
        var proxy = Pane();
        var program = new ArrayBufferWriter<byte>();
        Run(proxy, $"{E}[?1h");

        proxy.Input($"{E}[A", program);

        Assert.Equal($"{E}OA", Encoding.UTF8.GetString(program.WrittenSpan));
    }

    [Fact]
    public void Input_is_split_into_keys_and_sequences()
    {
        Assert.Equal(["a", $"{E}[24~", $"{E}[<0;1;2M", $"{E}OP", $"{E}x", E], ViewportProxy.InputTokens($"a{E}[24~{E}[<0;1;2M{E}OP{E}x{E}"));
    }

    /// <summary>
    /// What a keystroke brings back through a multiplexer's pane: an echo, a
    /// prompt redrawn with colours, the same title, a saved cursor, a link,
    /// a query. Once seen, drawing it allocates nothing, so no garbage
    /// collection stalls the echo of the next key.
    /// </summary>
    [Fact]
    public void Drawing_a_prompt_through_the_pane_allocates_nothing()
    {
        const int rounds = 1000;
        const string title = "pwsh: ~/src", link = "8;;https://example.com/";
        var proxy = Pane();
        var console = new ArrayBufferWriter<byte>();
        var replies = new ArrayBufferWriter<byte>();
        var prompt = Encoding.UTF8.GetBytes(
            $"{E}[?25l{E}[2K\r{E}[38;2;1;2;3mPS{E}[0m> git あ─{E}[1;32mx{E}]0;{title}\a{E}7{E}[H{E}]{link}{E}\\here{E}]8;;{E}\\{E}8" +
            $"{E}[3@{E}[2P{E}[K{E}[6n{E}[?1h{E}[3 q{E}(0q{E}(B\r\n{E}[?25h");

        void Frame()
        {
            console.ResetWrittenCount();
            replies.ResetWrittenCount();
            proxy.Begin(console);
            proxy.Output(prompt, console, replies);
            proxy.End(console, focused: true);
        }

        Frame();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < rounds; i++)
        {
            Frame();
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.Equal(title, proxy.Title);
    }
}
