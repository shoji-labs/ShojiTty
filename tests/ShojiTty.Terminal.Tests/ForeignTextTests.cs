namespace ShojiTty.Terminal.Tests;

/// <summary>A prompt's output: sanitized to text and SGR, split into segments, drawn as an overlay without being measured.</summary>
public class ForeignTextTests
{
    private const string Esc = "\u001b";
    private const string Csi = "\u001b[";

    // The shape of oh-my-posh's pwsh prompt (captured 2026-10-16): segments
    // separated by SGR 0, an OSC 8 link, a newline before the second line,
    // and a window title at the end.
    private static readonly string OhMyPosh =
        $"{Csi}0m{Csi}48;2;198;120;221m{Csi}38;2;255;254;249m{Esc}]8;;file:X:/src/repo{Esc}\\X:\\src\\repo{Esc}]8;;{Esc}\\ " +
        $"{Csi}0m{Csi}48;2;209;199;183m{Csi}38;2;198;120;221m\ue0b0" +
        $"{Csi}0m{Csi}48;2;209;199;183m{Csi}38;2;16;14;35m  main " +
        $"{Csi}0m{Csi}48;2;51;163;220m{Csi}38;2;209;199;183m\ue0b0" +
        $"{Csi}0m{Csi}48;2;51;163;220m{Csi}38;2;255;254;249m 0ms {Csi}0m" +
        $"\n{Csi}38;2;255;255;255m $ {Csi}0m{Esc}]0; repo\u0007";

    [Fact]
    public void Keeps_text_and_colours_and_drops_links_titles_and_the_second_line()
    {
        var text = ForeignText.FromVt(OhMyPosh);

        Assert.Equal("X:\\src\\repo \ue0b0  main \ue0b0 0ms ", text.PlainText);
        Assert.Equal(6, text.Segments().Count); // five segments and the closing reset
        Assert.Equal("  main ", text.Segments()[2].PlainText);
    }

    [Theory]
    [InlineData("\u001b[2J\u001b[1;1Hab\u001b[Kc", "abc")]            // erase and cursor moves go
    [InlineData("\n\n  \nfirst\nsecond", "first")]                    // blank lines before the prompt are skipped
    [InlineData("a\tb\u0007c", "a bc")]                               // tab to a space, BEL dropped
    [InlineData("\u001b(Bx\u001b7y\u001b[?25lz", "xyz")]               // charset, save cursor, private mode
    [InlineData("\u001bP$qr\u001b\\ok\u001b_apc\u001b\\", "ok")]       // DCS and APC strings
    [InlineData("\u009b31mred\u009d0;title\u0007", "red")]             // 8-bit CSI kept as SGR, 8-bit OSC dropped
    [InlineData("text\u001b[31", "text")]                              // an unterminated sequence ends it
    [InlineData("\u001b[31m  \u001b[0m", "")]                          // nothing visible: empty
    public void Sanitizes(string raw, string shown) => Assert.Equal(shown, ForeignText.FromVt(raw).PlainText);

