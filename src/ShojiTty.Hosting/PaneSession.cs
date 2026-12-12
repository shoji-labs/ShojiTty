using System.Buffers;
using ShojiTty.Pty;
using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace ShojiTty.Hosting;

/// <summary>
/// Hosts console programs inside a <see cref="TerminalPane"/>: each on a
/// pseudo console the size of the pane's interior, its output moved into the
/// pane by a <see cref="ViewportProxy"/> inside the UI thread's
/// transactions, its input the pane's keys and mouse events. Any console
/// program runs there (vim, a shell, Claude Code), and so does any
/// application built on this framework: a composed application is
/// applications in panes (user, 2026-10-28). What surrounds each is the
/// pane's <see cref="TerminalPane.Chrome"/>.
/// </summary>
/// <remarks>
/// <see cref="Run"/> called off the UI thread (a command running on a thread
/// of its own) returns when the program ends; the UI thread draws the
/// program's output and stays free meanwhile, so the pane can be left,
/// minimised or maximised, and the rest of the UI keeps working.
/// </remarks>
public sealed class PaneSession : IDisposable
{
    private readonly Terminal.Terminal _terminal;
    private readonly UiThread _ui;
    private readonly TerminalPaneController _controller;
    private readonly ViewportProxy _proxy;
    private readonly object _inputGate = new(); // net8.0 has no Lock

    // What the pane showed recently (its VT stream, bounded): the proxy keeps
    // no copy of the screen, so a pane coming back (restored from minimised,
    // resized) replays it. ConPTY also repaints a running program on resize.
    private const int HistoryLimit = 256 * 1024;
    private readonly List<byte> _history = [];
    private PseudoConsole? _program;
    private HostedConsole? _hosted; // the console this pane shows for good (the process's own: ConsoleTakeover)
    private long _lastPump;
    private int _alternateMark = -1; // history length when the program entered its alternate screen
    private bool _alternateUsed;       // it did, and left it: restore the transcript when it ends

    /// <summary>A session drawing through <paramref name="terminal"/> into the pane <paramref name="controller"/> controls.</summary>
    public PaneSession(Terminal.Terminal terminal, UiThread ui, TerminalPaneController controller)
    {
        _terminal = terminal ?? throw new ArgumentNullException(nameof(terminal));
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        var area = Viewport();
        // Before its first layout a pane has no size yet: start at one cell; FollowBounds and Run set the real one.
        _proxy = new ViewportProxy(Math.Max(0, area.Row), Math.Max(0, area.Column), Math.Max(1, area.Height), Math.Max(1, area.Width));
        _proxy.Changed += (_, _) => ShowState();
        controller.ProgramInput += OnInput;
        // Laid out anew (moved, resized, or shown again after being hidden):
        // the pane is cleared and redrawn there, and the program follows,
        // before the frame is drawn.
        Pane.LayoutUpdated += (_, _) =>
        {
            if (Pane.IsEffectivelyVisible && !Viewport().IsEmpty)
            {
                Relayout();
            }
        };
        Pane.GotFocus += (_, _) => FocusChanged(true);
        Pane.LostFocus += (_, _) => FocusChanged(false);
    }

    /// <summary>
    /// A session in <paramref name="application"/>'s pane <paramref name="controller"/>
    /// controls: when the application draws the whole screen again (a resize),
    /// the pane is redrawn too, by its program.
    /// </summary>
    public PaneSession(Application application, TerminalPaneController controller)
        : this((application ?? throw new ArgumentNullException(nameof(application))).Terminal, application.Ui, controller)
    {
        application.Repainted += (_, _) =>
        {
            if (Pane.IsEffectivelyVisible)
            {
                Relayout();
            }
        };
    }

    /// <summary>The pane.</summary>
    public TerminalPane Pane => _controller.Pane;

    /// <summary>The pane's controller: its prefix, its keymap, and its commands for a menu (<see cref="TerminalPaneController.MenuLabels"/>).</summary>
    public TerminalPaneController Controller => _controller;

    /// <summary>Whether a program is running in the pane.</summary>
    public bool IsRunning => _program is not null;

