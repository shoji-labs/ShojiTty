using System.Buffers;
using System.Text;

namespace ShojiTty.Terminal.Tests;

// A program's output can hold broken sequences (a formatter cutting a
// coloured, hyperlinked name with "…" in the middle of its escapes). The
// proxy must read them as a terminal does, or its cursor drifts from the
// program's and every later row lands in the wrong place.
public class MalformedSequenceTests
{
    private const char E = '\u001b';
    private const string Ellipsis = "…";
    private const int Top = 2;
    private const int Left = 30;
    private const int Rows = 10;
    private const int Columns = 40;

    private static (ViewportProxy Proxy, string Console) Run(string output)
    {
        var proxy = new ViewportProxy(Top, Left, Rows, Columns);
        var console = new ArrayBufferWriter<byte>();
        proxy.Output(Encoding.UTF8.GetBytes(output), console, new ArrayBufferWriter<byte>());
        return (proxy, Encoding.UTF8.GetString(console.WrittenSpan));
    }

    [Fact]
    public void An_escape_cut_by_a_non_ascii_character_takes_the_whole_character()
    {
        var before = "ab";
        var after = "cd";
        var (proxy, console) = Run(before + E + Ellipsis + after);

        Assert.DoesNotContain("\uFFFD", console, StringComparison.Ordinal);
        Assert.Equal((Top, Left + before.Length + after.Length), proxy.TerminalCursor);
    }

    [Fact]
    public void A_control_sequence_cut_by_a_non_ascii_character_is_dropped_to_its_final_byte()
    {
        var before = "ab";
        var swallowed = "12";
        var final = "m";
        var after = "cd";
        var (proxy, console) = Run(before + E + "[" + Ellipsis + swallowed + final + after);

        Assert.DoesNotContain(swallowed, console, StringComparison.Ordinal);
        Assert.Equal((Top, Left + before.Length + after.Length), proxy.TerminalCursor);
    }

    [Fact]
    public void A_line_break_inside_a_control_sequence_still_moves_the_cursor()
    {
        var lineBreak = "\r\n";
        var after = "x";
        var (proxy, _) = Run(E + "[" + lineBreak + "1C" + after);

        // The sequence (CUF 1) goes on after the line break, as in a terminal.
        var forward = 1;
        Assert.Equal((Top + 1, Left + forward + after.Length), proxy.TerminalCursor);
    }

    [Fact]
    public void A_c1_control_written_as_utf8_is_dropped()
    {
        var c1Csi = "\u009B";
        var before = "ab";
        var (proxy, console) = Run(before + c1Csi);

        Assert.DoesNotContain(c1Csi, console, StringComparison.Ordinal);
        Assert.Equal((Top, Left + before.Length), proxy.TerminalCursor);
    }

    [Fact]
    public void Rep_prints_the_last_character_again()
    {
        var character = "x";
        var repeats = 4;
        var (proxy, console) = Run(character + E + "[" + repeats + "b");

        Assert.Contains(new string('x', repeats + 1), console, StringComparison.Ordinal);
        Assert.Equal((Top, Left + repeats + 1), proxy.TerminalCursor);
    }

    [Fact]
    public void Forward_and_backward_tabs_move_by_tab_stops()
    {
        var tabWidth = 8;
        var forward = 2;
        var (proxy, _) = Run(E + "[" + forward + "I");
        Assert.Equal((Top, Left + (forward * tabWidth)), proxy.TerminalCursor);

        var (back, _) = Run(E + "[" + forward + "I" + E + "[Z");
        Assert.Equal((Top, Left + tabWidth), back.TerminalCursor);
    }

    [Fact]
    public void A_hyperlink_cut_short_ends_at_the_line_end()
    {
        var link = E + "]8;;C:\\Users\\some" + Ellipsis;
        var nextLine = "next";
        var (proxy, console) = Run(link + "\r\n" + nextLine);

        Assert.Contains(nextLine, console, StringComparison.Ordinal);
        Assert.Equal((Top + 1, Left + nextLine.Length), proxy.TerminalCursor);
    }
}
