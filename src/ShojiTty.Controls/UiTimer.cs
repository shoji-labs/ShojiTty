namespace ShojiTty.Controls;

/// <summary>
/// A timer whose <see cref="Tick"/> runs on the UI thread (posted through
/// <see cref="UiThread.Post"/>), so a handler may change elements, and the
/// host draws a frame after it as after any other posted work. It runs
/// only between <see cref="Start"/> and <see cref="Stop"/>; while stopped
/// it holds no timer at all.
/// </summary>
public sealed class UiTimer : IDisposable
{
    private readonly UiThread _ui;
    private readonly TimeSpan _interval;
    private Timer? _timer;

    /// <summary>A stopped timer that ticks every <paramref name="interval"/> on <paramref name="ui"/> once started.</summary>
    public UiTimer(UiThread ui, TimeSpan interval)
    {
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero);
        _interval = interval;
    }

    /// <summary>Raised on the UI thread every interval while running.</summary>
    public event EventHandler? Tick;

    /// <summary>Started and not stopped since.</summary>
    public bool IsRunning => _timer is not null;

    /// <summary>Starts ticking (nothing if already running). Call on the UI thread.</summary>
    public void Start()
    {
        _ui.VerifyAccess();
        _timer ??= new Timer(_ => _ui.Post(Raise), null, _interval, _interval);
    }

    /// <summary>Stops ticking; a tick already posted is not raised. Call on the UI thread.</summary>
    public void Stop()
    {
        _ui.VerifyAccess();
        _timer?.Dispose();
        _timer = null;
    }

    /// <summary>Stops it for good.</summary>
    public void Dispose()
    {
        _timer?.Dispose();
        _timer = null;
    }

    private void Raise()
    {
        if (_timer is not null)
        {
            Tick?.Invoke(this, EventArgs.Empty);
        }
    }
}
