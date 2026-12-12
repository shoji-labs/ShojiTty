namespace ShojiTty.Terminal.Tests;

/// <summary>Operations: progress while running, red / orange / green when disposed.</summary>
public class OperationTests
{
    private const string Osc = "\u001b]9;4;";
    private const string Bel = "\a";

    private static (Terminal Terminal, MemoryTerminalOutput Output) Create()
    {
        var output = new MemoryTerminalOutput();
        return (new Terminal(output, new TerminalSize(80, 24)), output);
    }

    private static string P(int state, int percent) => $"{Osc}{state};{percent}{Bel}";

    [Fact]
    public void Dispose_completes_the_operation_green_and_clears_the_indicator()
    {
        var (terminal, output) = Create();
        Operation op;
        using (op = terminal.BeginOperation("Copy 3 files"))
        {
            op.Report(1, 3);
            op.Report(3, 3);
        }

        Assert.Equal(OperationOutcome.Success, op.Outcome);
        Assert.Equal([P(3, 0), P(1, 33), P(1, 100), P(0, 0)], output.FrameTexts);
    }

    [Fact]
    public void Warnings_turn_it_orange_and_the_result_stays_visible()
    {
        var (terminal, output) = Create();
        Operation op;
        using (op = terminal.BeginOperation("Copy"))
        {
            op.Report(50);
            op.Warn();                      // e.g. one file skipped
            op.Report(100);
        }

        Assert.Equal(OperationOutcome.Warning, op.Outcome);
        Assert.Equal([P(3, 0), P(1, 50), P(4, 50), P(4, 100), P(4, 100)], output.FrameTexts);
    }

    [Fact]
    public void A_failure_is_red_and_stays_until_cleared()
    {
        var (terminal, output) = Create();
        Operation op;
        using (op = terminal.BeginOperation("Delete"))
        {
            op.Report(10);
            op.Fail();
        }

        Assert.Equal(OperationOutcome.Error, op.Outcome);
        Assert.Equal(P(2, 100), output.FrameTexts.Last());

        terminal.ClearStatus();
        Assert.Equal(P(0, 0), output.FrameTexts.Last());
    }

    [Fact]
    public void An_exception_is_shown_red_by_calling_Fail()
    {
        var (terminal, _) = Create();
        Operation? op = null;
        void Work()
        {
            using (op = terminal.BeginOperation("Move"))
            {
                try
                {
                    op.Report(30);
                    throw new IOException("disk full");
                }
                catch
                {
                    op.Fail();
                    throw;
                }
            }
        }

        Assert.Throws<IOException>(Work);
        Assert.Equal(OperationOutcome.Error, op!.Outcome);
    }

    [Fact]
    public void A_cancelled_operation_is_orange()
    {
        var (terminal, _) = Create();
        Operation op;
        using (op = terminal.BeginOperation("Copy"))
        {
            op.Report(40);
            op.Cancel();                    // user pressed Esc
        }

        Assert.Equal(OperationOutcome.Warning, op.Outcome);
    }

    [Fact]
    public void Unknown_totals_show_a_busy_indicator()
    {
        var (terminal, output) = Create();
        using (var op = terminal.BeginOperation("Scan"))
        {
            op.Indeterminate();
        }

        Assert.Equal([P(3, 0), P(3, 0), P(0, 0)], output.FrameTexts);
    }

    [Fact]
    public void A_second_BeginOperation_while_one_is_active_throws()
    {
        var (terminal, output) = Create();
        using var first = terminal.BeginOperation("Copy");
        var framesBefore = output.Frames.Count;

        var ex = Assert.Throws<InvalidOperationException>(() => terminal.BeginOperation("Delete"));

        Assert.Contains("'Copy' is already in progress", ex.Message);
        Assert.Contains(nameof(OperationTests) + ".cs:", ex.Message); // where the active one started
        Assert.Same(first, terminal.CurrentOperation);
        Assert.Equal(framesBefore, output.Frames.Count);               // the indicator was not touched
    }

    [Fact]
    public void A_new_operation_can_begin_once_the_previous_one_is_disposed()
    {
        var (terminal, _) = Create();
        using (terminal.BeginOperation("Copy"))
        {
        }

        Assert.Null(terminal.CurrentOperation);
        Assert.Equal(OperationOutcome.Success, terminal.LastOutcome);
        using var second = terminal.BeginOperation("Delete");
        Assert.Same(second, terminal.CurrentOperation);
    }

    [Fact]
    public void An_operation_is_independent_of_session_scope_order()
    {
        var (terminal, _) = Create();
        var mouse = terminal.EnableMouse();
        var op = terminal.BeginOperation("Scan");
        mouse.Dispose();     // closing a session scope while the operation runs is fine
        op.Dispose();
        Assert.Equal(OperationOutcome.Success, op.Outcome);
    }

    [Fact]
    public void A_disposed_operation_cannot_report()
    {
        var (terminal, _) = Create();
        var op = terminal.BeginOperation("Copy");
        op.Dispose();
        Assert.Throws<InvalidOperationException>(() => op.Report(10));
    }

    [Fact]
    public void Disposing_the_terminal_with_an_active_operation_fails_it_and_hides_the_indicator()
    {
        var (terminal, output) = Create();
        var op = terminal.BeginOperation("Copy");
        op.Report(50);

        terminal.Dispose();

        Assert.Equal(OperationOutcome.Error, op.Outcome);
        Assert.Equal(P(0, 0), output.FrameTexts.Last());
    }

    [Fact]
    public void Disposing_the_terminal_clears_a_lingering_result()
    {
        var (terminal, output) = Create();
        using (var op = terminal.BeginOperation("Copy"))
        {
            op.Fail();
        }

        terminal.Dispose();
        Assert.Equal(P(0, 0), output.FrameTexts.Last());
    }
}
