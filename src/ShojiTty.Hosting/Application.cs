using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace ShojiTty.Hosting;

/// <summary>
/// A full-screen console application: the terminal, the UI thread, a
/// <see cref="Controls.Screen"/> to put elements on, and the loop that keeps
/// them on the terminal (user, 2026-10-28: "a re-usable Application class",
/// for PwrZTree and for programs of their own, a task manager first).
/// </summary>
/// <remarks>
/// <para>
/// Three threads, as in PwrZTree: the input thread reads and parses, and
/// posts each event to the UI thread (<see cref="InputHandler"/> decides
/// first, for what cannot wait for it); the UI thread, the one that made the
/// application and calls <see cref="Run"/>, dispatches, lays out and draws;
/// work of the application's own runs elsewhere and posts back
/// (<see cref="UiThread.Post"/>, or <c>await</c> on the UI thread).
/// </para>
/// <para>
/// A frame is drawn when a batch of UI work ends (<see cref="UiThread.Idle"/>):
/// <see cref="Rendering"/> (update the elements from the models), layout,
/// <see cref="Arranged"/>, the screen drawn into a surface, only the cells
/// that changed sent, <see cref="Rendered"/>; all of it, and whatever else
/// was written meanwhile, in one write to the terminal.
/// </para>
/// <para>
/// <see cref="Run"/> takes the screen (the alternate screen, the cursor
/// hidden, the mouse reported) and <see cref="Dispose"/> gives it back, on
/// every way out.
/// </para>
/// </remarks>
public sealed class Application : IDisposable
{
    // Windows Terminal was seen to show the frame after a picture left the
    // screen only once more output came: every cell is sent again then.
    private static readonly TimeSpan RepaintDelay = TimeSpan.FromMilliseconds(200);

    // A resize comes in steps, and the terminal may rearrange its screen
    // after a frame: once the size has held this many polls, all is drawn again.
    private const int SettlePolls = 3;

    private readonly ApplicationOptions _options;
    private readonly Func<TerminalSize> _windowSize;
    private readonly SurfaceRenderer _renderer;
    private readonly CancellationTokenSource _stop = new();
    private Surface _surface;
    private DateTime? _repaintAt;
    private int _settlePolls;

    // Session scopes, closed in the order they were last opened, newest first.
    private IDisposable? _frames;
    private IDisposable? _alternate;
    private IDisposable? _hidden;
    private IDisposable? _mouse;
    private bool _hiddenNewest; // the hidden cursor was opened after the mouse
    private bool _cursorVisible;
    private bool _disposed;

    /// <summary>
    /// An application on the terminal <paramref name="options"/> name (the
    /// process's console by default), owned by this thread: the one that
    /// calls <see cref="Run"/>.
    /// </summary>
    public Application(ApplicationOptions? options = null)
    {
        _options = options ?? new ApplicationOptions();
        if (MissingConsole(_options) is { } missing)
        {
            throw new InvalidOperationException($"{_options.Name} needs a terminal: {missing}.");
        }

        _windowSize =_options.WindowSize ?? (() => new TerminalSize(Console.WindowWidth, Console.WindowHeight));
        Size = _windowSize();
        Terminal = new Terminal.Terminal(_options.Output ?? new ConsoleTerminalOutput(), _options.Input ?? new ConsoleTerminalInput(), Size);
        Ui = new UiThread();
        Screen = new Screen(Size.Height, Size.Width, Ui);
        Screen.SelectionCopied += OnSelectionCopied;
        _surface = new Surface(Size.Height, Size.Width);
        _renderer = new SurfaceRenderer(Terminal);
    }

    // Copy on select, as Windows Terminal does; OSC 52 reaches the desktop over SSH too.
    private void OnSelectionCopied(object? sender, SelectionCopiedEventArgs e)
    {
        using var tx = Terminal.BeginWrite();
        tx.SetClipboard(e.Text);
    }

    /// <summary>The terminal: its transactions, session scopes, queries and progress indicator.</summary>
    public Terminal.Terminal Terminal { get; }

    /// <summary>The UI thread: post work to it from any thread.</summary>
    public UiThread Ui { get; }

    /// <summary>The screen: the root of the elements drawn.</summary>
    public Screen Screen { get; }

    /// <summary>What the last frame drew, cell by cell (what is on screen but the parts others draw: a program's pane, a picture).</summary>
    public Surface Frame => _surface;

