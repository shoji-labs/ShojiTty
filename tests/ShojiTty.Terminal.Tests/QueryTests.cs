using System.Diagnostics;
namespace ShojiTty.Terminal.Tests;

/// <summary>Querying the terminal, verifying the model, repairing drift.</summary>
public class QueryTests
{
    private const string E = "\u001b";

    private static (Terminal Terminal, FakeTerminalDevice Device) Create()
    {
        var device = new FakeTerminalDevice();
        return (new Terminal(device, device.Input, new TerminalSize(80, 24)), device);
    }

    [Fact]
    public async Task A_mode_query_is_answered()
    {
        var (terminal, device) = Create();
        device.AlternateScreen = true;
        Assert.Equal(ModeState.Set, await terminal.QueryModeAsync(TerminalMode.AlternateScreen));
        device.AlternateScreen = false;
        Assert.Equal(ModeState.Reset, await terminal.QueryModeAsync(TerminalMode.AlternateScreen));
    }

    [Fact]
    public async Task Queries_go_out_in_one_write_fenced_by_device_attributes()
    {
        var (terminal, device) = Create();
        await terminal.QueryStatusAsync();
        var frame = Assert.Single(device.Frames);
        Assert.EndsWith($"{E}[c", frame); // the fence is always last
        Assert.Contains($"{E}[?1049$p", frame);
        Assert.Contains($"{E}P$qr{E}\\", frame);
        Assert.Contains($"{E}[6n", frame);
    }

    [Fact]
    public async Task Status_reports_everything_answered()
    {
        var (terminal, device) = Create();
        device.Mouse = true;
        device.Region = (3, 23);
        device.Cursor = new CellPosition(10, 4);

        var s = await terminal.QueryStatusAsync();

        Assert.True(s.Answered);
        Assert.Equal(ModeState.Reset, s.AlternateScreen);
        Assert.Equal(ModeState.Set, s.MouseButtons);
        Assert.Equal(ModeState.Set, s.MouseSgr);
        Assert.Equal((3, 23), s.ScrollRegion);
        Assert.Equal(new CellPosition(10, 4), s.Cursor);
    }

