using System.Runtime.CompilerServices;

namespace ShojiTty.Terminal;

/// <summary>How a long-running operation ended.</summary>
public enum OperationOutcome
{
    /// <summary>Everything succeeded (green).</summary>
    Success,

    /// <summary>Finished with warnings, partially, or was cancelled (orange).</summary>
    Warning,

    /// <summary>Failed (red).</summary>
    Error,
}

/// <summary>
/// The terminal's single progress indicator (OSC 9;4: a ring on the tab and
/// progress on the taskbar button in Windows Terminal). Exactly one per
/// <see cref="Terminal"/>, with at most one operation on it at a time.
/// Internal: the public API is <see cref="Terminal.BeginOperation"/>.
/// </summary>
/// <remarks>
/// The indicator is global to the terminal, not nested like session scopes:
/// an operation can start and end independently of the alternate screen,
/// scroll regions or mouse reporting.
/// </remarks>
internal sealed class TerminalProgress
{
    private readonly Terminal _terminal;
    private bool _shown;

    internal TerminalProgress(Terminal terminal) => _terminal = terminal;

    /// <summary>The operation in progress, or null.</summary>
    public Operation? Current { get; private set; }

    /// <summary>How the most recent operation ended, or null if none has.</summary>
    public OperationOutcome? LastOutcome { get; private set; }

    /// <summary>
    /// Whether the indicator is showing: an operation is running, or the last
    /// one's orange or red result is still displayed.
    /// </summary>
    public bool IsShowing => _shown;

    /// <summary>
    /// Starts an operation: a busy indicator now, progress as it is reported,
    /// a red / orange / green result when disposed. Clears the previous
    /// operation's lingering result. Throws if an operation is already in
    /// progress: the terminal has only one indicator.
    /// </summary>
    public Operation Begin(string name, [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (Current is not null)
        {
            throw new InvalidOperationException(
                $"'{Current.Name}' is already in progress ({Current.OpenedAt}); a terminal has one progress indicator. " +
                "End it before starting another.");
        }

        var op = new Operation(this, name, $"{Path.GetFileName(file)}:{line}");
        Current = op;
        Show(ProgressState.Indeterminate, 0);
        return op;
    }

    /// <summary>Clears a lingering orange or red result (e.g. the user acknowledged it).</summary>
    public void ClearStatus()
    {
        if (Current is not null)
        {
            throw new InvalidOperationException($"'{Current.Name}' is still in progress.");
        }

        if (_shown)
        {
            Show(ProgressState.Hidden, 0);
        }
    }

    internal void Show(ProgressState state, int percent) =>
        _terminal.Send(tx => Emit(tx, state, percent));

    internal void End(Operation op, OperationOutcome outcome)
    {
        LastOutcome = outcome;
        Current = null;
        if (outcome == OperationOutcome.Success)
        {
            Show(ProgressState.Hidden, 0);
        }
        else
        {
            // Orange and red stay until the next operation or ClearStatus.
            Show(outcome == OperationOutcome.Warning ? ProgressState.Warning : ProgressState.Error, 100);
        }
    }

    /// <summary>The terminal is going away: an unfinished operation counts as failed, and the indicator is hidden.</summary>
    internal void Shutdown(WriteTransaction tx)
    {
        if (Current is { } op)
        {
            op.Abandon();
            LastOutcome = OperationOutcome.Error;
            Current = null;
        }

        if (_shown)
        {
            Emit(tx, ProgressState.Hidden, 0);
        }
    }

    private void Emit(WriteTransaction tx, ProgressState state, int percent)
    {
        Vt.Progress(tx.Buffer, state, percent);
        _shown = state != ProgressState.Hidden;
    }
}

/// <summary>
/// One long-running operation on the terminal's progress indicator, ending
/// in a red / orange / green result. Start it with
/// <see cref="Terminal.BeginOperation"/>; only one can be active per terminal.
/// </summary>
/// <remarks>
/// <para>
/// Report progress while it runs. Disposing completes it: there is no
/// separate "complete" call. Problems escalate the outcome and colour the
/// indicator as they happen, and decide the result shown on dispose:
/// </para>
/// <list type="bullet">
/// <item>nothing reported: <see cref="OperationOutcome.Success"/>, green; the indicator is cleared;</item>
/// <item><see cref="Warn"/> or <see cref="Cancel"/>: <see cref="OperationOutcome.Warning"/>, orange;</item>
/// <item><see cref="Fail"/>: <see cref="OperationOutcome.Error"/>, red.</item>
/// </list>
/// <para>
/// Disposing cannot tell why it was called, so an exception leaving the
/// <c>using</c> block does not turn the result red by itself: call
/// <see cref="Fail"/> (typically in a <c>catch</c>) to show a failure.
/// </para>
/// <para>
/// Orange and red stay visible after the operation ends, so a failure is not
/// missed, until the next operation starts, <see cref="Terminal.ClearStatus"/>
/// is called, or the terminal is disposed.
/// </para>
/// </remarks>
public sealed class Operation : IDisposable
{
    private readonly TerminalProgress _progress;
    private OperationOutcome _worst = OperationOutcome.Success;
    private bool _ended;
    private int? _percent;

