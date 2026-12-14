using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace ShojiTty.Hosting;

/// <summary>
/// One terminal and what is drawn on it: its <see cref="Controls.Screen"/>, the
/// surface each frame is drawn into, the renderer that sends only what
/// changed, and the reader of its input. An <see cref="Application"/> has one,
/// on its console; a <see cref="HeadlessApplication"/> has one per terminal
/// attached to it, all on the same UI thread.
/// </summary>
public sealed class TerminalView : IDisposable
{
    // Windows Terminal was seen to show the frame after a picture left the
    // screen only once more output came: every cell is sent again then.
    private static readonly TimeSpan RepaintDelay = TimeSpan.FromMilliseconds(200);

    private readonly ApplicationOptions _options;
    private readonly SurfaceRenderer _renderer;
    private readonly CancellationTokenSource _stop = new();
    private Surface _surface;
    private DateTime? _repaintAt;
    private Task? _reader;

    // Session scopes, closed in the order they were last opened, newest first.
    private IDisposable? _frames;
    private IDisposable? _alternate;
    private IDisposable? _hidden;
    private IDisposable? _mouse;
    private bool _hiddenNewest; // the hidden cursor was opened after the mouse
    private bool _cursorVisible;
    private bool _disposed;

    /// <summary>
    /// A view of <paramref name="size"/> on the terminal <paramref name="options"/>
    /// name (the process's console when they name none), drawn on <paramref name="ui"/>.
    /// </summary>
    public TerminalView(UiThread ui, ApplicationOptions options, TerminalSize size)
    {
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        Ui = ui;
        Size = size;
        Terminal = new Terminal.Terminal(options.Output ?? new ConsoleTerminalOutput(), options.Input ?? new ConsoleTerminalInput(), size);
        Screen = new Screen(size.Height, size.Width, ui);
        Screen.SelectionCopied += OnSelectionCopied;
        _surface = new Surface(size.Height, size.Width);
        _renderer = new SurfaceRenderer(Terminal);
    }

    /// <summary>The UI thread the view is drawn on.</summary>
    public UiThread Ui { get; }

    /// <summary>The terminal: its transactions, session scopes, queries and progress indicator.</summary>
    public Terminal.Terminal Terminal { get; }

    /// <summary>The screen: the root of the elements drawn.</summary>
    public Screen Screen { get; }

    /// <summary>What the last frame drew, cell by cell (what is on screen but the parts others draw: a program's pane, a picture).</summary>
    public Surface Frame => _surface;

    /// <summary>The terminal's size now.</summary>
    public TerminalSize Size { get; private set; }

    /// <summary>What the terminal answered it can do, once the view was opened.</summary>
    public TerminalCapabilities Capabilities => Terminal.Capabilities;

    /// <summary>
    /// Where each input event goes, on the input thread, for what cannot wait
    /// for the UI thread (feeding a prompt, stopping a command); null: each is
    /// dispatched on the UI thread (<see cref="Dispatch"/>).
    /// </summary>
    public Func<InputEvent, Task>? InputHandler { get; set; }

    /// <summary>
    /// Taken around sending each frame (null: nothing): a lock shared with
    /// another writer of the terminal, which must not draw meanwhile.
    /// </summary>
    public Func<IDisposable?>? PresentScope { get; set; }

    /// <summary>Before each frame's layout, on the UI thread: the elements take what the models say now.</summary>
    public event EventHandler? Rendering;

    /// <summary>After each frame's layout, before it is drawn: what follows the elements' places and sizes.</summary>
    public event EventHandler? Arranged;

    /// <summary>After each frame is sent (before the write that ends it).</summary>
    public event EventHandler? Rendered;

    /// <summary>The terminal's size changed; the terminal, the screen and the surface have the new one.</summary>
    public event EventHandler<TerminalSize>? Resized;

    /// <summary>The whole screen is about to be erased and drawn again (<see cref="Repaint"/>).</summary>
    public event EventHandler? Repainting;

