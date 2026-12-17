using System.Text;
using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace ShojiTty.Hosting.Tests;

/// <summary>A program whose console is held elsewhere, shown in panes on several terminals, or on none.</summary>
public class RelayedProgramTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(10);
    private static readonly TimeSpan Answer = TimeSpan.FromMilliseconds(20); // nothing answers the capability queries
    private static readonly ApplicationOptions Options = new() { Name = "server", CapabilityTimeout = Answer };
    private static readonly TerminalSize Size = new(80, 24);
    private const int ProgramColumns = 40, ProgramRows = 10;

    /// <summary>The program moves to row 3, column 5 and asks where its cursor is.</summary>
    private const string WhereIsTheCursor = "\u001b[3;5H\u001b[6n";

    /// <summary>What the terminal answers it, in the program's own coordinates.</summary>
    private const string CursorAnswer = "\u001b[3;5R";

    [Fact]
    public async Task Output_is_drawn_on_every_terminal_that_shows_the_program()
    {
        const string said = "from-the-program";
        using var app = new HeadlessApplication();
        var relay = new RecordingRelay();
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, relay, ProgramColumns, ProgramRows));
        var (first, second) = (new RecordingOutput(), new RecordingOutput());
        await ShowAsync(app, program, first);
        await ShowAsync(app, program, second);

        program.Output(Encoding.UTF8.GetBytes(said));

        await UntilAsync(() => first.Text.Contains(said, StringComparison.Ordinal) && second.Text.Contains(said, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_question_is_answered_once_however_many_terminals_show_it()
    {
        using var app = new HeadlessApplication();
        var relay = new RecordingRelay();
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, relay, ProgramColumns, ProgramRows));
        await ShowAsync(app, program, new RecordingOutput());
        await ShowAsync(app, program, new RecordingOutput());

        program.Output(Encoding.ASCII.GetBytes(WhereIsTheCursor));

        await UntilAsync(() => relay.Written.Contains(CursorAnswer, StringComparison.Ordinal));
        await app.Ui.InvokeAsync(() => { }); // whatever was queued behind it
        const int once = 1;
        Assert.Equal(once, Occurrences(relay.Written, CursorAnswer));
    }

    [Fact]
    public async Task A_program_shown_nowhere_still_gets_its_answers()
    {
        using var app = new HeadlessApplication();
        var relay = new RecordingRelay();
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, relay, ProgramColumns, ProgramRows));

        program.Output(Encoding.ASCII.GetBytes(WhereIsTheCursor));

        await UntilAsync(() => relay.Written.Contains(CursorAnswer, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Output_on_the_ui_thread_is_followed_before_anything_queued_behind_it()
    {
        using var app = new HeadlessApplication();
        var relay = new RecordingRelay();
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, relay, ProgramColumns, ProgramRows));

        var answeredAtOnce = await app.Ui.InvokeAsync(() =>
        {
            program.Output(Encoding.ASCII.GetBytes(WhereIsTheCursor));
            return relay.Written.Contains(CursorAnswer, StringComparison.Ordinal);
        });

        Assert.True(answeredAtOnce, "a host's copy of the screen and the panes would drift apart");
    }

    [Fact]
    public async Task A_pane_that_starts_showing_the_program_draws_the_hosts_copy_of_its_screen()
    {
        const string remembered = "remembered-screen";
        using var app = new HeadlessApplication();
        var relay = new RecordingRelay { ScreenText = remembered };
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, relay, ProgramColumns, ProgramRows));
        var output = new RecordingOutput();

        await ShowAsync(app, program, output);

        await UntilAsync(() => output.Text.Contains(remembered, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_key_typed_in_the_focused_pane_reaches_the_program()
    {
        const char typed = 'x';
        using var app = new HeadlessApplication();
        var relay = new RecordingRelay();
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, relay, ProgramColumns, ProgramRows));
        var input = new TypedInput();
        await ShowAsync(app, program, new RecordingOutput(), input);

        input.Type(typed.ToString());

        await UntilAsync(() => relay.Written.Contains(typed, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_wheel_scrolls_back_through_the_history_the_host_keeps_no_further_than_it_goes()
    {
        const int historyRows = 4;   // less than two notches of the wheel
        using var app = new HeadlessApplication();
        var relay = new RememberingRelay { HistoryRows = historyRows };
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, relay, ProgramColumns, ProgramRows));
        var notch = program.WheelRows;
        Assert.InRange(historyRows, notch + 1, (2 * notch) - 1);
        var (output, input) = (new RecordingOutput(), new TypedInput());
        await ShowAsync(app, program, output, input);

        input.Type(Wheel(up: true));
        await UntilAsync(() => output.Text.Contains(RememberingRelay.Back + notch, StringComparison.Ordinal));

        input.Type(Wheel(up: true));
        await UntilAsync(() => output.Text.Contains(RememberingRelay.Back + historyRows, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Scrolled_back_the_pane_keeps_the_history_until_a_key_or_the_wheel_returns_to_the_program()
    {
        const string remembered = "the-screen-now", meanwhile = "written-while-scrolled";
        const char typed = 'x';
        const int historyRows = 100;
        using var app = new HeadlessApplication();
        var relay = new RememberingRelay { HistoryRows = historyRows, ScreenText = remembered };
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, relay, ProgramColumns, ProgramRows));
        var (output, input) = (new RecordingOutput(), new TypedInput());
        await ShowAsync(app, program, output, input);
        input.Type(Wheel(up: true));
        await UntilAsync(() => output.Text.Contains(RememberingRelay.Back, StringComparison.Ordinal));

        program.Output(Encoding.UTF8.GetBytes(meanwhile));
        await app.Ui.InvokeAsync(() => { }); // whatever was queued behind it
        Assert.DoesNotContain(meanwhile, output.Text, StringComparison.Ordinal);

        var drawnBefore = Occurrences(output.Text, remembered);
        input.Type(Wheel(up: false));   // back down to the bottom
        await UntilAsync(() => Occurrences(output.Text, remembered) > drawnBefore);

        input.Type(Wheel(up: true));
        var scrolledAgain = Occurrences(output.Text, RememberingRelay.Back) + 1;
        await UntilAsync(() => Occurrences(output.Text, RememberingRelay.Back) >= scrolledAgain);
        drawnBefore = Occurrences(output.Text, remembered);
        input.Type(typed.ToString());
        await UntilAsync(() => Occurrences(output.Text, remembered) > drawnBefore && relay.Written.Contains(typed, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_left_drag_selects_what_the_host_shows_and_copies_it_when_let_go()
    {
        const int dragColumns = 6;
        const string remembered = "the-screen-now";
        using var app = new HeadlessApplication();
        var relay = new SelectingRelay { ScreenText = remembered };
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, relay, ProgramColumns, ProgramRows) { MouseSelection = true });
        var (output, input) = (new RecordingOutput(), new TypedInput());
        await ShowAsync(app, program, output, input);

        input.Type(LeftButton(InsidePane, InsidePane));
        input.Type(LeftButton(InsidePane, InsidePane + dragColumns, dragged: true));
        await UntilAsync(() => output.Text.Contains(SelectingRelay.Shown, StringComparison.Ordinal));
        var selection = await app.Ui.InvokeAsync(() => relay.Selections[^1]);
        Assert.Equal(selection.Anchor.Row, selection.Focus.Row);
        Assert.Equal(dragColumns, selection.Focus.Column - selection.Anchor.Column);
        Assert.False(selection.IsBlock);

        var drawnBefore = Occurrences(output.Text, remembered);
        input.Type(LeftButton(InsidePane, InsidePane + dragColumns, released: true));
        var onTheClipboard = Convert.ToBase64String(Encoding.UTF8.GetBytes(SelectingRelay.Held));
        await UntilAsync(() => output.Text.Contains(onTheClipboard, StringComparison.Ordinal) && Occurrences(output.Text, remembered) > drawnBefore);
        Assert.DoesNotContain("\u001b[<", relay.Written, StringComparison.Ordinal); // the program heard nothing of it
    }

    [Fact]
    public async Task The_right_button_pastes_what_the_terminal_says_its_clipboard_holds()
    {
        const string clipboardRequest = "\u001b]52;c;?\u0007";
        const string firstLine = "copied elsewhere", secondLine = "and more";
        const string enter = "\r";
        using var app = new HeadlessApplication();
        var relay = new SelectingRelay();
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, relay, ProgramColumns, ProgramRows) { MouseSelection = true });
        var (output, input) = (new RecordingOutput(), new TypedInput());
        await ShowAsync(app, program, output, input);

        input.Type(RightButton(InsidePane, InsidePane));
        input.Type(RightButton(InsidePane, InsidePane, released: true));
        await UntilAsync(() => output.Text.Contains(clipboardRequest, StringComparison.Ordinal));

        var onTheClipboard = Convert.ToBase64String(Encoding.UTF8.GetBytes(firstLine + Environment.NewLine + secondLine));
        input.Type($"\u001b]52;c;{onTheClipboard}\u0007");
        await UntilAsync(() => relay.Written.Contains(firstLine + enter + secondLine, StringComparison.Ordinal));
        Assert.DoesNotContain("\u001b[<", relay.Written, StringComparison.Ordinal); // the program heard nothing of the button
    }

[Fact]
    public async Task With_a_menu_the_right_button_opens_it_with_Paste_and_the_hosts_entries()
    {
        const string clipboardRequest = "\u001b]52;c;?\u0007";
        const string copied = "copied elsewhere";
        const string pasteRest = "aste", hostLabel = "&Zoom pane", hostRest = "oom pane";
        const char pasteKey = 'p';
        using var app = new HeadlessApplication();
        var relay = new SelectingRelay();
        var zoomed = 0;
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, relay, ProgramColumns, ProgramRows)
        {
            MouseSelection = true,
            MenuItems = () => [new MenuItem(hostLabel, () => zoomed++)],
        });
        var (output, input) = (new RecordingOutput(), new TypedInput());
        await ShowAsync(app, program, output, input);

        input.Type(RightButton(InsidePane, InsidePane));
        input.Type(RightButton(InsidePane, InsidePane, released: true));
        await UntilAsync(() => output.Text.Contains(clipboardRequest, StringComparison.Ordinal));
        input.Type($"\u001b]52;c;{Convert.ToBase64String(Encoding.UTF8.GetBytes(copied))}\u0007");
        await UntilAsync(() => output.Text.Contains(pasteRest, StringComparison.Ordinal) && output.Text.Contains(hostRest, StringComparison.Ordinal));
        Assert.DoesNotContain(copied, relay.Written, StringComparison.Ordinal); // nothing pasted until Paste is chosen

        input.Type(pasteKey.ToString());
        await UntilAsync(() => relay.Written.Contains(copied, StringComparison.Ordinal));
        Assert.Equal(0, zoomed);
    }

    [Fact]
    public async Task A_terminal_that_never_says_what_its_clipboard_holds_gets_the_menu_without_Paste()
    {
        const string hostLabel = "&Zoom pane", hostRest = "oom pane", pasteRest = "aste";
        const char zoomKey = 'z';
        using var app = new HeadlessApplication();
        var relay = new SelectingRelay();
        var zoomed = 0;
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, relay, ProgramColumns, ProgramRows)
        {
            MouseSelection = true,
            MenuItems = () => [new MenuItem(hostLabel, () => zoomed++)],
        });
        var (output, input) = (new RecordingOutput(), new TypedInput());
        await ShowAsync(app, program, output, input);

        input.Type(RightButton(InsidePane, InsidePane));
        input.Type(RightButton(InsidePane, InsidePane, released: true));
        await UntilAsync(() => output.Text.Contains(hostRest, StringComparison.Ordinal));
        Assert.DoesNotContain(pasteRest, output.Text, StringComparison.Ordinal);

        input.Type(zoomKey.ToString());
        await UntilAsync(() => Volatile.Read(ref zoomed) == 1);
        Assert.DoesNotContain(zoomKey, relay.Written); // the key was the menu's, not the program's
    }

    [Fact]
    public async Task Unless_the_host_turns_selection_on_the_mouse_is_the_programs_alone()
    {
        const int dragColumns = 6;
        using var app = new HeadlessApplication();
        var relay = new SelectingRelay();
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, relay, ProgramColumns, ProgramRows));
        var (output, input) = (new RecordingOutput(), new TypedInput());
        await ShowAsync(app, program, output, input);

        input.Type(LeftButton(InsidePane, InsidePane));
        input.Type(LeftButton(InsidePane, InsidePane + dragColumns, dragged: true));
        input.Type(LeftButton(InsidePane, InsidePane + dragColumns, released: true));
        input.Type("x"); // a key behind them: once it arrives, the mouse events have been dealt with
        await UntilAsync(() => relay.Written.Contains('x', StringComparison.Ordinal));

        Assert.Empty(await app.Ui.InvokeAsync(() => relay.Selections.ToList()));
        Assert.DoesNotContain(SelectingRelay.Shown, output.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Output_goes_on_to_the_other_terminals_after_one_is_detached()
    {
        const string after = "after-the-detach";
        using var app = new HeadlessApplication();
        var relay = new RecordingRelay();
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, relay, ProgramColumns, ProgramRows));
        var (leaving, staying) = (new TypedInput(), new RecordingOutput());
        var leavingOutput = new RecordingOutput();
        await ShowAsync(app, program, leavingOutput, leaving);
        await ShowAsync(app, program, staying);
        var detached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Detached += (s, view) => detached.TrySetResult();
        leaving.End();
        await detached.Task.WaitAsync(Patience);
        var leftBehind = leavingOutput.Text;

        program.Output(Encoding.UTF8.GetBytes(after));

        await UntilAsync(() => staying.Text.Contains(after, StringComparison.Ordinal));
        Assert.Equal(leftBehind, leavingOutput.Text);
    }

    [Fact]
    public async Task A_new_size_is_passed_to_the_host()
    {
        const int columns = 60, rows = 20;
        using var app = new HeadlessApplication();
        var relay = new RecordingRelay();
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, relay, ProgramColumns, ProgramRows));

        await app.Ui.InvokeAsync(() => program.Resize(columns, rows));

        Assert.Equal([(columns, rows)], relay.Sizes);
        Assert.Equal((columns, rows), await app.Ui.InvokeAsync(() => (program.Columns, program.Rows)));
    }

    [Fact]
    public async Task A_program_kept_here_is_drawn_from_its_own_screen_not_the_hosts()
    {
        const string hosts = "the-hosts-copy", written = "written-by-the-program";
        const int historyLimit = 100;
        using var app = new HeadlessApplication();
        var relay = new RecordingRelay { ScreenText = hosts };
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, relay, ProgramColumns, ProgramRows, historyLimit));
        program.Output(Encoding.UTF8.GetBytes(written));
        await app.Ui.InvokeAsync(() => { }); // followed before the pane is shown
        var output = new RecordingOutput();

        await ShowAsync(app, program, output);

        await UntilAsync(() => output.Text.Contains(written, StringComparison.Ordinal));
        Assert.DoesNotContain(hosts, output.Text, StringComparison.Ordinal);
        Assert.Equal(written, await app.Ui.InvokeAsync(() => program.Model!.LineText(0)));
    }

    [Fact]
    public async Task A_burst_kept_here_is_drawn_once_a_frame_not_line_by_line()
    {
        const int historyLimit = 1000, burstRows = 200;
        const string echoed = "typed";
        using var app = new HeadlessApplication();
        var relay = new RecordingRelay();
        var (columns, rows) = (ProgramColumns - (2 * PaneFrame), ProgramRows - (2 * PaneFrame)); // the pane's inside
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, relay, columns, rows, historyLimit));
        var output = new RecordingOutput();
        await ShowAsync(app, program, output);
        var burst = Enumerable.Range(0, burstRows).Select(i => $"burst-{i:D3}").ToArray();

        await app.Ui.InvokeAsync(() =>
        {
            program.Output(Encoding.UTF8.GetBytes(echoed + "\r\n")); // less than a screenful: drawn at once
            program.Output(Encoding.UTF8.GetBytes(string.Join("\r\n", burst))); // past a screenful in the same frame
        });

        await UntilAsync(() => output.Text.Contains(burst[^1], StringComparison.Ordinal));
        Assert.Contains(echoed, output.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(burst[0], output.Text, StringComparison.Ordinal); // scrolled past within the frame
        const int echoedRows = 1;
        Assert.Equal(echoedRows + burstRows - rows, await app.Ui.InvokeAsync(() => program.Model!.HistoryCount)); // and still kept
    }

    [Fact]
    public async Task The_wheel_scrolls_back_through_the_history_kept_here_and_shows_how_far()
    {
        const int historyLimit = 100, extraRows = 8;
        using var app = new HeadlessApplication();
        var relay = new RecordingRelay();
        var (columns, rows) = (ProgramColumns - (2 * PaneFrame), ProgramRows - (2 * PaneFrame)); // the pane's inside
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, relay, columns, rows, historyLimit));
        var lines = Enumerable.Range(0, rows + extraRows).Select(i => $"kept-line-{i:D2}").ToArray();
        program.Output(Encoding.UTF8.GetBytes(string.Join("\r\n", lines)));
        var (output, input) = (new RecordingOutput(), new TypedInput());
        await ShowAsync(app, program, output, input);
        var notch = program.WheelRows;

        input.Type(Wheel(up: true));

        var position = $"[{notch}/{extraRows}]";
        await UntilAsync(() => output.Text.Contains(position, StringComparison.Ordinal));
        Assert.Contains(lines[extraRows - notch], output.Text, StringComparison.Ordinal); // a row that was off the screen
    }

    [Fact]
    public async Task A_left_drag_selects_the_text_kept_here_and_copies_it_when_let_go()
    {
        const int historyLimit = 100, dragColumns = 6;
        const string written = "0123456789abcdefghij";
        using var app = new HeadlessApplication();
        var relay = new RecordingRelay();
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, relay, ProgramColumns, ProgramRows, historyLimit) { MouseSelection = true });
        var (output, input) = (new RecordingOutput(), new TypedInput());
        await ShowAsync(app, program, output, input);
        program.Output(Encoding.UTF8.GetBytes(string.Join("\r\n", Enumerable.Repeat(written, ProgramRows)))); // whichever row the drag is on
        await app.Ui.InvokeAsync(() => { });

        input.Type(LeftButton(InsidePane, InsidePane));
        input.Type(LeftButton(InsidePane, InsidePane + dragColumns, dragged: true));
        input.Type(LeftButton(InsidePane, InsidePane + dragColumns, released: true));

        var firstColumn = InsidePane - 1 - PaneFrame; // 1-based, inside the pane's frame
        var selected = written[firstColumn..(firstColumn + dragColumns + 1)];
        var onTheClipboard = Convert.ToBase64String(Encoding.UTF8.GetBytes(selected));
        await UntilAsync(() => output.Text.Contains(onTheClipboard, StringComparison.Ordinal));
        Assert.DoesNotContain("\u001b[<", relay.Written, StringComparison.Ordinal); // the program heard nothing of it
    }

    [Fact]
    public async Task Copy_mode_goes_back_through_the_history_selects_lines_and_copies_them()
    {
        const int historyLimit = 100, extraRows = 8;
        const string top = "g", down = "j", lineStart = "0", select = "v", lineEnd = "$", copy = "y";
        using var app = new HeadlessApplication();
        var relay = new RecordingRelay();
        var (columns, rows) = (ProgramColumns - (2 * PaneFrame), ProgramRows - (2 * PaneFrame));
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, relay, columns, rows, historyLimit));
        var lines = Enumerable.Range(0, rows + extraRows).Select(i => $"kept-line-{i:D2}").ToArray();
        program.Output(Encoding.UTF8.GetBytes(string.Join("\r\n", lines)));
        var (output, input) = (new RecordingOutput(), new TypedInput());
        var view = await ShowAsync(app, program, output, input);

        Assert.True(await app.Ui.InvokeAsync(() => program.CopyMode(view)));
        foreach (var key in new[] { top, lineStart, select, down, lineEnd, copy })
        {
            input.Type(key);
        }

        var selected = lines[0] + "\r\n" + lines[1];
        var onTheClipboard = Convert.ToBase64String(Encoding.UTF8.GetBytes(selected));
        await UntilAsync(() => output.Text.Contains(onTheClipboard, StringComparison.Ordinal));
        Assert.Contains($"[{extraRows}/{extraRows}]", output.Text, StringComparison.Ordinal); // at the top of the history
        Assert.False(await app.Ui.InvokeAsync(() => program.IsCopying(view))); // copying ends copy mode
        Assert.Equal(string.Empty, relay.Written); // the program heard none of the keys
    }

    [Fact]
    public async Task A_selection_in_copy_mode_reaches_rows_scrolled_out_of_the_pane()
    {
        const int historyLimit = 100, extraRows = 8;
        const string top = "g", select = "v", pageDown = "\u001b[6~", lineEnd = "$", copy = "\r";
        using var app = new HeadlessApplication();
        var relay = new RecordingRelay();
        var (columns, rows) = (ProgramColumns - (2 * PaneFrame), ProgramRows - (2 * PaneFrame));
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, relay, columns, rows, historyLimit));
        var lines = Enumerable.Range(0, rows + extraRows).Select(i => $"kept-line-{i:D2}").ToArray();
        program.Output(Encoding.UTF8.GetBytes(string.Join("\r\n", lines)));
        var (output, input) = (new RecordingOutput(), new TypedInput());
        var view = await ShowAsync(app, program, output, input);

        await app.Ui.InvokeAsync(() => program.CopyMode(view));
        foreach (var key in new[] { top, select, pageDown, lineEnd, copy })
        {
            input.Type(key);
        }

        // From the history's first row to the end of the screen's first, a page down.
        var selected = string.Join("\r\n", lines[..(extraRows + 1)]);
        await UntilAsync(() => output.Text.Contains(ClipboardMark, StringComparison.Ordinal));
        Assert.Equal(selected, Clipboard(output.Text));
    }

    [Fact]
    public async Task Copy_mode_ends_on_q_and_the_keys_after_it_reach_the_program()
    {
        const int historyLimit = 100;
        const string leave = "q", typed = "x";
        using var app = new HeadlessApplication();
        var relay = new RecordingRelay();
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, relay, ProgramColumns, ProgramRows, historyLimit));
        var (output, input) = (new RecordingOutput(), new TypedInput());
        var view = await ShowAsync(app, program, output, input);

        await app.Ui.InvokeAsync(() => program.CopyMode(view));
        input.Type(leave);
        input.Type(typed);

        await UntilAsync(() => relay.Written.Contains(typed, StringComparison.Ordinal));
        Assert.DoesNotContain(leave, relay.Written, StringComparison.Ordinal);
        Assert.False(await app.Ui.InvokeAsync(() => program.IsCopying(view)));
    }

    [Fact]
    public async Task What_copy_mode_copies_is_told_to_the_host_and_pastes_back_into_the_program()
    {
        const int historyLimit = 100;
        const string shown = "buffer-text", lineStart = "0", select = "v", lineEnd = "$", copy = "y";
        using var app = new HeadlessApplication();
        var relay = new RecordingRelay();
        var (columns, rows) = (ProgramColumns - (2 * PaneFrame), ProgramRows - (2 * PaneFrame));
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, relay, columns, rows, historyLimit));
        program.Output(Encoding.UTF8.GetBytes(shown));
        var (output, input) = (new RecordingOutput(), new TypedInput());
        var view = await ShowAsync(app, program, output, input);
        string? copied = null;
        await app.Ui.InvokeAsync(() => program.Copied += (_, text) => copied = text);

        Assert.True(await app.Ui.InvokeAsync(() => program.CopyMode(view)));
        foreach (var key in new[] { lineStart, select, lineEnd, copy })
        {
            input.Type(key);
        }

        await UntilAsync(() => copied is not null);
        Assert.Equal(shown, copied);
        Assert.True(await app.Ui.InvokeAsync(() => program.Paste(view, copied!)));
        await UntilAsync(() => relay.Written.Contains(shown, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_paste_reaches_a_program_no_view_shows_bracketed_as_it_asked()
    {
        const string bracketedPasteOn = "\u001b[?2004h", pasteStart = "\u001b[200~", pasted = "pasted-text";
        using var app = new HeadlessApplication();
        var relay = new RecordingRelay();
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, relay, ProgramColumns, ProgramRows));
        program.Output(Encoding.UTF8.GetBytes(bracketedPasteOn));

        await app.Ui.InvokeAsync(() => program.Paste(pasted));

        await UntilAsync(() => relay.Written.Contains(pasted, StringComparison.Ordinal));
        Assert.Contains(pasteStart + pasted, relay.Written, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_paste_with_no_view_named_ends_copy_mode_where_the_program_is_shown()
    {
        const int historyLimit = 100;
        const string pasted = "pasted-text";
        using var app = new HeadlessApplication();
        var relay = new RecordingRelay();
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, relay, ProgramColumns, ProgramRows, historyLimit));
        var view = await ShowAsync(app, program, new RecordingOutput());
        Assert.True(await app.Ui.InvokeAsync(() => program.CopyMode(view)));

        await app.Ui.InvokeAsync(() => program.Paste(pasted));

        Assert.False(await app.Ui.InvokeAsync(() => program.IsCopying(view)));
        await UntilAsync(() => relay.Written.Contains(pasted, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Copy_mode_searches_back_through_the_history_and_moves_by_words()
    {
        const int historyLimit = 100, extraRows = 8;
        const string searchUp = "?", enter = "\r", lineStart = "0", nextWord = "w", select = "v", wordEnd = "e", copy = "y";
        const string sought = "needle", wanted = "second";
        using var app = new HeadlessApplication();
        var relay = new RecordingRelay();
        var (columns, rows) = (ProgramColumns - (2 * PaneFrame), ProgramRows - (2 * PaneFrame));
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, relay, columns, rows, historyLimit));
        var lines = Enumerable.Range(0, rows + extraRows).Select(i => i == 1 ? $"first {wanted} {sought}" : $"filler-{i:D2}").ToArray();
        program.Output(Encoding.UTF8.GetBytes(string.Join("\r\n", lines)));
        var (output, input) = (new RecordingOutput(), new TypedInput());
        var view = await ShowAsync(app, program, output, input);
        string? copied = null;
        await app.Ui.InvokeAsync(() => program.Copied += (_, text) => copied = text);

        Assert.True(await app.Ui.InvokeAsync(() => program.CopyMode(view)));
        foreach (var key in new[] { searchUp, sought, enter, lineStart, nextWord, select, wordEnd, copy })
        {
            input.Type(key);
        }

        await UntilAsync(() => copied is not null);
        Assert.Equal(wanted, copied); // the search went up into the history, w and e took the next word
    }

    [Fact]
    public async Task Without_the_history_kept_here_there_is_no_copy_mode()
    {
        using var app = new HeadlessApplication();
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, new RecordingRelay(), ProgramColumns, ProgramRows));
        var view = await ShowAsync(app, program, new RecordingOutput());

        Assert.False(await app.Ui.InvokeAsync(() => program.CopyMode(view)));
    }

    [Fact]
    public async Task A_new_size_reaches_the_screen_kept_here()
    {
        const int historyLimit = 100, columns = 60, rows = 20;
        using var app = new HeadlessApplication();
        var program = await app.Ui.InvokeAsync(() => new RelayedProgram(app.Ui, new RecordingRelay(), ProgramColumns, ProgramRows, historyLimit));

        await app.Ui.InvokeAsync(() => program.Resize(columns, rows));

        Assert.Equal((rows, columns), await app.Ui.InvokeAsync(() => (program.Model!.Rows, program.Model.Columns)));
    }

    // A terminal attached to the application, with one focused pane the program's size showing it.
    private static async Task<TerminalView> ShowAsync(HeadlessApplication app, RelayedProgram program, RecordingOutput output, TypedInput? input = null)
    {
        var view = await app.AttachAsync(output, input ?? new TypedInput(), Size, Options);
        await app.Ui.InvokeAsync(() =>
        {
            var pane = view.Screen.Add(new TerminalPane { Bounds = new Rect(0, 0, ProgramRows, ProgramColumns) });
            view.Screen.Focus.Focus(pane);
            view.Screen.UpdateLayout();
            program.Show(view, new TerminalPaneController(pane));
        });
        return view;
    }

    /// <summary>How a terminal is told what its clipboard holds (OSC 52).</summary>
    private const string ClipboardMark = "\u001b]52;c;";

    // What the last OSC 52 put on the clipboard.
    private static string Clipboard(string output)
    {
        var start = output.LastIndexOf(ClipboardMark, StringComparison.Ordinal) + ClipboardMark.Length;
        var end = output.IndexOfAny(['\u0007', '\u001b'], start);
        return Encoding.UTF8.GetString(Convert.FromBase64String(output[start..end]));
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "the condition never held");
            await Task.Delay(Poll);
        }
    }

    private static int Occurrences(string text, string part)
    {
        var count = 0;
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    // The host: what the program was sent, the sizes it was given, and its screen.
    private class RecordingRelay : IProgramRelay
    {
        private readonly StringBuilder _written = new();

        public string ScreenText { get; init; } = string.Empty;

        public List<(int Columns, int Rows)> Sizes { get; } = [];

        public string Written
        {
            get
            {
                lock (_written)
                {
                    return _written.ToString();
                }
            }
        }

        public void Write(ReadOnlySpan<byte> input)
        {
            lock (_written)
            {
                _written.Append(Encoding.UTF8.GetString(input));
            }
        }

        public void Resize(int columns, int rows) => Sizes.Add((columns, rows));

        public ReadOnlyMemory<byte> Screen() => Encoding.UTF8.GetBytes(ScreenText);
    }

    // A host that also keeps the rows that scrolled off the program's screen.
    private sealed class RememberingRelay : RecordingRelay, IProgramHistory
    {
        /// <summary>What the screen says when it is shown some rows back, followed by how many.</summary>
        public const string Back = "rows-back-";

        public int HistoryRows { get; init; }

        public ReadOnlyMemory<byte> ScreenBack(int rowsBack, out int shown)
        {
            shown = Math.Min(rowsBack, HistoryRows);
            return Encoding.UTF8.GetBytes(Back + shown);
        }
    }

    // A host that can show a selection of the program's screen, and says what it holds.
    private sealed class SelectingRelay : RecordingRelay, IProgramSelection
    {
        /// <summary>What every selection is said to hold.</summary>
        public const string Held = "the-selected-text";

        /// <summary>What the screen says while a selection is shown.</summary>
        public const string Shown = "screen-with-selection";

        public List<TextSelection> Selections { get; } = [];

        public ReadOnlyMemory<byte> ScreenSelected(int rowsBack, TextSelection selection, out string text)
        {
            Selections.Add(selection);
            text = Held;
            return Encoding.UTF8.GetBytes(Shown);
        }
    }

    /// <summary>The left button, as the terminal reports it (SGR): pressed or dragged at a cell (1-based), or released there.</summary>
    private static string LeftButton(int row, int column, bool dragged = false, bool released = false) =>
        $"\u001b[<{(dragged ? LeftDragged : LeftPressed)};{column};{row}{(released ? 'm' : 'M')}";

    private const int LeftPressed = 0;

    /// <summary>The right button pressed at a cell (1-based), or released there.</summary>
    private static string RightButton(int row, int column, bool released = false) =>
        $"\u001b[<{RightPressed};{column};{row}{(released ? 'm' : 'M')}";

    private const int RightPressed = 2;

    /// <summary>xterm adds 32 to the button of a motion report.</summary>
    private const int LeftDragged = LeftPressed + 32;

    /// <summary>One notch of the wheel inside the pane, as the terminal reports it (SGR, xterm's 1006).</summary>
    private static string Wheel(bool up) => $"\u001b[<{(up ? WheelUpButton : WheelDownButton)};{InsidePane};{InsidePane}M";

    private const int WheelUpButton = 64, WheelDownButton = 65;

    /// <summary>The cells the pane's frame takes on each side.</summary>
    private const int PaneFrame = 1;

    /// <summary>A row and a column (1-based) past the pane's frame.</summary>
    private const int InsidePane = 5;
}
