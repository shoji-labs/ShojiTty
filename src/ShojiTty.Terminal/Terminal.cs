using System.Runtime.CompilerServices;
using System.Text;

namespace ShojiTty.Terminal;

/// <summary>What the terminal is known to support. Fill it with <see cref="Terminal.DetectCapabilitiesAsync"/>.</summary>
/// <param name="SynchronizedOutput">
/// Mode 2026: when true, each frame sent is wrapped in a synchronized
/// update so the terminal shows it only once complete.
/// </param>
public sealed record TerminalCapabilities(bool SynchronizedOutput = false)
{
    /// <summary>The terminal draws Sixel images (its device attributes include 4).</summary>
    public bool Sixel { get; init; }

    /// <summary>The terminal's name and version (XTVERSION), if it reported one.</summary>
    public string? Name { get; init; }

    /// <summary>The size of a character cell in pixels, if reported.</summary>
    public (int Width, int Height)? CellPixelSize { get; init; }

    /// <summary>Whether detection got an answer at all (false: nothing is known).</summary>
    public bool Answered { get; init; }
}

/// <summary>
/// A terminal as a device: the single writer through which all output goes,
/// as transactions, plus the session-level state that outlives a frame
/// (alternate screen, scroll region, mouse reporting, hidden cursor,
/// progress indicator).
/// </summary>
/// <remarks>
/// Session scopes close in LIFO order. <see cref="Dispose"/> closes any still
/// open, in reverse, and then resets text attributes, so every exit path
/// (normal, Ctrl-C, exception) leaves the console as it was.
/// </remarks>
public sealed partial class Terminal : IDisposable
{
    private readonly ITerminalOutput _output;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<SessionScope> _sessionScopes = [];
    // The transaction open in the current logical flow (async-aware), used to
    // detect nesting. NOT the thread id: with async code a pool thread can
    // pick up unrelated work while a transaction is open, and a thread check
    // mistakes that for nesting (found by CI on Ubuntu and Windows).
    private readonly AsyncLocal<WriteTransaction?> _currentFlow = new();
    private TerminalState _state;
    private WriteTransaction? _active;
    private readonly ITerminalInput? _inputSource;
    private readonly TerminalInput? _input;
    private SessionScope? _alternateScreen;
    private IDisposable? _inputLent;
    private bool _disposed;
    private readonly StringBuilder _pending = new(); // sent transactions not yet written (HoldFrames)
    private int _holds;

    /// <summary>Creates an output-only terminal writing to <paramref name="output"/> (no input, no queries).</summary>
    public Terminal(ITerminalOutput output, TerminalSize size, TerminalCapabilities? capabilities = null)
        : this(output, null, size, capabilities)
    {
    }

    /// <summary>
    /// Creates a terminal writing to <paramref name="output"/> and reading
    /// <paramref name="input"/>: key and mouse events, and the answers to
    /// queries.
    /// </summary>
    public Terminal(ITerminalOutput output, ITerminalInput? input, TerminalSize size, TerminalCapabilities? capabilities = null)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentOutOfRangeException.ThrowIfLessThan(size.Width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(size.Height, 1);
        _output = output;
        _state = new TerminalState { Size = size };
        Capabilities = capabilities ?? new TerminalCapabilities();
        Progress = new TerminalProgress(this);
        if (input is not null)
        {
            _inputSource = input;
            _input = new TerminalInput();
            input.Start(_input);
        }
    }

    /// <summary>A terminal on the process's console, sized to the current window, reading the keyboard.</summary>
    public static Terminal ForConsole(TerminalCapabilities? capabilities = null) =>
        new(new ConsoleTerminalOutput(), new ConsoleTerminalInput(), new TerminalSize(Console.WindowWidth, Console.WindowHeight), capabilities);

    /// <summary>What the terminal is known to support.</summary>
    public TerminalCapabilities Capabilities { get; private set; }

    /// <summary>Waits for the next key or mouse event.</summary>
    public ValueTask<InputEvent> ReadInputAsync(CancellationToken cancellationToken = default) =>
        (_input ?? throw new InvalidOperationException("This terminal has no input.")).Events.ReadAsync(cancellationToken);