    /// <summary>The whole screen was drawn again: what the renderer does not draw (a program's pane) is drawn now.</summary>
    public event EventHandler? Repainted;

    /// <summary>The terminal went away (its window was closed, its client left), on the input thread.</summary>
    public event EventHandler? Closed;

    /// <summary>The terminal said what its clipboard holds, after a <see cref="WriteTransaction.RequestClipboard"/>.</summary>
    public event EventHandler<ClipboardInput>? ClipboardAnswered;

    /// <summary>The view gave its terminal's screen back and draws no more: what drew on it stops.</summary>
    public event EventHandler? Disposed;

    /// <summary>Whether the view was disposed.</summary>
    public bool IsDisposed => _disposed;

    /// <summary>
    /// Whether the terminal's cursor shows (a prompt is reading). The mouse is
    /// never turned off and on for it: the terminal forgets a drag whose
    /// button is held meanwhile (a press that moved the focus off a prompt,
    /// starting a border drag).
    /// </summary>
    public bool CursorVisible
    {
        get => _cursorVisible;
        set
        {
            Ui.VerifyAccess();
            if (value == _cursorVisible)
            {
                return;
            }

            if (_mouse is null)
            {
                throw new InvalidOperationException("The cursor is the view's once it has taken the screen.");
            }

            if (value)
            {
                // Session scopes close in reverse order: a hidden cursor opened
                // before the mouse closes after the mouse, which is opened again.
                if (_hiddenNewest)
                {
                    _hidden!.Dispose();
                }
                else
                {
                    _mouse.Dispose();
                    _hidden!.Dispose();
                    _mouse = Terminal.EnableMouse(_options.Mouse);
                }

                _hidden = null;
            }
            else
            {
                _hidden = Terminal.HideCursor(); // the mouse is not touched
                _hiddenNewest = true;
            }

            _cursorVisible = value;
        }
    }