    [Fact]
    public void Sgr_survives_sanitizing_and_8_bit_csi_becomes_7_bit()
    {
        var (_, output, renderer) = Create(1, 10);
        var surface = new Surface(1, 10);
        surface.Canvas.Overlay(0, 0, ForeignText.FromVt("\u009b31mred\u001b[1;2Hx"));

        renderer.Render(surface);

        Assert.Contains($"{Csi}31mredx", output.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("\u009b", output.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Equal_by_content()
    {
        Assert.Equal(ForeignText.FromVt(OhMyPosh), ForeignText.FromVt(OhMyPosh + "\nmore"));
        Assert.NotEqual(ForeignText.FromVt($"{Csi}31mx"), ForeignText.FromVt($"{Csi}32mx"));
        Assert.Equal(ForeignText.FromVt(OhMyPosh), ForeignText.Join(ForeignText.FromVt(OhMyPosh).Segments()));
    }

    [Fact]
    public void An_overlay_is_written_with_autowrap_off_then_the_row_is_repainted_from_its_clip_edge()
    {
        var (terminal, output, renderer) = Create(2, 12);
        var surface = new Surface(2, 12);
        surface.Canvas.Write(0, 0, "name");
        surface.Canvas.Write(0, 8, "|pan");                       // a neighbour right of the clip edge
        surface.Canvas.Sub(new Rect(0, 0, 1, 8)).Overlay(0, 5, ForeignText.FromVt($"{Csi}35mlonger than three"));

        renderer.Render(surface);

        var frame = Assert.Single(output.FrameTexts);
        var cells = frame.IndexOf($"{Csi}1;1Hname", StringComparison.Ordinal);
        var overlay = frame.IndexOf($"{Csi}1;6H{Csi}?7l{Csi}35mlonger than three{Csi}0m{Csi}?7h", StringComparison.Ordinal);
        var repaint = frame.IndexOf($"{Csi}1;9H|pan", StringComparison.Ordinal);
        Assert.True(cells >= 0 && overlay > cells && repaint > overlay, frame);
        Assert.Equal(["longer than three"], surface.OverlayText(0));
        Assert.Equal(new CellPosition(0, 0), terminal.Cursor);   // the cursor is put back explicitly
    }

    [Fact]
    public void An_unchanged_overlay_row_sends_nothing_and_a_changed_one_is_rewritten_whole()
    {
        var (_, output, renderer) = Create(2, 12);
        Surface Frame(string decoration, string other)
        {
            var s = new Surface(2, 12);
            s.Canvas.Write(0, 0, "name");
            s.Canvas.Overlay(0, 5, ForeignText.FromVt(decoration));
            s.Canvas.Write(1, 0, other);
            return s;
        }

        renderer.Render(Frame("main", "a"));
        output.Clear();
        renderer.Render(Frame("main", "b"));
        Assert.DoesNotContain("main", output.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("name", output.Text, StringComparison.Ordinal);

        output.Clear();
        renderer.Render(Frame("dev", "b"));
        Assert.Contains("name", output.Text, StringComparison.Ordinal);
        Assert.Contains("dev", output.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_removed_overlay_is_painted_over_by_the_row()
    {
        var (_, output, renderer) = Create(1, 12);
        var with = new Surface(1, 12);
        with.Canvas.Overlay(0, 2, ForeignText.FromVt("main"));
        renderer.Render(with);
        output.Clear();

        renderer.Render(new Surface(1, 12));

        Assert.Contains($"{Csi}1;1H            ", output.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Something_drawn_above_an_overlay_cuts_it_there()
    {
        var surface = new Surface(1, 20);
        surface.Canvas.Overlay(0, 2, ForeignText.FromVt("decoration"));
        surface.Canvas.Write(0, 6, "menu");                     // a popup drawn later

        var (_, output, renderer) = Create(1, 20);
        renderer.Render(surface);

        Assert.Contains($"{Csi}1;3H{Csi}?7ldecoration{Csi}0m{Csi}?7h{Csi}1;7Hmenu", output.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Blank_text_and_positions_outside_the_clip_draw_nothing()
    {
        var surface = new Surface(1, 10);
        var canvas = surface.Canvas.Sub(new Rect(0, 2, 1, 4));
        canvas.Overlay(0, 0, ForeignText.FromVt("   "));
        canvas.Overlay(0, 4, ForeignText.FromVt("x"));
        canvas.Overlay(0, -1, ForeignText.FromVt("x"));
        canvas.Overlay(1, 0, ForeignText.FromVt("x"));

        Assert.Empty(surface.OverlayText(0));
    }

    private static (Terminal Terminal, MemoryTerminalOutput Output, SurfaceRenderer Renderer) Create(int height, int width)
    {
        var output = new MemoryTerminalOutput();
        var terminal = new Terminal(output, new TerminalSize(width, height));
        return (terminal, output, new SurfaceRenderer(terminal));
    }

    [Fact]
    public void A_programs_stream_reads_as_its_words_with_ConPTYs_cursor_forward_as_spaces()
    {
        const string banner = "Claude Code v2.1", question = "Do you trust this folder?";
        var stream = "\u001b]0;Claude\u0007\u001b[1;5H\u001b[38;5;174mClaude\u001b[1CCode\u001b[1Cv2.1\u001b[m\r\n\u001b[3;1HDo you trust this folder?";

        var words = ForeignText.ScreenWords(stream);

        Assert.Contains(banner, words, StringComparison.Ordinal);
        Assert.Contains(question, words, StringComparison.Ordinal);
        Assert.DoesNotContain("Claude\u0007", words, StringComparison.Ordinal); // the title is not text
    }}
