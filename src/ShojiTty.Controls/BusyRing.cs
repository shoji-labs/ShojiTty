using ShojiTty.Terminal;

namespace ShojiTty.Controls;

/// <summary>
/// A small turning ring tied to an asynchronous action: visible and turning
/// only while the action runs, invisible once it completes or faults. A
/// fault is kept (<see cref="Error"/>) and raised (<see cref="Failed"/>) for
/// whoever shows errors there; the ring itself only ever means "working".
/// One cell, then an optional text ("Reading…").
/// </summary>
/// <remarks>
/// It turns by its own <see cref="UiTimer"/>, on the UI thread, and only
/// while some action it follows is running; each tick is posted work, so the
/// host draws a frame after it, and the end of the action is posted too, so
/// the frame after it no longer shows the ring. As an element it follows its
/// <see cref="Work"/> and takes the UI thread from its screen. A view that
/// shows rings inline (a tree row's badge, a list's "Reading…" line) keeps
/// one ring, made with itself as the owner, and calls <see cref="DrawAt"/>
/// with each row's action: the ring follows every action it is asked to draw.
/// </remarks>
public sealed class BusyRing : Element, IDisposable
{
    private readonly HashSet<Task> _running = [];
    private readonly Element? _owner;
    private UiThread? _ui;
    private UiTimer? _timer;
    private Task? _work;
    private Style? _style;

    /// <summary>A ring element, hidden until it has running work; it turns once it is on a screen.</summary>
    public BusyRing() => IsVisible = false;

    /// <summary>A ring <paramref name="owner"/> draws inline (<see cref="DrawAt"/>), turning on its screen's UI thread.</summary>
    public BusyRing(Element owner) => _owner = owner ?? throw new ArgumentNullException(nameof(owner));

    /// <summary>The ring (braille: one cell, in common terminal fonts; CLAUDE.md, "Status marks").</summary>
    public static IReadOnlyList<string> Ring { get; } = ["⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏"];

    /// <summary>For fonts or terminals without braille.</summary>
    public static IReadOnlyList<string> AsciiRing { get; } = ["|", "/", "-", "\\"];

    /// <summary>How long each frame shows.</summary>
    public static TimeSpan Step { get; } = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// The action the element follows, or null: visible while it runs,
    /// invisible once it ends (a fault is then <see cref="Error"/>). Set on the UI thread.
    /// </summary>
    public Task? Work
    {
        get => _work;
        set
        {
            _work = value;
            Error = null;
            IsVisible = IsRunning(value);
            if (value is not null)
            {
                Follow(value);
            }
        }
    }

    /// <summary>Why the element's <see cref="Work"/> faulted, or null.</summary>
    public Exception? Error { get; private set; }

    /// <summary>Raised on the UI thread when the element's <see cref="Work"/> faulted (it is then hidden).</summary>
    public event EventHandler<Exception>? Failed;

    /// <summary>What follows the ring, after a space ("Reading…"), or null.</summary>
    public string? Text { get; set; }

    /// <summary>The frames it turns through.</summary>
    public IReadOnlyList<string> Frames { get; set; } = Ring;

    /// <summary>The ring's colours; the theme's Busy on its background unless set.</summary>
    public Style Style { get => _style ?? Theme.On(Theme.Busy, Theme.Frame); set => _style = value; }

    /// <summary>The frames turned so far (one each <see cref="Step"/> while an action runs).</summary>
    public int Frame { get; private set; }

    /// <summary>The timer is turning the ring: some action it follows still runs.</summary>
    public bool IsTurning => _timer?.IsRunning is true;

    /// <summary>The ring's frame showing now.</summary>
    public string Glyph => Frames[Frame % Frames.Count];

    /// <summary>Whether <paramref name="work"/> is still running (the ring shows only then).</summary>
    public static bool IsRunning(Task? work) => work is { IsCompleted: false };

    /// <summary>
    /// Draws the ring and <paramref name="text"/> at <paramref name="row"/>,
    /// <paramref name="column"/> of a view's canvas while
    /// <paramref name="work"/> runs, cut at the canvas's edge, and follows it
    /// so the ring turns until it ends; nothing once it completed or faulted.
    /// Returns the column after what was drawn. Call on the UI thread.
    /// </summary>
    public int DrawAt(Canvas canvas, int row, int column, Task? work, string? text = null)
    {
        if (!IsRunning(work) || column >= canvas.Width)
        {
            return column;
        }

        Follow(work!);
        var end = canvas.Write(row, column, Glyph, Style);
        return text is null || end + 1 >= canvas.Width
            ? end
            : canvas.Write(row, end + 1, TextCells.Truncate(text.ReplaceLineEndings(" "), canvas.Width - end - 1), Style);
    }

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        canvas.Clear(Theme.Background);
        DrawAt(canvas, 0, 0, Work, Text);
    }

    /// <summary>Stops turning for good.</summary>
    public void Dispose()
    {
        _timer?.Dispose();
        _timer = null;
        _running.Clear();
    }

    // Turns while the action runs; its end is posted, so the frame after it shows it ended.
    private void Follow(Task work)
    {
        var ui = _ui ??= (_owner ?? this).Screen?.UiThread;
        if (ui is null || !IsRunning(work) || !_running.Add(work))
        {
            return; // not on a screen yet (nothing to turn on), ended, or followed already
        }

        if (_timer is null)
        {
            _timer = new UiTimer(ui, Step);
            _timer.Tick += (_, _) => Frame++;
        }

        _timer.Start();
        _ = work.ContinueWith(_ => ui.Post(() => Ended(work)), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void Ended(Task work)
    {
        _running.Remove(work);
        if (_running.Count == 0)
        {
            _timer?.Stop();
        }

        if (work != _work)
        {
            return;
        }

        IsVisible = false;
        if (work is { IsFaulted: true, Exception: { } fault })
        {
            Error = fault.GetBaseException();
            Failed?.Invoke(this, Error);
        }
    }
}