    /// <summary>
    /// Takes the screen (the alternate screen, the cursor hidden, the mouse
    /// reported) and asks what the terminal can do, waiting for the answers.
    /// The input is read only after <see cref="StartReading"/>: the answers
    /// arrive as input, and are taken by the question.
    /// </summary>
    public void TakeScreen()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // One write to the terminal per frame: every part that draws records
        // into the terminal, and the frame sends it all at its end.
        _frames = Terminal.HoldFrames();
        _alternate = Terminal.UseAlternateScreen();
        _hidden = Terminal.HideCursor();
        _mouse = Terminal.EnableMouse(_options.Mouse);
    }

    /// <summary>Asks what the terminal can do (synchronized output, Sixel, its cell's size), before the input is read.</summary>
    public Task DetectCapabilitiesAsync() => Terminal.DetectCapabilitiesAsync(_options.CapabilityTimeout);

    /// <summary>Starts reading the terminal's input on a thread of its own, posting each event to the UI thread.</summary>
    public void StartReading() => _reader ??= Task.Run(ReadInputAsync);

    /// <summary>Stops reading the input, and raises here what a handler failed with.</summary>
    public void StopReading()
    {
        if (!_stop.IsCancellationRequested)
        {
            _stop.Cancel();
        }

        var reader = _reader;
        _reader = null; // raised once
        reader?.Wait(TimeSpan.FromSeconds(1)); // it ends with the cancellation
    }

    /// <summary>Dispatches an input event on the UI thread, from any thread.</summary>
    public void Dispatch(InputEvent input) => Ui.Post(() => Route(input));

    // The clipboard goes to whoever asked for it; anything else to the screen's elements.
    private void Route(InputEvent input)
    {
        if (input is ClipboardInput clipboard)
        {
            ClipboardAnswered?.Invoke(this, clipboard);
        }
        else
        {
            Screen.Dispatch(input);
        }
    }

    /// <summary>Draws a frame now (on the UI thread), rather than when the current work ends.</summary>
    public void DrawFrame()
    {
        Ui.VerifyAccess();
        if (_disposed)
        {
            return;
        }

        try
        {
            ComposeFrame();
        }
        finally
        {
            Terminal.Flush(); // the frame, and whatever was written since the last one, in one write
        }
    }

    /// <summary>Sends every cell with the next frame, not only the ones that changed (the terminal's screen is not known).</summary>
    public void Invalidate() => _renderer.Invalidate();

    /// <summary>
    /// The whole screen again: erased (what the new frame leaves blank must
    /// not keep what the terminal had), then every cell drawn.
    /// </summary>
    public void Repaint()
    {
        Ui.VerifyAccess();
        Repainting?.Invoke(this, EventArgs.Empty);
        using (var tx = Terminal.BeginWrite())
        {
            tx.EraseScreen();
        }

        _renderer.Invalidate();
        DrawFrame();
        Repainted?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The terminal is <paramref name="size"/> now: the terminal, the screen
    /// and the surface take it, and the whole screen is drawn again (the
    /// terminal may have reflowed or cleared what was there).
    /// </summary>
    public void Resize(TerminalSize size)
    {
        Ui.VerifyAccess();
        if (_disposed || size == Size || size.Width <= 0 || size.Height <= 0)
        {
            return;
        }

        Size = size;
        Terminal.Resize(size);
        Screen.Bounds = new Rect(0, 0, size.Height, size.Width);
        _surface = new Surface(size.Height, size.Width);
        Resized?.Invoke(this, size);
        Repaint();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopReading();

        // The screen given back, scopes newest first.
        if (_cursorVisible || !_hiddenNewest)
        {
            _mouse?.Dispose();
            _hidden?.Dispose();
        }
        else
        {
            _hidden?.Dispose();
            _mouse?.Dispose();
        }

        _alternate?.Dispose();
        _frames?.Dispose(); // the closing frames, in one write
        Terminal.Dispose();
        _stop.Dispose();
        Disposed?.Invoke(this, EventArgs.Empty);
    }

    // Copy on select, as Windows Terminal does; OSC 52 reaches the desktop over SSH too.
    private void OnSelectionCopied(object? sender, SelectionCopiedEventArgs e)
    {
        using var tx = Terminal.BeginWrite();
        tx.SetClipboard(e.Text);
    }

    private void ComposeFrame()
    {
        if (_repaintAt is { } due && DateTime.UtcNow >= due)
        {
            _repaintAt = null;
            _renderer.InvalidateCells(); // the cells again; a picture still in its place is not sent twice
        }

        var minimum = _options.MinimumSize;
        if (Size.Width < minimum.Width || Size.Height < minimum.Height)
        {
            // Too small to lay the elements out: say so, until it grows.
            _surface.Clear();
            _surface.Canvas.Write(0, 0, TextCells.Truncate($"{_options.Name} needs {minimum.Width}x{minimum.Height} (now {Size.Width}x{Size.Height})", Size.Width), Screen.Theme.Value);
            _renderer.Render(_surface);
            return;
        }

        Rendering?.Invoke(this, EventArgs.Empty);
        Screen.UpdateLayout();
        Arranged?.Invoke(this, EventArgs.Empty);
        _surface.Clear();
        Screen.Render(_surface);
        using (PresentScope?.Invoke())
        {
            _renderer.Render(_surface);
        }

        if (_renderer.PictureRemoved)
        {
            _repaintAt = DateTime.UtcNow + RepaintDelay;
        }

        Rendered?.Invoke(this, EventArgs.Empty);
    }

    private async Task ReadInputAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            bool more;
            try
            {
                more = await Terminal.WaitForInputAsync(_stop.Token);
            }
            catch (OperationCanceledException)
            {
                return; // the view was closed
            }

            if (!more)
            {
                Closed?.Invoke(this, EventArgs.Empty);
                return;
            }

            while (Terminal.TryReadInput(out var input))
            {
                if (InputHandler is { } handler)
                {
                    await handler(input);
                }
                else
                {
                    Dispatch(input);
                }
            }
        }
    }
}
