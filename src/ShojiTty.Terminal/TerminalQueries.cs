namespace ShojiTty.Terminal;

/// <summary>Private modes that can be queried with DECRQM.</summary>
public enum TerminalMode
{
    /// <summary>Cursor visible (DECTCEM).</summary>
    CursorVisible = 25,

    /// <summary>Mouse button reporting.</summary>
    MouseButtons = 1000,

    /// <summary>Mouse drag reporting.</summary>
    MouseDrag = 1002,

    /// <summary>Mouse all-motion reporting.</summary>
    MouseAllMotion = 1003,

    /// <summary>SGR mouse encoding.</summary>
    MouseSgr = 1006,

    /// <summary>Alternate screen with saved cursor.</summary>
    AlternateScreen = 1049,

    /// <summary>Bracketed paste.</summary>
    BracketedPaste = 2004,

    /// <summary>Synchronized output.</summary>
    SynchronizedOutput = 2026,
}

/// <summary>The state of a mode as the terminal reported it.</summary>
public enum ModeState
{
    /// <summary>The terminal did not answer: unknown, not "off".</summary>
    NoReply,

    /// <summary>The terminal answered that it does not know this mode.</summary>
    NotRecognized,

    /// <summary>On.</summary>
    Set,

    /// <summary>Off.</summary>
    Reset,

    /// <summary>Always on; cannot be changed.</summary>
    PermanentlySet,

    /// <summary>Always off; cannot be changed.</summary>
    PermanentlyReset,
}

/// <summary>Extensions for <see cref="ModeState"/>.</summary>
public static class ModeStateExtensions
{
    /// <summary>True for Set or PermanentlySet; false for Reset or PermanentlyReset; null when unknown.</summary>
    public static bool? IsOn(this ModeState state) => state switch
    {
        ModeState.Set or ModeState.PermanentlySet => true,
        ModeState.Reset or ModeState.PermanentlyReset => false,
        _ => null,
    };
}

/// <summary>The terminal's actual state, as it answered in one round trip.</summary>
public sealed record TerminalStatus
{
    /// <summary>Whether the terminal answered at all (the DA1 fence arrived before the timeout).</summary>
    public bool Answered { get; init; }

#pragma warning disable CS1591 // The names are the documentation.
    public ModeState AlternateScreen { get; init; }
    public ModeState MouseButtons { get; init; }
    public ModeState MouseSgr { get; init; }
    public ModeState CursorVisible { get; init; }
    public ModeState SynchronizedOutput { get; init; }
#pragma warning restore CS1591

    /// <summary>Scroll margins (0-based, inclusive), or null if the terminal did not report them.</summary>
    public (int Top, int Bottom)? ScrollRegion { get; init; }

    /// <summary>Where the cursor actually is, or null if not reported.</summary>
    public CellPosition? Cursor { get; init; }
}

/// <summary>One difference between PwrZTree's model and the terminal's actual state.</summary>
/// <param name="What">The setting.</param>
/// <param name="Expected">What the model says.</param>
/// <param name="Actual">What the terminal reported.</param>
public sealed record DriftItem(string What, string Expected, string Actual);

/// <summary>The differences found by <see cref="Terminal.VerifyAsync"/>.</summary>
public sealed record TerminalDrift(IReadOnlyList<DriftItem> Items)
{
    /// <summary>The model matches the terminal (as far as it answered).</summary>
    public bool IsEmpty => Items.Count == 0;
}

/// <summary>Terminal queries: answered on the input stream, so they need an <see cref="ITerminalInput"/>.</summary>
public sealed partial class Terminal
{
    private static readonly TimeSpan DefaultQueryTimeout = TimeSpan.FromSeconds(1);
    private readonly SemaphoreSlim _queryGate = new(1, 1);

    /// <summary>Raised after <see cref="Repair"/>: screen contents are unknown, redraw everything.</summary>
    public event EventHandler? Invalidated;

    /// <summary>Asks the terminal whether a private mode is on.</summary>
    public async Task<ModeState> QueryModeAsync(TerminalMode mode, TimeSpan? timeout = null)
    {
        var batch = await RunQueryAsync(sb => Vt.QueryMode(sb, (int)mode), wantsCursor: false, timeout).ConfigureAwait(false);
        return batch.Modes.TryGetValue((int)mode, out var state) ? state : ModeState.NoReply;
    }

    /// <summary>Asks the terminal where the cursor is.</summary>
    public async Task<CellPosition?> QueryCursorAsync(TimeSpan? timeout = null) =>
        (await RunQueryAsync(Vt.QueryCursor, wantsCursor: true, timeout).ConfigureAwait(false)).Cursor;

    /// <summary>Asks the terminal for its scroll margins (0-based, inclusive).</summary>
    public async Task<(int Top, int Bottom)?> QueryScrollRegionAsync(TimeSpan? timeout = null) =>
        (await RunQueryAsync(Vt.QueryScrollRegion, wantsCursor: false, timeout).ConfigureAwait(false)).ScrollRegion;

    /// <summary>Asks for everything the model tracks, in one write and one round trip.</summary>
    public async Task<TerminalStatus> QueryStatusAsync(TimeSpan? timeout = null)
    {
        var batch = await RunQueryAsync(sb =>
        {
            foreach (var mode in new[] { TerminalMode.AlternateScreen, TerminalMode.MouseButtons, TerminalMode.MouseSgr, TerminalMode.CursorVisible, TerminalMode.SynchronizedOutput })
            {
                Vt.QueryMode(sb, (int)mode);
            }

            Vt.QueryScrollRegion(sb);
            Vt.QueryCursor(sb);
        }, wantsCursor: true, timeout).ConfigureAwait(false);

        ModeState M(TerminalMode m) => batch.Modes.TryGetValue((int)m, out var s) ? s : ModeState.NoReply;
        return new TerminalStatus
        {
            Answered = batch.Fenced,
            AlternateScreen = M(TerminalMode.AlternateScreen),
            MouseButtons = M(TerminalMode.MouseButtons),
            MouseSgr = M(TerminalMode.MouseSgr),
            CursorVisible = M(TerminalMode.CursorVisible),
            SynchronizedOutput = M(TerminalMode.SynchronizedOutput),
            ScrollRegion = batch.ScrollRegion,
            Cursor = batch.Cursor,
        };
    }