    /// <summary>
    /// Shows <paramref name="console"/> in the pane from now on: whatever is
    /// written on it (by this process when it is on it, by the programs it
    /// started there) is drawn here, and the pane's keys are typed into it.
    /// The console takes the pane's size, now and whenever it changes. On the
    /// UI thread.
    /// </summary>
    public void Host(HostedConsole console)
    {
        ArgumentNullException.ThrowIfNull(console);
        _ui.VerifyAccess();
        if (_hosted is not null)
        {
            throw new InvalidOperationException("This pane already shows a console.");
        }

        _hosted = console;
        var area = Viewport();
        _proxy.Move(area.Row, area.Column, Math.Max(1, area.Height), Math.Max(1, area.Width));
        _proxy.HorizontalMargins = area.Column > 0 || area.Width < _terminal.Size.Width;
        console.Resize(_proxy.Columns, _proxy.Rows);
        _ = Task.Factory.StartNew(() => Read(console.Output), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>
    /// Runs <paramref name="fileName"/> in the pane and returns its exit code
    /// once it ends, pumping the UI meanwhile. On the UI thread.
    /// </summary>
    /// <remarks>
    /// Off the UI thread (a command running on a thread of its own),
    /// the caller waits for the program while the UI thread draws its output;
    /// on the UI thread, the UI is pumped meanwhile.
    /// </remarks>
    public int Run(string fileName, IReadOnlyList<string> arguments, string? workingDirectory)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        ArgumentNullException.ThrowIfNull(arguments);
        if (!_ui.CheckAccess())
        {
            return RunAside(fileName, arguments, workingDirectory);
        }

        var (program, title) = Begin(fileName, arguments, workingDirectory);
        try
        {
            var reading = Task.Factory.StartNew(() => Read(program.Output), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            var exit = program.WaitForExitAsync();
            _ui.RunUntil(exit);
            if (!exit.IsCompleted)
            {
                program.Kill(); // the UI is closing: do not leave the program behind
            }

            var code = Finish(program, exit, reading);
            _ui.Pump();
            RestoreTranscript();
            return code;
        }
        finally
        {
            End(program, title);
        }
    }

    // A program run for a command on another thread: that thread waits for
    // it; everything the pane does happens on the UI thread.
    private int RunAside(string fileName, IReadOnlyList<string> arguments, string? workingDirectory)
    {
        var (program, title) = _ui.InvokeAsync(() => Begin(fileName, arguments, workingDirectory)).GetAwaiter().GetResult();
        try
        {
            var reading = Task.Factory.StartNew(() => Read(program.Output), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            var exit = program.WaitForExitAsync();
            exit.Wait();
            var code = Finish(program, exit, reading);
            _ui.InvokeAsync(RestoreTranscript).GetAwaiter().GetResult(); // after the output still queued
            return code;
        }
        finally
        {
            _ui.InvokeAsync(() => End(program, title)).GetAwaiter().GetResult();
        }
    }

    // On the UI thread: the program starts on a pseudo console the pane's size.
    private (PseudoConsole Program, string Title) Begin(string fileName, IReadOnlyList<string> arguments, string? workingDirectory)
    {
        if (_program is not null)
        {
            throw new InvalidOperationException("A program is already running in this pane.");
        }

        var title = Pane.Title;
        Pane.Title = Path.GetFileNameWithoutExtension(fileName) + (arguments.Count > 0 ? " " + Path.GetFileName(arguments[^1]) : string.Empty);
        var area = Viewport();
        _proxy.Move(area.Row, area.Column, Math.Max(1, area.Height), Math.Max(1, area.Width));
        _proxy.HorizontalMargins = area.Column > 0 || area.Width < _terminal.Size.Width;
        var program = PseudoConsole.Start(new PtyStartInfo(fileName, arguments)
        {
            Columns = _proxy.Columns,
            Rows = _proxy.Rows,
            WorkingDirectory = workingDirectory,
            InheritCursor = true, // continue below what the pane shows, as in a terminal
        });
        _program = program;
        return (program, title);
    }

    // ConPTY sends the program's last frame just after it exits, and ends its
    // output only when closed: wait a moment, close, and let the reader post
    // what is still queued before the caller writes anything else.
    private static int Finish(PseudoConsole program, Task<int> exit, Task reading)
    {
        var code = exit.Wait(TimeSpan.FromSeconds(5)) ? exit.Result : -1;
        reading.Wait(TimeSpan.FromMilliseconds(300));
        program.Dispose();
        reading.Wait(TimeSpan.FromSeconds(2));
        return code;
    }

    // A full-screen program: its screens are gone, and so is what ConPTY
    // repainted after it (its own, blank, main screen). The pane shows what
    // it showed before, as a terminal does.
    private void RestoreTranscript()
    {
        if (_alternateUsed)
        {
            _history.RemoveRange(_alternateMark, _history.Count - _alternateMark);
            ClearPane();
            Replay();
        }
    }

    private void End(PseudoConsole program, string title)
    {
        program.Dispose();
        _program = null;
        _alternateMark = -1;
        _alternateUsed = false;
        Pane.Title = title;
    }

    /// <summary>The pane's width in columns (what output is formatted for).</summary>
    public int Columns => _proxy.Columns;

    /// <summary>
    /// Writes text into the pane as a program's output would be (line breaks
    /// as CR LF, SGR colours kept): a shell's formatted output, a command
    /// line's echo. From any thread: off the UI thread (a command running on
    /// a thread of its own) it is drawn by the UI thread, in order,
    /// and a fast writer waits for the UI now and then (never the UI for it).
    /// </summary>
    public void Write(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        if (!_ui.CheckAccess())
        {
            _ui.Post(() => WriteNow(bytes, pump: false));
            if (Interlocked.Increment(ref _posted) % 64 == 0)
            {
                _ui.InvokeAsync(() => { }).GetAwaiter().GetResult(); // the queue stays short
            }

            return;
        }

        WriteNow(bytes, pump: true);
    }

    private int _posted;

    /// <summary>
    /// As <see cref="Write"/>, and from another thread returns only once the
    /// text is in the pane, so the writer can ask where the
    /// <see cref="Cursor"/> is next (PSReadLine drawing a prompt's line). The
    /// UI thread must never wait for that thread.
    /// </summary>
    public void WriteAndWait(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        if (_ui.CheckAccess())
        {
            WriteNow(bytes, pump: false);
            return;
        }

        _ui.InvokeAsync(() => WriteNow(bytes, pump: false)).GetAwaiter().GetResult();
    }

    /// <summary>Where the pane's output continues, in the pane (0-based row and column).</summary>
    public (int Row, int Column) Cursor => (_proxy.Cursor.Row - 1, _proxy.Cursor.Column - 1);

    /// <summary>The pane's height in rows.</summary>
    public int Rows => _proxy.Rows;

    private void WriteNow(byte[] bytes, bool pump)
    {
        Remember(bytes);
        if (!Drawable)
        {
            _proxy.Output(bytes, new ArrayBufferWriter<byte>(), new ArrayBufferWriter<byte>());
        }
        else
        {
            using var tx = _terminal.BeginWrite();
            tx.WritePane(_proxy, bytes, new ArrayBufferWriter<byte>(), Pane.IsFocused);
        }

        // Output arrives while the UI thread runs a command: let the UI take
        // its input and redraw now and then, so a long command (a build)
        // can be minimised, and the tree browsed, while it runs.
        var now = Environment.TickCount64;
        if (pump && now - _lastPump >= 50)
        {
            _lastPump = now;
            _ui.Pump();
        }
    }

    private void Remember(ReadOnlySpan<byte> bytes)
    {
        _history.AddRange(bytes);
        if (_history.Count > HistoryLimit)
        {
            // Keep the newest, starting at a line, so the replay starts clean.
            var cut = _history.Count - (HistoryLimit / 2);
            var newline = _history.IndexOf((byte)'\n', cut);
            _history.RemoveRange(0, newline >= 0 ? newline + 1 : cut);
        }
    }

    // The recent stream again, through the proxy: what the pane showed comes back.
    private void Replay()
    {
        if (_history.Count == 0 || !Drawable)
        {
            return;
        }

        // From a fresh state, so the stream lands where it first did; a
        // running program's state comes back with its own sequences.
        var bytes = _history.ToArray();
        _proxy.ResetState();
        using var tx = _terminal.BeginWrite();
        tx.WritePane(_proxy, bytes, new ArrayBufferWriter<byte>(), Pane.IsFocused);
    }

    /// <summary>
    /// Text something else already drew in the pane (the prompt and the
    /// typed line, drawn by PSReadLine on the console): kept in the history,
    /// so a replay shows it, but not drawn again.
    /// </summary>
    public void Note(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Remember(System.Text.Encoding.UTF8.GetBytes(text));
    }

    /// <summary>The words of the pane's latest output (about the last <paramref name="bytes"/>), for finding text in it.</summary>
    public string RecentText(int bytes = 16 * 1024)
    {
        var start = Math.Max(0, _history.Count - bytes);
        var tail = System.Text.Encoding.UTF8.GetString(_history.GetRange(start, _history.Count - start).ToArray());
        return ForeignText.ScreenWords(tail);
    }

    /// <summary>The cursor moved without the pane (0-based terminal coordinates): output continues there.</summary>
    public void Place(int terminalRow, int terminalColumn) => _proxy.Place(terminalRow, terminalColumn);

    /// <summary>Where the pane's output continues (0-based terminal coordinates).</summary>
    public (int Row, int Column) TerminalCursor => _proxy.TerminalCursor;

    /// <summary>
    /// Erases the pane, as <c>cls</c> erases a console: its history goes too
    /// (a replay would bring the old output back), and the cursor goes home.
    /// </summary>
    public void Clear()
    {
        _ui.VerifyAccess();
        _history.Clear();
        _alternateMark = -1;
        _proxy.ResetState();
        ClearPane();
    }

    /// <summary>The pane moved, was resized, minimised or restored: the program gets the new size and redraws.</summary>
    public void Relayout()
    {
        _ui.VerifyAccess();
        if (Pane.IsMinimised)
        {
            return; // keeps its size, unseen; output is tracked, not shown
        }

        var area = Viewport();
        _proxy.Move(area.Row, area.Column, Math.Max(1, area.Height), Math.Max(1, area.Width));
        _proxy.HorizontalMargins = area.Column > 0 || area.Width < _terminal.Size.Width;
        ClearPane();
        Replay();
        if (_program is { } program)
        {
            // The same size again (a restore) does not make a program
            // redraw: nudge it, since the pane keeps no copy of its screen.
            if (program.Columns == _proxy.Columns && program.Rows == _proxy.Rows && _proxy.Rows > 1)
            {
                program.Resize(_proxy.Columns, _proxy.Rows - 1);
            }

            program.Resize(_proxy.Columns, _proxy.Rows);
        }
        else if (_hosted is { } hosted)
        {
            if (hosted.Columns == _proxy.Columns && hosted.Rows == _proxy.Rows && _proxy.Rows > 1)
            {
                hosted.Resize(_proxy.Columns, _proxy.Rows - 1); // ConPTY repaints on a resize
            }

            hosted.Resize(_proxy.Columns, _proxy.Rows);
        }
    }

    /// <summary>
    /// Call after the UI laid out (each frame): when the pane's window was
    /// resized (a border dragged, a window minimised beside it), the program
    /// gets the new size and the pane is redrawn. Returns whether it changed.
    /// </summary>
    public bool FollowBounds()
    {
        var area = Viewport();
        if (Pane.IsMinimised || !Pane.IsEffectivelyVisible || area.IsEmpty
            || (area.Row == _proxy.Top && area.Column == _proxy.Left && area.Height == _proxy.Rows && area.Width == _proxy.Columns))
        {
            return false;
        }

        Relayout();
        return true;
    }

    /// <summary>Ends the running program.</summary>
    public void Kill() => _program?.Kill();

    /// <inheritdoc/>
    public void Dispose()
    {
        _controller.ProgramInput -= OnInput;
        _program?.Kill();
    }

    private Rect Viewport() => Pane.ScreenInterior;

    // Whether the pane can be drawn where the proxy thinks it is: right after
    // the terminal shrank, its last place may be outside the screen until the
    // next layout moves it (FollowBounds); its output is followed meanwhile.
    private bool Drawable =>
        !Pane.IsMinimised && Pane.IsEffectivelyVisible
        && _proxy.Top + _proxy.Rows <= _terminal.Size.Height && _proxy.Left + _proxy.Columns <= _terminal.Size.Width;

    // The reader thread: each chunk goes to the UI thread, which writes it in
    // a transaction between UI frames.
    private void Read(Stream output)
    {
        var buffer = new byte[16384];
        int read;
        while ((read = output.Read(buffer, 0, buffer.Length)) > 0)
        {
            var chunk = buffer.AsSpan(0, read).ToArray();
            _ui.Post(() => Show(chunk));
        }
    }

    private void Show(byte[] chunk)
    {
        var before = _history.Count;
        var wasAlternate = _proxy.AlternateScreen;
        Remember(chunk);
        var replies = new ArrayBufferWriter<byte>();
        if (!Drawable)
        {
            _proxy.Output(chunk, new ArrayBufferWriter<byte>(), replies); // followed, not shown
        }
        else
        {
            using var tx = _terminal.BeginWrite();
            tx.WritePane(_proxy, chunk, replies, Pane.IsFocused);
        }

        ToProgram(replies.WrittenSpan);

        // A full-screen program (vim) used the alternate screen, which in a
        // pane is the pane itself: when it leaves it, what was there before
        // comes back, as in a terminal. Its screens are dropped from the history.
        if (!wasAlternate && _proxy.AlternateScreen && _alternateMark < 0)
        {
            _alternateMark = Math.Min(before, _history.Count);
        }
        else if (wasAlternate && !_proxy.AlternateScreen && _alternateMark >= 0)
        {
            _alternateUsed = true; // restored when the program ends (ConPTY repaints after this)
        }
    }

    private void ClearPane()
    {
        if (Drawable)
        {
            using var tx = _terminal.BeginWrite();
            tx.ClearPane(_proxy, Pane.IsFocused);
        }
    }

    private void OnInput(object? sender, PaneInputEventArgs e)
    {
        var program = new ArrayBufferWriter<byte>();
        switch (e.Input)
        {
            case KeyInput key:
                _proxy.Key(key, program);
                break;
            case MouseInput { Action: MouseAction.WheelUp or MouseAction.WheelDown } wheel:
                _proxy.Wheel(wheel, program);
                break;
            case MouseInput mouse:
                _proxy.Mouse(mouse, program);
                break;
        }

        ToProgram(program.WrittenSpan);
    }

    private void FocusChanged(bool focused)
    {
        var program = new ArrayBufferWriter<byte>();
        _proxy.Focus(focused, program);
        ToProgram(program.WrittenSpan);
        if ((_program is not null || _hosted is not null) && Drawable)
        {
            // Hand the cursor over: on the program's when focused, hidden otherwise.
            using var tx = _terminal.BeginWrite();
            tx.WritePane(_proxy, ReadOnlySpan<byte>.Empty, new ArrayBufferWriter<byte>(), focused);
        }
    }

    private void ShowState()
    {
        if ((_program is not null || _hosted is not null) && _proxy.Title is { Length: > 0 } title)
        {
            Pane.Title = title; // a program's own title; text written to the pane (an echoed prompt) does not retitle it
        }

        Pane.Progress = _proxy.Progress;
        Pane.ProgressPercent = _proxy.ProgressPercent;
    }

    private void ToProgram(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty || (_program?.Input ?? _hosted?.Input) is not { } input)
        {
            return;
        }

        lock (_inputGate)
        {
            try
            {
                input.Write(bytes);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // The program is gone; its exit ends the session.
            }
        }
    }
}
