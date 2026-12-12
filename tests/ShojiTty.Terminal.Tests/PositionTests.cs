namespace ShojiTty.Terminal.Tests;

/// <summary>PushPosition: go somewhere, draw, come back.</summary>
public class PositionTests
{
    private const string Csi = "\u001b[";

    private static (Terminal Terminal, MemoryTerminalOutput Output) Create()
    {
        var output = new MemoryTerminalOutput();
        return (new Terminal(output, new TerminalSize(20, 10)), output);
    }

    [Fact]
    public void PushPosition_moves_there_and_returns_on_dispose()
    {
        var (terminal, output) = Create();
        using (var tx = terminal.BeginWrite())
        {
            tx.MoveTo(5, 2);
            tx.Write("out");                    // output cursor now at 5,5
            using (tx.PushPosition(0, 12))      // draw a clock in the corner
            {
                tx.Write("12:00:00");
            }

            Assert.Equal(new CellPosition(5, 5), tx.Cursor);
            tx.Write("put");
        }

        Assert.Equal($"{Csi}6;3Hout{Csi}1;13H12:00:00{Csi}6;6Hput", output.Text);
    }

    [Fact]
    public void Parameterless_PushPosition_remembers_and_returns()
    {
        var (terminal, output) = Create();
        using (var tx = terminal.BeginWrite())
        {
            tx.MoveTo(3, 3);
            using (tx.PushPosition())
            {
                tx.MoveTo(9, 0);
                tx.Write("status");
            }

            Assert.Equal(new CellPosition(3, 3), tx.Cursor);
        }

        Assert.EndsWith($"{Csi}4;4H", output.Text);
    }

    [Fact]
    public void Returning_to_where_the_cursor_already_is_emits_nothing()
    {
        var (terminal, output) = Create();
        using (var tx = terminal.BeginWrite())
        {
            tx.MoveTo(2, 2);
            using (tx.PushPosition())
            {
            }
        }

        Assert.Equal($"{Csi}3;3H", output.Text);
    }

    [Fact]
    public void A_pending_wrap_is_dropped_on_return_and_the_model_says_so()
    {
        var (terminal, _) = Create();
        using var tx = terminal.BeginWrite();
        tx.MoveTo(0, 19);
        tx.Write("x");                          // last column: wrap pending
        using (tx.PushPosition(5, 0))
        {
            tx.Write("y");
        }

        tx.Write("z");                          // overwrites the last column, no wrap
        Assert.Equal(new CellPosition(0, 19), tx.Cursor);
    }

    [Fact]
    public void An_unreturned_position_is_an_unclosed_scope()
    {
        var (terminal, _) = Create();
        var tx = terminal.BeginWrite();
        tx.PushPosition(1, 1);
        var ex = Assert.Throws<UnclosedScopeException>(tx.Dispose);
        Assert.StartsWith("PushPosition opened in", ex.OpenScopes[0]);
    }
}