    /// <summary>
    /// Compares the terminal's actual state with the model. The cursor
    /// position is re-synchronised from the answer (foreign output moves it);
    /// everything else that differs is reported. Settings the terminal did not
    /// answer are not reported: unknown is not a difference.
    /// </summary>
    public async Task<TerminalDrift> VerifyAsync(TimeSpan? timeout = null)
    {
        var status = await QueryStatusAsync(timeout).ConfigureAwait(false);
        var items = new List<DriftItem>();
        TerminalState model;
        using (var tx = BeginWrite())
        {
            if (status.Cursor is { } cursor)
            {
                tx.State.Row = Math.Clamp(cursor.Row, 0, tx.State.Size.Height - 1);
                tx.State.Column = Math.Clamp(cursor.Column, 0, tx.State.Size.Width - 1);
                tx.State.PendingWrap = false;
                tx.State.CursorKnown = true;
            }

            model = tx.State.Clone();
        }

        void Check(string what, bool expected, ModeState actual)
        {
            if (actual.IsOn() is { } on && on != expected)
            {
                items.Add(new DriftItem(what, expected ? "on" : "off", on ? "on" : "off"));
            }
        }

        Check("alternate screen", model.AlternateScreen, status.AlternateScreen);
        Check("mouse reporting", model.Mouse is not null, status.MouseButtons);
        Check("SGR mouse encoding", model.Mouse is not null, status.MouseSgr);
        Check("cursor visible", model.CursorVisible, status.CursorVisible);

        if (status.ScrollRegion is { } region)
        {
            var expected = (model.RegionTop, model.RegionBottom);
            if (region != expected)
            {
                items.Add(new DriftItem("scroll region", $"{expected.Item1}-{expected.Item2}", $"{region.Top}-{region.Bottom}"));
            }
        }

        return new TerminalDrift(items);
    }

    /// <summary>
    /// Re-applies every open session scope (alternate screen, scroll region,
    /// mouse, hidden cursor) in the order they were opened, resets text
    /// attributes, and raises <see cref="Invalidated"/> so the UI redraws.
    /// Use after <see cref="VerifyAsync"/> reports drift.
    /// </summary>
    public void Repair()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using (var tx = BeginWrite())
        {
            Vt.SgrResetAll(tx.Buffer); // what the screen holds is unknown: a boundary
            tx.State.Attributes = TextAttributes.Defaults;
            tx.State.Link = null;
            foreach (var scope in _sessionScopes)
            {
                scope.Reopen(tx);
            }
        }

        Invalidated?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Asks the terminal what it can do (Sixel, synchronized output, its name,
    /// cell size in pixels) and updates <see cref="Capabilities"/>.
    /// </summary>
    public async Task<TerminalCapabilities> DetectCapabilitiesAsync(TimeSpan? timeout = null)
    {
        var batch = await RunQueryAsync(sb =>
        {
            Vt.QueryVersion(sb);
            Vt.QueryMode(sb, (int)TerminalMode.SynchronizedOutput);
            Vt.QueryCellSize(sb);
        }, wantsCursor: false, timeout).ConfigureAwait(false);

        var sync = batch.Modes.TryGetValue((int)TerminalMode.SynchronizedOutput, out var s) && s is ModeState.Set or ModeState.Reset or ModeState.PermanentlySet;
        Capabilities = Capabilities with
        {
            SynchronizedOutput = sync,
            Sixel = batch.DeviceAttributes.Contains(4),
            Name = batch.Version,
            CellPixelSize = batch.CellPixels,
            Answered = batch.Fenced,
        };
        return Capabilities;
    }

    private async Task<QueryBatch> RunQueryAsync(Action<System.Text.StringBuilder> queries, bool wantsCursor, TimeSpan? timeout)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_input is null)
        {
            throw new InvalidOperationException("Terminal queries need input: the answers arrive on the input stream. Create the terminal with an ITerminalInput.");
        }

        if (_inputLent is not null)
        {
            throw new InvalidOperationException("Input is lent to a command; queries cannot be answered until it is returned.");
        }

        await _queryGate.WaitAsync().ConfigureAwait(false);
        var batch = new QueryBatch(wantsCursor);
        try
        {
            _input.Begin(batch);
            using (var tx = BeginWrite())
            {
                queries(tx.Buffer);
                Vt.QueryDeviceAttributes(tx.Buffer); // the fence, always last
            }

            Flush(); // a held frame would keep the questions from the terminal

            // The timeout timer is cancellable (CA2027): when the answer wins,
            // disposing the source stops the timer instead of leaving it to
            // fire for nothing.
            using var timeoutCts = new CancellationTokenSource(timeout ?? DefaultQueryTimeout);
            var finished = await Task.WhenAny(batch.Done, Task.Delay(Timeout.InfiniteTimeSpan, timeoutCts.Token)).ConfigureAwait(false);
            if (finished != batch.Done)
            {
                batch.TimeOut();
            }

            return batch;
        }
        finally
        {
            _input.End(batch);
            _queryGate.Release();
        }
    }
}