    /// <summary>Waits for input: true when there is some to read, false when the terminal is gone and none will come (its window was closed).</summary>
    public ValueTask<bool> WaitForInputAsync(CancellationToken cancellationToken = default) =>
        (_input ?? throw new InvalidOperationException("This terminal has no input.")).Events.WaitToReadAsync(cancellationToken);

    /// <summary>Takes the next key or mouse event if one is waiting.</summary>
    public bool TryReadInput([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out InputEvent? input)
    {
        input = null;
        return _input is not null && _input.Events.TryRead(out input);
    }

    /// <summary>
    /// Lends the keyboard to a command until disposed: VTree stops reading
    /// input, so the command (or PSReadLine) gets every keystroke. Queries
    /// cannot run while input is lent. Throws if it is already lent.
    /// </summary>
    public IDisposable LendInput([CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_inputSource is null)
        {
            throw new InvalidOperationException("This terminal has no input to lend.");
        }

        if (_inputLent is not null)
        {
            throw new InvalidOperationException("Input is already lent.");
        }

        _inputSource.Pause();
        var lease = new InputLease(this, $"LendInput opened at {Path.GetFileName(file)}:{line}");
        _inputLent = lease;
        return lease;
    }

    internal void ReturnInput(InputLease lease)
    {
        if (ReferenceEquals(_inputLent, lease))
        {
            _inputLent = null;
            _inputSource?.Unpause();
        }
    }

    /// <summary>The terminal size.</summary>
    public TerminalSize Size => _state.Size;

    /// <summary>The cursor position as of the last frame sent.</summary>
    public CellPosition Cursor => new(_state.Row, _state.Column);

    /// <summary>
    /// Starts a transaction. Transactions are serialised: an independent
    /// operation waits until the open one ends. Starting a second one in the
    /// same logical flow (which would wait for itself forever) throws.
    /// </summary>
    /// <remarks>
    /// "Same logical flow" follows the <see cref="ExecutionContext"/>: work
    /// started from inside an open transaction (e.g. <c>Task.Run</c>) belongs
    /// to it, and would deadlock if it waited, so it throws too. Start
    /// independent writers outside the transaction, or with
    /// <see cref="ExecutionContext.SuppressFlow"/>.
    /// </remarks>
    public WriteTransaction BeginWrite()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_currentFlow.Value is { IsDisposed: false })
        {
            throw new InvalidOperationException(
                "A write transaction is already open in this logical flow; transactions cannot nest.");
        }

