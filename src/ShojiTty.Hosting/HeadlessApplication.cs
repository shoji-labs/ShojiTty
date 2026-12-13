using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace ShojiTty.Hosting;

/// <summary>
/// An application with no console of its own, serving the terminals that
/// attach to it: one UI thread, started here, and one <see cref="TerminalView"/>
/// per terminal, each at the size its host gives it. A server that keeps
/// sessions for clients that come and go (wmux, as tmux does) runs one, and
/// each client's terminal is a view of it.
/// </summary>
/// <remarks>
/// A frame is drawn on every view when a batch of UI work ends
/// (<see cref="UiThread.Idle"/>). Work and data from other threads (a
/// program's output, a client's message) reach the UI thread through
/// <see cref="UiThread.Post"/>.
/// </remarks>
public sealed class HeadlessApplication : IDisposable
{
    private readonly List<TerminalView> _views = [];
    private readonly CancellationTokenSource _stop = new();
    private readonly Thread _thread;
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _disposed;

    /// <summary>Starts the application on a UI thread of its own, named <paramref name="name"/>, and returns once it runs.</summary>
    public HeadlessApplication(string name = "ShojiTty UI")
    {
        UiThread? ui = null;
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            ui = new UiThread();
            ui.Idle += OnIdle;
            ready.Set();
            try
            {
                ui.Run();
            }
            finally
            {
                CloseViews();
                _ended.TrySetResult();
            }
        })
        { IsBackground = true, Name = name };
        _thread.Start();
        ready.Wait();
        Ui = ui!;
    }

    /// <summary>The UI thread: post work to it from any thread.</summary>
    public UiThread Ui { get; }

    /// <summary>The views attached now (read on the UI thread).</summary>
    public IReadOnlyList<TerminalView> Views => _views;

    /// <summary>Cancelled when the application stops: work of its own can stop with it.</summary>
    public CancellationToken Stopping => _stop.Token;

    /// <summary>Completes when the UI thread has ended and every view was closed.</summary>
    public Task Ended => _ended.Task;

    /// <summary>A view was attached, on the UI thread, before its first frame: put its elements on its screen.</summary>
    public event EventHandler<TerminalView>? Attached;

    /// <summary>A view was detached (its terminal went away, or <see cref="Detach"/>), on the UI thread, after it gave the screen back.</summary>
    public event EventHandler<TerminalView>? Detached;

    /// <summary>
    /// Attaches a terminal of <paramref name="size"/>, whose frames go to
    /// <paramref name="output"/> and whose keys and mouse come from
    /// <paramref name="input"/>, from any thread. The view takes the screen,
    /// asks what the terminal can do, and then reads its input; it is
    /// detached when that input ends.
    /// </summary>
    public Task<TerminalView> AttachAsync(ITerminalOutput output, ITerminalInput input, TerminalSize size, ApplicationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(input);
        var viewOptions = (options ?? new ApplicationOptions()) with { Output = output, Input = input };
        return Ui.InvokeAsync(async () =>
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var view = new TerminalView(Ui, viewOptions, size);
            view.Closed += OnViewClosed;
            view.TakeScreen();
            await view.DetectCapabilitiesAsync(); // the answers arrive as input: read only after
            view.StartReading();
            _views.Add(view);
            Attached?.Invoke(this, view);
            view.DrawFrame();
            return view;
        }).Unwrap();
    }

    /// <summary>Detaches a view on the UI thread: it gives its terminal's screen back.</summary>
    public void Detach(TerminalView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        Ui.VerifyAccess();
        if (!_views.Remove(view))
        {
            return;
        }

        view.Closed -= OnViewClosed;
        view.Dispose();
        Detached?.Invoke(this, view);
    }

    /// <summary>Stops the UI thread, from any thread; every view gives its screen back.</summary>
    public void Exit()
    {
        if (!_stop.IsCancellationRequested)
        {
            _stop.Cancel();
        }

        Ui.Exit();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Exit();
        if (Environment.CurrentManagedThreadId != _thread.ManagedThreadId)
        {
            _thread.Join(TimeSpan.FromSeconds(5));
        }

        _stop.Dispose();
    }

    private void OnIdle(object? sender, EventArgs e)
    {
        foreach (var view in _views)
        {
            view.DrawFrame();
        }
    }

    // On the input thread of the view whose terminal went away.
    private void OnViewClosed(object? sender, EventArgs e) =>
        Ui.Post(() => Detach((TerminalView)sender!));

    private void CloseViews()
    {
        foreach (var view in _views.ToList())
        {
            Detach(view);
        }
    }
}