    [Fact]
    public async Task Unanswered_queries_are_NoReply_without_waiting_for_the_timeout()
    {
        var (terminal, device) = Create();
        device.NoMarginReports = true;
        var started = DateTime.UtcNow;

        var s = await terminal.QueryStatusAsync(timeout: TimeSpan.FromSeconds(10));

        Assert.True(s.Answered);
        Assert.Null(s.ScrollRegion);                                    // not supported, not guessed
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5)); // the DA1 fence ended it
    }

    [Fact]
    public async Task A_silent_terminal_times_out_with_NoReply()
    {
        var (terminal, device) = Create();
        device.Silent = true;

        var s = await terminal.QueryStatusAsync(timeout: TimeSpan.FromMilliseconds(100));

        Assert.False(s.Answered);
        Assert.Equal(ModeState.NoReply, s.AlternateScreen);
        Assert.Null(s.Cursor);
    }

    [Fact]
    public async Task Verify_finds_nothing_when_the_terminal_matches_the_model()
    {
        var (terminal, device) = Create();
        using var alt = terminal.UseAlternateScreen();
        using var region = terminal.SetScrollRegion(3, 23);
        using var mouse = terminal.EnableMouse();
        device.AlternateScreen = true;
        device.Region = (3, 23);
        device.Mouse = true;

        var drift = await terminal.VerifyAsync();

        Assert.True(drift.IsEmpty, string.Join(", ", drift.Items));
    }

    [Fact]
    public async Task Verify_resynchronises_the_cursor_moved_by_foreign_output()
    {
        var (terminal, device) = Create();
        device.Cursor = new CellPosition(17, 6);   // e.g. Get-ChildItem printed here

        var drift = await terminal.VerifyAsync();

        Assert.True(drift.IsEmpty);
        Assert.Equal(new CellPosition(17, 6), terminal.Cursor);
    }

    [Fact]
    public async Task Verify_reports_what_a_full_screen_program_changed_and_Repair_restores_it()
    {
        var (terminal, device) = Create();
        using var alt = terminal.UseAlternateScreen();
        using var region = terminal.SetScrollRegion(3, 23);
        using var mouse = terminal.EnableMouse();
        device.AlternateScreen = true;
        device.Region = (3, 23);
        device.Mouse = true;

        // vim ran: it left the alternate screen, turned the mouse off, reset margins.
        device.AlternateScreen = false;
        device.Mouse = false;
        device.Region = (0, 23);

        var drift = await terminal.VerifyAsync();
        Assert.Equal(["alternate screen", "mouse reporting", "SGR mouse encoding", "scroll region"], drift.Items.Select(i => i.What));

        var invalidated = false;
        terminal.Invalidated += (_, _) => invalidated = true;
        device.Frames.Clear();
        terminal.Repair();

        Assert.True(invalidated);
        var repair = Assert.Single(device.Frames);
        Assert.StartsWith($"{E}[0m{E}[?1049h", repair);                      // attributes, then screens in order
        Assert.Contains($"{E}[4;24r", repair);
        Assert.EndsWith($"{E}[?1000h{E}[?1006h", repair);
    }

    [Fact]
    public async Task Repair_keeps_the_original_restore_values()
    {
        var (terminal, device) = Create();
        var region = terminal.SetScrollRegion(3, 23);
        terminal.Repair();
        device.Frames.Clear();

        region.Dispose();

        Assert.Equal($"{E}[r", Assert.Single(device.Frames)); // restores "no margins", not the re-applied ones
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Repair_uses_the_regions_current_position_after_Move()
    {
        var (terminal, device) = Create();
        using var region = terminal.SetScrollRegion(10, 23);
        region.Move(1, 23); // maximised
        device.Frames.Clear();

        terminal.Repair();

        Assert.Contains($"{E}[2;24r", Assert.Single(device.Frames));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Capabilities_are_detected()
    {
        var (terminal, _) = Create();
        var caps = await terminal.DetectCapabilitiesAsync();
        Assert.True(caps.Answered);
        Assert.True(caps.Sixel);
        Assert.Equal("FakeTerm 1.0", caps.Name);
        Assert.Equal((10, 20), caps.CellPixelSize);
        Assert.True(caps.SynchronizedOutput); // answered "reset" = known mode, so supported
    }

    [Fact]
    public async Task Without_input_queries_explain_what_is_missing()
    {
        var terminal = new Terminal(new MemoryTerminalOutput(), new TerminalSize(80, 24));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => terminal.QueryStatusAsync());
        Assert.Contains("ITerminalInput", ex.Message);
    }

    [Fact]
    public async Task Keys_typed_while_a_query_is_pending_still_arrive_as_keys()
    {
        var (terminal, device) = Create();
        device.Input.Push("q");
        await terminal.QueryStatusAsync();
        device.Input.Push($"{E}[A");

        Assert.True(terminal.TryReadInput(out var first));
        Assert.Equal(new KeyInput(KeyCode.Character, 'q'), first);
        Assert.True(terminal.TryReadInput(out var second));
        Assert.Equal(new KeyInput(KeyCode.Up), second);
        Assert.False(terminal.TryReadInput(out _)); // no answer leaked out as a key
    }

    [Fact]
    public void Without_a_cursor_query_a_cursor_report_is_modified_F3()
    {
        var (terminal, device) = Create();
        device.Input.Push($"{E}[1;5R");
        Assert.True(terminal.TryReadInput(out var key));
        Assert.Equal(new KeyInput(KeyCode.F3, '\0', KeyModifiers.Control), key);
    }

    [Fact]
    public async Task Lent_input_blocks_queries_and_keeps_keystrokes_for_the_command()
    {
        var (terminal, device) = Create();
        using (terminal.LendInput())
        {
            device.Input.Push("x"); // the command's keystroke: VTree must not take it
            Assert.False(terminal.TryReadInput(out _));
            await Assert.ThrowsAsync<InvalidOperationException>(() => terminal.QueryStatusAsync());
            Assert.Throws<InvalidOperationException>(() => terminal.LendInput());
        }
    }

    [Fact]
    public void A_lone_escape_becomes_the_Escape_key_after_a_quiet_period()
    {
        var (terminal, device) = Create();
        device.Input.Push(E);
        Assert.False(terminal.TryReadInput(out _));
        Thread.Sleep(50);
        device.Input.Idle();
        Assert.True(terminal.TryReadInput(out var key));
        Assert.Equal(new KeyInput(KeyCode.Escape), key);
    }

    // An input that delivers what is pushed to it, such as a relay's, never
    // says it is idle: the lone ESC is the Escape key all the same.
    [Fact]
    public void A_lone_escape_becomes_the_Escape_key_with_no_word_from_the_input_that_it_is_quiet()
    {
        var longEnough = TimeSpan.FromSeconds(2);
        var (terminal, device) = Create();
        device.Input.Push(E);

        var waited = Stopwatch.StartNew();
        KeyInput? key = null;
        while (waited.Elapsed < longEnough && key is null)
        {
            key = terminal.TryReadInput(out var read) ? read as KeyInput : null;
            Thread.Sleep(10);
        }

        Assert.Equal(new KeyInput(KeyCode.Escape), key);
    }
}