        _gate.Wait();
        var tx = new WriteTransaction(this, _state.Clone());
        _active = tx;
        _currentFlow.Value = tx;
        return tx;
    }

    /// <summary>
    /// Records a new window size. Re-apply scroll regions and redraw after a
    /// resize: terminals may clamp or reset margins.
    /// </summary>
    public void Resize(TerminalSize size)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var tx = BeginWrite();
        tx.State.Size = size;
        tx.State.Row = Math.Min(tx.State.Row, size.Height - 1);
        tx.State.Column = Math.Min(tx.State.Column, size.Width - 1);
        if (tx.State.ScrollBottom >= size.Height)
        {
            tx.State.ScrollTop = null; // TODO(verify): what each terminal does with margins on resize
            tx.State.ScrollBottom = null;
        }

    }

    // --- session scopes ----------------------------------------------------

    /// <summary>
    /// Switches to the alternate screen (cleared, cursor at 0,0) until
    /// disposed. A terminal has exactly one alternate screen, so this throws
    /// while it is already in use.
    /// </summary>
    public IDisposable UseAlternateScreen([CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_alternateScreen is { } current)
        {
            throw new InvalidOperationException(
                $"The alternate screen is already in use ({current.Description}); a terminal has only one. " +
                "Dispose that scope before entering it again.");
        }

        TerminalState? saved = null;
        SessionScope? scope = null;
        scope = OpenSession("UseAlternateScreen", file, line,
            open: tx =>
            {
                saved = tx.State.Clone();
                Vt.AlternateScreen(tx.Buffer, true);
                Vt.MoveTo(tx.Buffer, 0, 0);
                Vt.EraseScreen(tx.Buffer);
                // Margins are per buffer: the alternate screen starts with none.
                tx.State.AlternateScreen = true;
                tx.State.ScrollTop = tx.State.ScrollBottom = null;
                tx.State.Row = tx.State.Column = 0;
                tx.State.PendingWrap = false;
                tx.State.CursorKnown = true;
            },
            close: tx =>
            {
                // Leaving restores the main screen and the cursor (and
                // attributes) saved on entry, and the main screen's margins.
                Vt.AlternateScreen(tx.Buffer, false);
                tx.State.AlternateScreen = false;
                tx.State.Row = saved!.Row;
                tx.State.Column = saved.Column;
                tx.State.PendingWrap = false;
                tx.State.Attributes = saved.Attributes;
                tx.State.ScrollTop = saved.ScrollTop;
                tx.State.ScrollBottom = saved.ScrollBottom;
                _alternateScreen = null;
            },
            reapply: tx =>
            {
                // Back onto the alternate screen (a child may have left it);
                // the restore values saved on the original entry are kept.
                Vt.AlternateScreen(tx.Buffer, true);
                Vt.MoveTo(tx.Buffer, 0, 0);
                Vt.EraseScreen(tx.Buffer);
                tx.State.AlternateScreen = true;
                tx.State.ScrollTop = tx.State.ScrollBottom = null;
                tx.State.Row = tx.State.Column = 0;
                tx.State.PendingWrap = false;
                tx.State.CursorKnown = true;
            });
        _alternateScreen = scope;
        return scope;
    }

    /// <summary>
    /// Makes rows <paramref name="top"/>..<paramref name="bottom"/> (0-based,
    /// inclusive, at least two rows) the scrolling region until disposed.
    /// Setting margins homes the cursor to 0,0: move it afterwards.
    /// </summary>
    public ScrollRegion SetScrollRegion(int top, int bottom, [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        ValidateRegion(top, bottom);
        int? prevTop = null, prevBottom = null;
        var scope = new ScrollRegion(this, $"SetScrollRegion opened at {Path.GetFileName(file)}:{line}") { Top = top, Bottom = bottom };
        OpenSession(scope,
            open: tx =>
            {
                prevTop = tx.State.ScrollTop;
                prevBottom = tx.State.ScrollBottom;
                ApplyRegion(tx, top, bottom);
            },
            close: tx => ApplyRegion(tx, prevTop, prevBottom),
            reapply: tx => ApplyRegion(tx, scope.Top, scope.Bottom));
        return scope;
    }

    /// <summary>Turns on SGR-encoded mouse reporting until disposed.</summary>
    public IDisposable EnableMouse(MouseTracking tracking = MouseTracking.Buttons, [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        MouseTracking? previous = null;
        return OpenSession("EnableMouse", file, line,
            open: tx =>
            {
                previous = tx.State.Mouse;
                Vt.Mouse(tx.Buffer, tracking, true);
                tx.State.Mouse = tracking;
            },
            close: tx =>
            {
                Vt.Mouse(tx.Buffer, tracking, false);
                tx.State.Mouse = previous;
            },
            reapply: tx =>
            {
                Vt.Mouse(tx.Buffer, tracking, true);
                tx.State.Mouse = tracking;
            });
    }

    /// <summary>Hides the cursor for the session until disposed.</summary>
    public IDisposable HideCursor([CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        var previous = true;
        return OpenSession("HideCursor", file, line,
            open: tx =>
            {
                previous = tx.State.CursorVisible;
                Vt.CursorVisible(tx.Buffer, false);
                tx.State.CursorVisible = false;
            },
            close: tx =>
            {
                Vt.CursorVisible(tx.Buffer, previous);
                tx.State.CursorVisible = previous;
            },
            reapply: tx =>
            {
                Vt.CursorVisible(tx.Buffer, false);
                tx.State.CursorVisible = false;
            });
    }

    /// <summary>The terminal's one progress indicator (OSC 9;4); driven only through operations.</summary>
    internal TerminalProgress Progress { get; }

    /// <summary>
    /// Starts THE operation: a terminal has one progress indicator, so only
    /// one operation can be active at a time; this throws while another is.
    /// Shows a busy indicator now, progress as it is reported, and a red /
    /// orange / green result when the operation is disposed. Clears the
    /// previous operation's lingering result.
    /// </summary>
    /// <example>
    /// <code>
    /// using (var op = term.BeginOperation("Copy 120 files"))
    /// {
    ///     foreach (var (file, i) in files.Select((f, i) =&gt; (f, i)))
    ///     {
    ///         if (!TryCopy(file)) { op.Warn(); }
    ///         op.Report(i + 1, files.Count);
    ///     }
    /// }   // Dispose completes it: green and cleared, or orange / red and kept
    /// </code>
    /// </example>
    public Operation BeginOperation(string name, [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) =>
        Progress.Begin(name, file, line);

    /// <summary>The active operation, or null. There is never more than one.</summary>
    public Operation? CurrentOperation => Progress.Current;

    /// <summary>How the most recent operation ended, or null if none has.</summary>
    public OperationOutcome? LastOutcome => Progress.LastOutcome;

    /// <summary>Clears a lingering orange or red result (e.g. the user acknowledged it).</summary>
    public void ClearStatus() => Progress.ClearStatus();

    /// <summary>Runs <paramref name="draw"/> as one frame.</summary>
    internal void Send(Action<WriteTransaction> draw)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var tx = BeginWrite();
        draw(tx);
    }

    /// <summary>
    /// Closes every session scope still open, in reverse order, then resets
    /// text attributes and hides any progress indicator: the console is left
    /// as it was found.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            Volatile.Write(ref _holds, 0); // what is held goes out with the closing frame, in its one write
            using var tx = BeginWrite();
            for (var i = _sessionScopes.Count - 1; i >= 0; i--)
            {
                _sessionScopes[i].CloseInto(tx);
            }

            _sessionScopes.Clear();
            Progress.Shutdown(tx); // a running operation, or a lingering red/orange result

            if (tx.State.Attributes != TextAttributes.Defaults)
            {
                Vt.SgrResetAll(tx.Buffer); // a session boundary: the one place SGR 0 is right
                tx.State.Attributes = TextAttributes.Defaults;
            }

        }
        finally
        {
            _disposed = true;
            _inputSource?.Dispose();
            _input?.Dispose();
            (_output as IDisposable)?.Dispose();
            _gate.Dispose();
        }
    }

    // --- internals ---------------------------------------------------------

    internal void SendFrame(WriteTransaction tx)
    {
        _pending.Append(tx.Buffer);
        _state = tx.State;
        if (Volatile.Read(ref _holds) == 0)
        {
            WritePending();
        }
    }

    // What the held transactions recorded, as one write to the terminal.
    private void WritePending()
    {
        if (_pending.Length == 0)
        {
            return;
        }

        var frame = new StringBuilder(_pending.Length + 16);
        if (Capabilities.SynchronizedOutput) { Vt.SynchronizedUpdate(frame, true); }
        frame.Append(_pending);
        if (Capabilities.SynchronizedOutput) { Vt.SynchronizedUpdate(frame, false); }
        _pending.Clear();
        _output.Write(Encoding.UTF8.GetBytes(frame.ToString()));
    }

    /// <summary>
    /// Holds what transactions send until <see cref="Flush"/> (or until the
    /// last hold is disposed), so a host's frame reaches the terminal as one
    /// write however many parts drew it: the UI, a pane's output, the
    /// progress indicator, a scroll region. The model is updated per
    /// transaction as usual: it describes the screen once the held bytes are
    /// sent. Queries flush by themselves.
    /// </summary>
    public IDisposable HoldFrames()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Interlocked.Increment(ref _holds);
        return new FrameHold(this);
    }

    /// <summary>Sends what is held, in one write. Nothing to send: nothing is written.</summary>
    public void Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_currentFlow.Value is { IsDisposed: false })
        {
            throw new InvalidOperationException("Flush inside an open transaction: dispose it first, which sends or holds it.");
        }

        _gate.Wait();
        try
        {
            WritePending();
        }
        finally
        {
            _gate.Release();
        }
    }

    // Disposing the last hold sends what is held.
    private sealed class FrameHold(Terminal terminal) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (Interlocked.Decrement(ref terminal._holds) == 0 && !terminal._disposed)
            {
                terminal.Flush();
            }
        }
    }

    internal void EndTransaction(WriteTransaction tx)
    {
        if (!ReferenceEquals(_active, tx))
        {
            return;
        }

        _active = null;
        if (ReferenceEquals(_currentFlow.Value, tx))
        {
            _currentFlow.Value = null;
        }

        _gate.Release();
    }

    internal void Update(SessionScope scope, Action<WriteTransaction> change)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_sessionScopes.Contains(scope))
        {
            throw new InvalidOperationException($"'{scope.Description}' is no longer open.");
        }

        using var tx = BeginWrite();
        change(tx);
    }

    internal void CloseSession(SessionScope scope)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_sessionScopes.Count == 0 || !ReferenceEquals(_sessionScopes[^1], scope))
        {
            throw new InvalidOperationException(
                $"Session scopes must be closed in reverse order: '{scope.Description}' is not the innermost open scope" +
                (_sessionScopes.Count > 0 ? $" ('{_sessionScopes[^1].Description}' is)." : "."));
        }

        using var tx = BeginWrite();
        scope.CloseInto(tx);
        _sessionScopes.RemoveAt(_sessionScopes.Count - 1);
    }

    internal void ValidateRegion(int top, int bottom)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(top);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(bottom, Size.Height);
        if (bottom <= top)
        {
            throw new ArgumentException($"A scroll region needs at least two rows (top {top}, bottom {bottom}).");
        }
    }

    internal static void ApplyRegion(WriteTransaction tx, int? top, int? bottom)
    {
        Vt.ScrollRegion(tx.Buffer, top, bottom);
        tx.State.ScrollTop = top;
        tx.State.ScrollBottom = bottom;
        tx.State.Row = tx.State.Column = 0; // DECSTBM homes the cursor
        tx.State.CursorKnown = true;
        tx.State.PendingWrap = false;
    }

    private SessionScope OpenSession(string name, string file, int line, Action<WriteTransaction> open, Action<WriteTransaction> close, Action<WriteTransaction> reapply)
    {
        var scope = new SessionScope(this, $"{name} opened at {Path.GetFileName(file)}:{line}");
        OpenSession(scope, open, close, reapply);
        return scope;
    }

    /// <param name="scope">The scope object.</param>
    /// <param name="open">Applies the state and remembers what to restore.</param>
    /// <param name="close">Restores what was there before.</param>
    /// <param name="reapply">Re-sends the state after the terminal lost it (Repair), WITHOUT re-remembering: the restore values stay those of the original open.</param>
    private void OpenSession(SessionScope scope, Action<WriteTransaction> open, Action<WriteTransaction> close, Action<WriteTransaction> reapply)
    {
        using (var tx = BeginWrite())
        {
            open(tx);
        }

        scope.CloseAction = close;
        scope.ReapplyAction = reapply;
        _sessionScopes.Add(scope);
    }
}