    internal Operation(TerminalProgress progress, string name, string openedAt)
    {
        _progress = progress;
        Name = name;
        OpenedAt = openedAt;
    }

    /// <summary>What is being done, e.g. "Copy 120 files".</summary>
    public string Name { get; }

    /// <summary>Where the operation was started (file:line).</summary>
    public string OpenedAt { get; }

    /// <summary>The final outcome, set when the operation is disposed.</summary>
    public OperationOutcome? Outcome { get; private set; }

    /// <summary>Reports progress as a percentage (0–100).</summary>
    public void Report(int percent)
    {
        ThrowIfEnded();
        _percent = Math.Clamp(percent, 0, 100);
        Show();
    }

    /// <summary>Reports progress as items done out of a total.</summary>
    public void Report(long done, long total)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(done);
        ArgumentOutOfRangeException.ThrowIfNegative(total);
        Report(total == 0 ? 100 : (int)Math.Min(100, done * 100 / total));
    }

    /// <summary>The total is not known (yet): show a busy indicator.</summary>
    public void Indeterminate()
    {
        ThrowIfEnded();
        _percent = null;
        Show();
    }

    /// <summary>Something went wrong but the operation continues: the outcome is at least a warning (orange).</summary>
    public void Warn() => Escalate(OperationOutcome.Warning);

    /// <summary>Something failed: the outcome is an error (red).</summary>
    public void Fail() => Escalate(OperationOutcome.Error);

    /// <summary>The user cancelled the operation: the outcome is at least a warning (orange).</summary>
    public void Cancel() => Escalate(OperationOutcome.Warning);

    /// <summary>Completes the operation and shows its result: green unless a warning, cancellation or failure was reported.</summary>
    public void Dispose()
    {
        if (_ended)
        {
            return;
        }

        _ended = true;
        Outcome = _worst;
        _progress.End(this, _worst);
    }

    internal void Abandon()
    {
        _ended = true;
        Outcome = OperationOutcome.Error;
    }

    private void Escalate(OperationOutcome outcome)
    {
        ThrowIfEnded();
        if (outcome > _worst)
        {
            _worst = outcome;
        }

        Show();
    }

    private void Show()
    {
        var state = _worst switch
        {
            OperationOutcome.Error => ProgressState.Error,
            OperationOutcome.Warning => ProgressState.Warning,
            _ => _percent is null ? ProgressState.Indeterminate : ProgressState.Normal,
        };
        _progress.Show(state, _percent ?? 0);
    }

    private void ThrowIfEnded()
    {
        if (_ended)
        {
            throw new InvalidOperationException($"Operation '{Name}' has already ended.");
        }
    }
}
