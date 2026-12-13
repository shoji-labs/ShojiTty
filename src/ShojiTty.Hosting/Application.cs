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
/// every way out. What is drawn on the terminal is its <see cref="View"/>.
/// </para>
/// </remarks>
public sealed class Application : IDisposable
{
    // A resize comes in steps, and the terminal may rearrange its screen
    // after a frame: once the size has held this many polls, all is drawn again.
    private const int SettlePolls = 3;

    private readonly ApplicationOptions _options;
    private readonly Func<TerminalSize> _windowSize;
    private readonly CancellationTokenSource _stop = new();
    private int _settlePolls;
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

        _windowSize = _options.WindowSize ?? (() => new TerminalSize(Console.WindowWidth, Console.WindowHeight));
        Ui = new UiThread();
        View = new TerminalView(Ui, _options, _windowSize());
        View.Closed += OnTerminalClosed;
    }

    /// <summary>The terminal and what is drawn on it.</summary>
    public TerminalView View { get; }

    /// <summary>The terminal: its transactions, session scopes, queries and progress indicator.</summary>
    public Terminal.Terminal Terminal => View.Terminal;

    /// <summary>The UI thread: post work to it from any thread.</summary>
    public UiThread Ui { get; }

    /// <summary>The screen: the root of the elements drawn.</summary>
    public Screen Screen => View.Screen;

    /// <summary>What the last frame drew, cell by cell (what is on screen but the parts others draw: a program's pane, a picture).</summary>
    public Surface Frame => View.Frame;

    /// <summary>The terminal's size now.</summary>
    public TerminalSize Size => View.Size;

    /// <summary>What the terminal answered it can do, once <see cref="Run"/> asked.</summary>
    public TerminalCapabilities Capabilities => View.Capabilities;

    /// <summary>Cancelled when the application stops: work of its own can stop with it.</summary>
    public CancellationToken Stopping => _stop.Token;

    /// <summary>
    /// Where each input event goes, on the input thread, for what cannot wait
    /// for the UI thread (feeding a prompt, stopping a command); null: each is
    /// dispatched on the UI thread (<see cref="Dispatch"/>), as a handler does
    /// with what it leaves.
    /// </summary>
    public Func<InputEvent, Task>? InputHandler
    {
        get => View.InputHandler;
        set => View.InputHandler = value;
    }

    /// <summary>
    /// Taken around sending each frame (null: nothing): a lock shared with
    /// another writer of the terminal, which must not draw meanwhile.
    /// </summary>
    public Func<IDisposable?>? PresentScope
    {
        get => View.PresentScope;
        set => View.PresentScope = value;
    }

    /// <summary>Before each frame's layout, on the UI thread: the elements take what the models say now.</summary>
    public event EventHandler? Rendering
    {
        add => View.Rendering += value;
        remove => View.Rendering -= value;
    }

    /// <summary>After each frame's layout, before it is drawn: what follows the elements' places and sizes.</summary>
    public event EventHandler? Arranged
    {
        add => View.Arranged += value;
        remove => View.Arranged -= value;
    }

    /// <summary>After each frame is sent (before the write that ends it).</summary>
    public event EventHandler? Rendered
    {
        add => View.Rendered += value;
        remove => View.Rendered -= value;
    }

    /// <summary>The window's size changed; the terminal, the screen and the surface have the new one.</summary>
    public event EventHandler<TerminalSize>? Resized
    {
        add => View.Resized += value;
        remove => View.Resized -= value;
    }

    /// <summary>The whole screen is about to be erased and drawn again (<see cref="Repaint"/>).</summary>
    public event EventHandler? Repainting
    {
        add => View.Repainting += value;
        remove => View.Repainting -= value;
    }

    /// <summary>The whole screen was drawn again: what the renderer does not draw (a program's pane) is drawn now.</summary>
    public event EventHandler? Repainted
    {
        add => View.Repainted += value;
        remove => View.Repainted -= value;
    }

    /// <summary>
    /// Whether the terminal's cursor shows (a prompt is reading). The mouse is
    /// never turned off and on for it: the terminal forgets a drag whose
    /// button is held meanwhile (a press that moved the focus off a prompt,
    /// starting a border drag).
    /// </summary>
    public bool CursorVisible
    {
        get => View.CursorVisible;
        set => View.CursorVisible = value;
    }

    /// <summary>
    /// Takes the screen and runs the UI on this thread until <see cref="Exit"/>,
    /// or until the terminal goes away (its window was closed).
    /// </summary>
    public void Run()
    {
        Ui.VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);

        View.TakeScreen();

        // What the terminal can do, asked before the input thread reads: the answers arrive as input.
        View.DetectCapabilitiesAsync().GetAwaiter().GetResult();

        Ui.Idle += OnIdle;
        using var poll = new Timer(_ => Ui.Post(FollowWindowSize), null, _options.SizePollInterval, _options.SizePollInterval);
        View.StartReading();
        Ui.Post(() => { }); // the first frame
        try
        {
            Ui.Run();
        }
        finally
        {
            Ui.Idle -= OnIdle;
            _stop.Cancel();
            View.StopReading();
        }
    }

    /// <summary>Ends <see cref="Run"/>, from any thread.</summary>
    public void Exit() => Ui.Exit();

    /// <summary>Dispatches an input event on the UI thread, from any thread.</summary>
    public void Dispatch(InputEvent input) => View.Dispatch(input);

    /// <summary>Draws a frame now (on the UI thread), rather than when the current work ends.</summary>
    public void DrawFrame() => View.DrawFrame();

    /// <summary>Sends every cell with the next frame, not only the ones that changed (the terminal's screen is not known).</summary>
    public void Invalidate() => View.Invalidate();

    /// <summary>
    /// The whole screen again: erased (what the new frame leaves blank must
    /// not keep what the terminal had), then every cell drawn.
    /// </summary>
    public void Repaint() => View.Repaint();

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stop.Cancel();
        View.Dispose();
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

    private void OnIdle(object? sender, EventArgs e) => View.DrawFrame();

    // The terminal is gone (its window was closed): the application ends
    // too, instead of running on unseen.
    private void OnTerminalClosed(object? sender, EventArgs e) => Ui.Exit();

    // The window's size, polled: a change is taken at once, and once it has
    // held for a few polls the whole screen is drawn again.
    private void FollowWindowSize()
    {
        if (_disposed)
        {
            return;
        }

        var now = _windowSize();
        if (now == View.Size || now.Width <= 0 || now.Height <= 0)
        {
            if (_settlePolls > 0 && --_settlePolls == 0)
            {
                View.Repaint();
            }

            return;
        }

        _settlePolls = SettlePolls;
        View.Resize(now);
    }
}