/// <summary>A piece of terminal state that lives across frames, undone when disposed.</summary>
public class SessionScope : IDisposable
{
    private bool _closed;

    internal SessionScope(Terminal terminal, string description)
    {
        Terminal = terminal;
        Description = description;
    }

    /// <summary>What was opened, and where.</summary>
    public string Description { get; }

    internal Terminal Terminal { get; }

    internal Action<WriteTransaction> CloseAction { get; set; } = _ => { };

    internal Action<WriteTransaction> ReapplyAction { get; set; } = _ => { };

    internal void Reopen(WriteTransaction tx) => ReapplyAction(tx);

    internal void CloseInto(WriteTransaction tx)
    {
        CloseAction(tx);
        _closed = true;
    }

    /// <summary>Undoes the change. Session scopes close in reverse order.</summary>
    public void Dispose()
    {
        if (_closed)
        {
            return;
        }

        Terminal.CloseSession(this);
        _closed = true;
        GC.SuppressFinalize(this);
    }
}

/// <summary>An active scroll region. It can be moved (maximise, restore) while open.</summary>
public sealed class ScrollRegion : SessionScope
{
    internal ScrollRegion(Terminal terminal, string description) : base(terminal, description) { }

    /// <summary>The first row of the region (0-based).</summary>
    public int Top { get; internal set; }

    /// <summary>The last row of the region (0-based, inclusive).</summary>
    public int Bottom { get; internal set; }

    /// <summary>Moves the region (e.g. maximise or restore). Like setting it, this homes the cursor.</summary>
    public void Move(int top, int bottom)
    {
        Terminal.ValidateRegion(top, bottom);
        Terminal.Update(this, tx => Terminal.ApplyRegion(tx, top, bottom));
        Top = top;
        Bottom = bottom;
    }
}

/// <summary>Input lent to a command; disposing returns it.</summary>
internal sealed class InputLease(Terminal terminal, string description) : IDisposable
{
    public string Description { get; } = description;

    public void Dispose() => terminal.ReturnInput(this);
}
