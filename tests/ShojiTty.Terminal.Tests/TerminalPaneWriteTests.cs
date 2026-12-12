using System.Buffers;
using System.Text;

namespace ShojiTty.Terminal.Tests;

/// <summary>How a terminal pane's program output shares the screen with the UI's frames.</summary>
public class TerminalPaneWriteTests
{
    private const string E = "\u001b";

    private static (Terminal Terminal, MemoryTerminalOutput Output, SurfaceRenderer Renderer) Create(int height, int width)
    {
        var output = new MemoryTerminalOutput();
        var terminal = new Terminal(output, new TerminalSize(width, height));
        return (terminal, output, new SurfaceRenderer(terminal));
    }

    [Fact]
    public void The_renderer_never_draws_reserved_cells_and_repaints_them_once_released()
    {
        var (_, output, renderer) = Create(3, 10);
        Surface Frame(bool reserved)
        {
            var s = new Surface(3, 10);
            s.Canvas.Write(1, 0, "ab");
            s.Canvas.Write(1, 7, "yz");
            if (reserved)
            {
                s.Canvas.Reserve(new Rect(1, 2, 1, 5));   // the pane's interior, between "ab" and "yz"
            }
            else
            {
                s.Canvas.Write(1, 2, "CDEFG");
            }

            return s;
        }

        renderer.Render(Frame(reserved: true));
        Assert.Contains("ab", output.Text, StringComparison.Ordinal);
        Assert.Contains("yz", output.Text, StringComparison.Ordinal);
        Assert.DoesNotContain($"{E}[2;3H", output.Text, StringComparison.Ordinal);   // nothing written into the pane

        output.Clear();
        renderer.Render(Frame(reserved: true));
        Assert.Equal(string.Empty, output.Text.Replace($"{E}[?25l", "", StringComparison.Ordinal).Replace($"{E}[?25h", "", StringComparison.Ordinal).Replace($"{E}[1;1H", "", StringComparison.Ordinal));

        output.Clear();
        renderer.Render(Frame(reserved: false));
        Assert.Contains("CDEFG", output.Text, StringComparison.Ordinal);   // released: the surface owns it again
    }

    [Fact]
    public void Pane_output_is_written_in_the_transaction_and_the_model_follows_the_cursor()
    {
        var (terminal, output, _) = Create(10, 30);
        var proxy = new ViewportProxy(top: 2, left: 5, rows: 4, columns: 10) { HorizontalMargins = true };
        var replies = new ArrayBufferWriter<byte>();

        using (var tx = terminal.BeginWrite())
        {
            tx.WritePane(proxy, Encoding.UTF8.GetBytes($"{E}[2;3Hhi{E}[6n"), replies, focused: true);
        }

        var frame = Assert.Single(output.FrameTexts);
        Assert.Contains($"{E}[4;8Hhi", frame, StringComparison.Ordinal);
        Assert.Contains($"{E}[3;6r", frame, StringComparison.Ordinal);       // the pane's margins while it writes
        Assert.EndsWith($"{E}[4;10H", frame, StringComparison.Ordinal);       // then the cursor on the program's
        Assert.Equal(new CellPosition(3, 9), terminal.Cursor);
        Assert.Equal($"{E}[2;5R", Encoding.UTF8.GetString(replies.WrittenSpan));
    }

    [Theory]
    [InlineData(KeyCode.Character, 'x', KeyModifiers.None, "x")]
    [InlineData(KeyCode.Character, 'c', KeyModifiers.Control, "\u0003")]
    [InlineData(KeyCode.Character, 'f', KeyModifiers.Alt, "\u001bf")]
    [InlineData(KeyCode.Escape, '\0', KeyModifiers.None, "\u001b")]
    [InlineData(KeyCode.Enter, '\0', KeyModifiers.None, "\r")]
    [InlineData(KeyCode.Tab, '\0', KeyModifiers.Shift, "\u001b[Z")]
    [InlineData(KeyCode.Backspace, '\0', KeyModifiers.None, "\u007f")]
    [InlineData(KeyCode.Up, '\0', KeyModifiers.None, "\u001b[A")]
    [InlineData(KeyCode.Right, '\0', KeyModifiers.Control, "\u001b[1;5C")]
    [InlineData(KeyCode.PageDown, '\0', KeyModifiers.None, "\u001b[6~")]
    [InlineData(KeyCode.F1, '\0', KeyModifiers.None, "\u001bOP")]
    [InlineData(KeyCode.F12, '\0', KeyModifiers.Shift, "\u001b[24;2~")]
    public void Keys_are_encoded_back_to_what_a_terminal_sends(KeyCode key, char character, KeyModifiers modifiers, string expected)
    {
        var program = new ArrayBufferWriter<byte>();

        new ViewportProxy(0, 0, 4, 10).Key(new KeyInput(key, character, modifiers), program);

        Assert.Equal(expected, Encoding.UTF8.GetString(program.WrittenSpan));
    }

    [Fact]
    public void Cursor_keys_follow_application_mode_and_mouse_events_land_in_the_viewport()
    {
        var proxy = new ViewportProxy(top: 2, left: 5, rows: 4, columns: 10);
        var program = new ArrayBufferWriter<byte>();
        proxy.Output(Encoding.UTF8.GetBytes($"{E}[?1h{E}[?1000h{E}[?1006h"), new ArrayBufferWriter<byte>(), new ArrayBufferWriter<byte>());

        proxy.Key(new KeyInput(KeyCode.Up), program);
        Assert.True(proxy.Mouse(new MouseInput(MouseAction.Press, MouseButton.Left, Row: 3, Column: 7), program));
        Assert.False(proxy.Mouse(new MouseInput(MouseAction.Press, MouseButton.Left, Row: 0, Column: 0), program));

        Assert.Equal($"{E}OA{E}[<0;3;2M", Encoding.UTF8.GetString(program.WrittenSpan));
    }
}
