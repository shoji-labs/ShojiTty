using System.Threading.Channels;

namespace ShojiTty.Controls;

/// <summary>
/// The one thread that owns the element tree: only it may change elements,
/// move focus, dispatch input or render. Other threads (the input reader,
/// asynchronous loads, timers) post work to it.
/// </summary>
/// <remarks>
/// <para>
/// While <see cref="Run"/> is pumping, the thread's
/// <see cref="SynchronizationContext"/> posts back to this queue, so code
/// that awaits on the UI thread continues on the UI thread.
/// </para>
/// <para>
/// After each batch of queued work, <see cref="Idle"/> is raised once: the
/// place to render, so many events produce one frame.
/// </para>
/// <para>
/// Unlike transaction nesting (which follows logical flow), thread identity
/// is exactly the right test here: a UI thread is one real, dedicated thread.
/// </para>
/// </remarks>
public sealed class UiThread
{
    private readonly Channel<Action> _queue = Channel.CreateUnbounded<Action>();
    private readonly int _ownerThreadId;
    private volatile bool _exitRequested;

    /// <summary>Makes the calling thread a UI thread; call <see cref="Run"/> on it to start pumping.</summary>
    public UiThread()
    {
        _ownerThreadId = Environment.CurrentManagedThreadId;
    }

    /// <summary>Raised on the UI thread after each batch of work (render here).</summary>
    public event EventHandler? Idle;

    /// <summary>Whether the caller is on this UI thread.</summary>
    public bool CheckAccess() => Environment.CurrentManagedThreadId == _ownerThreadId;

    /// <summary>Throws if the caller is not on this UI thread.</summary>
    public void VerifyAccess()
    {
        if (!CheckAccess())
        {
            throw new InvalidOperationException(
                "The element tree belongs to the UI thread; post this work to it (UiThread.Post or InvokeAsync).");
        }
    }

    /// <summary>Queues work to run on the UI thread. Callable from any thread.</summary>
    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        _queue.Writer.TryWrite(action);
    }

    /// <summary>Runs work on the UI thread and completes when it has run (with its exception, if any).</summary>
    public Task InvokeAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return InvokeAsync(() =>
        {
            action();
            return true;
        });
    }

    /// <summary>Runs work on the UI thread and returns its result.</summary>
    public Task<T> InvokeAsync<T>(Func<T> func)
    {
        ArgumentNullException.ThrowIfNull(func);
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            try
            {
                done.SetResult(func());
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        });
        return done.Task;
    }

    /// <summary>Asks <see cref="Run"/> to return after the work already queued.</summary>
    public void Exit() => Post(() => _exitRequested = true);

    /// <summary>
    /// Pumps work on this thread until <see cref="Exit"/> or cancellation.
    /// Must be called on the thread that created the UiThread. An exception
    /// thrown by posted work ends the loop and is rethrown here: a broken UI
    /// must fail loudly, not keep drawing.
    /// </summary>
    public void Run(CancellationToken cancellationToken = default)
    {
        VerifyAccess();
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new UiSynchronizationContext(this));
        try
        {
            _exitRequested = false;
            while (!_exitRequested)
            {
                try
                {
                    // Blocks this thread (it is the UI thread; nothing else should run on it).
                    _queue.Reader.WaitToReadAsync(cancellationToken).AsTask().GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                while (!_exitRequested && _queue.Reader.TryRead(out var next))
                {
                    next();
                }

                Idle?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    /// <summary>
    /// Pumps work on this thread, from inside work it is already running,
    /// until <paramref name="task"/> completes (or <see cref="Exit"/>, which
    /// then also ends the outer <see cref="Run"/>). The UI stays alive while
    /// something on the UI thread waits: in session mode the UI thread is the
    /// pipeline thread, and a command run there (an editor started by
    /// <c>ef</c>) blocks it until the program ends. Like WPF's
    /// <c>PushFrame</c>; <see cref="Idle"/> still follows each batch.
    /// </summary>
    public void RunUntil(Task task)
    {
        ArgumentNullException.ThrowIfNull(task);
        VerifyAccess();
        _ = task.ContinueWith(_ => Post(() => { }), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        while (!task.IsCompleted && !_exitRequested)
        {
            _queue.Reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult();
            while (!_exitRequested && _queue.Reader.TryRead(out var next))
            {
                next();
            }

            Idle?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Runs the work queued so far, then <see cref="Idle"/>, and returns: a
    /// long piece of UI work (a command producing output) keeps the UI
    /// responsive by calling it now and then. Work queued meanwhile waits for
    /// the next call.
    /// </summary>
    public void Pump()
    {
        VerifyAccess();
        var pending = _queue.Reader.Count;
        for (var i = 0; i < pending && !_exitRequested && _queue.Reader.TryRead(out var next); i++)
        {
            next();
        }

        Idle?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Starts a new dedicated UI thread and returns once it is pumping.</summary>
    public static UiThread Start(string name = "PwrZTree UI")
    {
        UiThread? created = null;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            created = new UiThread();
            ready.Set();
            created.Run();
        })
        { IsBackground = true, Name = name };
        thread.Start();
        ready.Wait();
        return created!;
    }

    private sealed class UiSynchronizationContext(UiThread ui) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => ui.Post(() => d(state));

        public override void Send(SendOrPostCallback d, object? state)
        {
            if (ui.CheckAccess())
            {
                d(state);
            }
            else
            {
                ui.InvokeAsync(() => d(state)).GetAwaiter().GetResult();
            }
        }

        public override SynchronizationContext CreateCopy() => this;
    }
}