    /// <summary>The terminal's size now.</summary>
    public TerminalSize Size { get; private set; }

    /// <summary>What the terminal answered it can do, once <see cref="Run"/> asked.</summary>
    public TerminalCapabilities Capabilities => Terminal.Capabilities;

    /// <summary>Cancelled when the application stops: work of its own can stop with it.</summary>
    public CancellationToken Stopping => _stop.Token;

    /// <summary>
    /// Where each input event goes, on the input thread, for what cannot wait
    /// for the UI thread (feeding a prompt, stopping a command); null: each is
    /// dispatched on the UI thread (<see cref="Dispatch"/>), as a handler does
    /// with what it leaves.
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

    /// <summary>The window's size changed; the terminal, the screen and the surface have the new one.</summary>
    public event EventHandler<TerminalSize>? Resized;

    /// <summary>The whole screen is about to be erased and drawn again (<see cref="Repaint"/>).</summary>
    public event EventHandler? Repainting;

    /// <summary>The whole screen was drawn again: what the renderer does not draw (a program's pane) is drawn now.</summary>
    public event EventHandler? Repainted;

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
                throw new InvalidOperationException("The cursor is the application's once Run has taken the screen.");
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
    /// Takes the screen and runs the UI on this thread until <see cref="Exit"/>,
    /// or until the terminal goes away (its window was closed).
    /// </summary>
    public void Run()
    {
        Ui.VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);

        // One write to the terminal per frame: every part that draws records
        // into the terminal, and the frame sends it all at its end.
        _frames = Terminal.HoldFrames();
        _alternate = Terminal.UseAlternateScreen();
        _hidden = Terminal.HideCursor();
        _mouse = Terminal.EnableMouse(_options.Mouse);

        // What the terminal can do (synchronized output, Sixel, its cell's
        // size), asked before the input thread reads: the answers arrive as input.
        Terminal.DetectCapabilitiesAsync(_options.CapabilityTimeout).GetAwaiter().GetResult();

        Ui.Idle += OnIdle;
        using var poll = new Timer(_ => Ui.Post(FollowWindowSize), null, _options.SizePollInterval, _options.SizePollInterval);
        var reader = Task.Run(ReadInputAsync);
        Ui.Post(() => { }); // the first frame
        try
        {
            Ui.Run();
        }
        finally
        {
            Ui.Idle -= OnIdle;
            _stop.Cancel();
            reader.Wait(TimeSpan.FromSeconds(1)); // it ends with the cancellation; a handler's failure is raised here
        }
    }

    /// <summary>Ends <see cref="Run"/>, from any thread.</summary>
    public void Exit() => Ui.Exit();

    /// <summary>Dispatches an input event on the UI thread, from any thread.</summary>
    public void Dispatch(InputEvent input) => Ui.Post(() => Screen.Dispatch(input));

    /// <summary>Draws a frame now (on the UI thread), rather than when the current work ends.</summary>
    public void DrawFrame()
    {
        Ui.VerifyAccess();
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

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stop.Cancel();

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
    }

    /// <summary>
    /// Why the process's console cannot be this application's terminal (its
    /// output or input redirected: a pipe, a file, a remoting session), for
    /// what <paramref name="options"/> leave to it; null when it can.
    /// </summary>
    public static string? MissingConsole(ApplicationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Output is null && Console.IsOutputRedirected ? "its output is redirected, not a console"
            : options.Input is null && Console.IsInputRedirected ? "its input is redirected, not a console"
            : null;
    }

    private void OnIdle(object? sender, EventArgs e) => DrawFrame();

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

    // The window's size, polled: on a change the terminal, the screen and the
    // surface take it, and the whole screen is drawn again (the terminal may
    // have reflowed or cleared what was there).
    private void FollowWindowSize()
    {
        if (_disposed)
        {
            return;
        }

        var now = _windowSize();
        if (now == Size || now.Width <= 0 || now.Height <= 0)
        {
            if (_settlePolls > 0 && --_settlePolls == 0)
            {
                Repaint();
            }

            return;
        }

        _settlePolls = SettlePolls;
        Size = now;
        Terminal.Resize(now);
        Screen.Bounds = new Rect(0, 0, now.Height, now.Width);
        _surface = new Surface(now.Height, now.Width);
        Resized?.Invoke(this, now);
        Repaint();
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
                return; // Run ended
            }

            if (!more)
            {
                // The terminal is gone (its window was closed): the
                // application ends too, instead of running on unseen.
                Ui.Exit();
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
