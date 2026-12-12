namespace ShojiTty.Terminal.Tests;

/// <summary>BeginWrite / Dispose: one write per frame, scopes enforced, writers serialised.</summary>
public class TransactionTests
{
    // Tests spell out sequences to check the exact bytes; library code may not.
    private const string Csi = "\u001b[";

    private static (Terminal Terminal, MemoryTerminalOutput Output) Create(int width = 20, int height = 10, bool sync = false)
    {
        var output = new MemoryTerminalOutput();
        return (new Terminal(output, new TerminalSize(width, height), new TerminalCapabilities(sync)), output);
    }

    [Fact]
    public void Dispose_sends_the_whole_frame_in_a_single_write()
    {
        var (terminal, output) = Create();
        using (var tx = terminal.BeginWrite())
        {
            tx.MoveTo(2, 3);
            tx.Write("hello");
            tx.MoveTo(4, 0);
            tx.Write("world");
            Assert.Empty(output.Frames); // nothing reaches the terminal before Dispose
        }

        Assert.Single(output.Frames);
        Assert.Equal($"{Csi}3;4Hhello{Csi}5;1Hworld", output.Text);
    }

    [Fact]
    public void The_model_changes_only_when_the_frame_is_sent()
    {
        var (terminal, _) = Create();
        var tx = terminal.BeginWrite();
        tx.MoveTo(3, 7);
        Assert.Equal(new CellPosition(3, 7), tx.Cursor);
        Assert.Equal(new CellPosition(0, 0), terminal.Cursor);
        tx.Dispose();
        Assert.Equal(new CellPosition(3, 7), terminal.Cursor);
    }

    [Fact]
    public void An_empty_transaction_writes_nothing()
    {
        var (terminal, output) = Create();
        using (terminal.BeginWrite())
        {
        }

        Assert.Empty(output.Frames);
    }

    [Fact]
    public void An_exception_sends_what_was_recorded_and_the_model_matches_it()
    {
        var (terminal, output) = Create();
        void DrawThenFail()
        {
            using var tx = terminal.BeginWrite();
            tx.MoveTo(1, 1);
            tx.Write("ab");
            throw new InvalidCastException("boom");
        }

        Assert.Throws<InvalidCastException>(DrawThenFail);

        Assert.Equal($"{Csi}2;2Hab", output.Text);
        Assert.Equal(new CellPosition(1, 3), terminal.Cursor); // consistent with what was sent
    }

    [Fact]
    public void Disposing_with_an_open_scope_throws_names_it_sends_nothing_and_releases_the_terminal()
    {
        var (terminal, output) = Create();
        var tx = terminal.BeginWrite();
        tx.HideCursor();
        tx.PushStyle(new Style { Bold = true });
        tx.Write("x");

        var ex = Assert.Throws<UnclosedScopeException>(tx.Dispose);

        Assert.Empty(output.Frames);
        Assert.Equal(2, ex.OpenScopes.Count);
        Assert.StartsWith("PushStyle opened in", ex.OpenScopes[0]);   // innermost first
        Assert.StartsWith("HideCursor opened in", ex.OpenScopes[1]);
        Assert.Contains(nameof(TransactionTests) + ".cs:", ex.OpenScopes[0]);
        Assert.Equal(new CellPosition(0, 0), terminal.Cursor);

        using var next = terminal.BeginWrite(); // not deadlocked by the bug
    }

    [Fact]
    public void Scopes_must_close_in_reverse_order()
    {
        var (terminal, _) = Create();
        using var tx = terminal.BeginWrite();
        var outer = tx.HideCursor();
        var inner = tx.PushStyle(new Style { Italic = true });

        var ex = Assert.Throws<InvalidOperationException>(outer.Dispose);
        Assert.Contains("reverse order", ex.Message);

        inner.Dispose();
        outer.Dispose();
    }

    [Fact]
    public void Closed_scopes_emit_their_closing_half()
    {
        var (terminal, output) = Create();
        using (var tx = terminal.BeginWrite())
        {
            using (tx.HideCursor())
            {
                tx.Write("a");
            }
        }

        Assert.Equal($"{Csi}?25la{Csi}?25h", output.Text);
    }

    [Fact]
    public void Transactions_cannot_nest_in_one_flow()
    {
        var (terminal, _) = Create();
        using var tx = terminal.BeginWrite();
        Assert.Throws<InvalidOperationException>(() => terminal.BeginWrite());
    }

    [Fact]
    public async Task An_independent_writer_waits_until_the_open_transaction_ends()
    {
        var (terminal, output) = Create();
        var first = terminal.BeginWrite();
        first.Write("1");

        // Independent of the open transaction: started without its execution
        // context (as a timer or input thread created elsewhere would be).
        Task second;
        using (ExecutionContext.SuppressFlow())
        {
            second = Task.Run(() =>
            {
                using var tx = terminal.BeginWrite();
                tx.Write("2");
            });
        }

        await Task.Delay(100);
        Assert.False(second.IsCompleted); // blocked behind the first transaction

        first.Dispose();
        await second;

        Assert.Equal(["1", "2"], output.FrameTexts);
    }

    [Fact]
    public async Task Work_started_inside_a_transaction_cannot_wait_for_it_and_throws()
    {
        var (terminal, _) = Create();
        using var tx = terminal.BeginWrite();
        // Same logical flow: waiting here would deadlock, so it throws instead.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Task.Run(() => terminal.BeginWrite()));
    }

    [Fact]
    public async Task A_pool_thread_reused_after_await_is_not_mistaken_for_nesting()
    {
        // Regression: nesting was once detected by thread id, so an
        // independent writer that ran on the pool thread the transaction had
        // started on was rejected as "nested". Repeat to give the pool a
        // chance to reuse the thread.
        for (var i = 0; i < 50; i++)
        {
            var (terminal, output) = Create();
            var first = terminal.BeginWrite();
            Task second;
            using (ExecutionContext.SuppressFlow())
            {
                second = Task.Run(() =>
                {
                    using var t = terminal.BeginWrite();
                    t.Write("2");
                });
            }

            await Task.Yield();
            first.Write("1");
            first.Dispose();
            await second;
            Assert.Equal(["1", "2"], output.FrameTexts);
        }
    }

    [Fact]
    public void Synchronized_output_wraps_each_frame_when_supported()
    {
        var (terminal, output) = Create(sync: true);
        using (var tx = terminal.BeginWrite())
        {
            tx.Write("x");
        }

        Assert.Equal($"{Csi}?2026hx{Csi}?2026l", output.Text);
    }

    [Fact]
    public void A_disposed_transaction_cannot_be_written_to()
    {
        var (terminal, _) = Create();
        var tx = terminal.BeginWrite();
        tx.Dispose();
        Assert.Throws<ObjectDisposedException>(() => tx.Write("late"));
    }
}
