using System.Threading.Channels;

namespace ShojiTty.Terminal;

/// <summary>
/// Turns raw input into events and routes query answers to the waiting query.
/// </summary>
internal sealed class TerminalInput : ITerminalInputSink, IDisposable
{
    private static readonly TimeSpan EscapeTimeout = TimeSpan.FromMilliseconds(30);

    // The steps Environment.TickCount64 moves in, at most (Windows' timer tick).
    private static readonly TimeSpan ClockStep = TimeSpan.FromMilliseconds(16);

    // When a sequence is left pending, how long after the input it is looked at again.
    private static readonly TimeSpan PendingCheck = EscapeTimeout + ClockStep;

    private readonly VtInputParser _parser = new();
    private readonly Channel<InputEvent> _events = Channel.CreateUnbounded<InputEvent>(new UnboundedChannelOptions { SingleReader = false });
    private readonly object _lock = new();
    private QueryBatch? _batch;
    private long _lastInputTicks;

    // Looks at a pending sequence again once the wait for its rest is over:
    // an input that delivers what is pushed to it (a relay's) says it is
    // idle only when more comes, and a lone ESC would wait for the next key.
    private readonly Timer _pendingCheck;

    public TerminalInput() => _pendingCheck = new Timer(_ => OnIdle());

    public ChannelReader<InputEvent> Events => _events.Reader;

    public void OnInput(ReadOnlySpan<char> text)
    {
        lock (_lock)
        {
            _lastInputTicks = Environment.TickCount64;
            foreach (var c in text)
            {
                foreach (var item in _parser.Feed(c))
                {
                    Route(item);
                }
            }

            if (_parser.HasPending)
            {
                _pendingCheck.Change(PendingCheck, Timeout.InfiniteTimeSpan);
            }
        }
    }

    public void OnIdle()
    {
        lock (_lock)
        {
            if (!_parser.HasPending)
            {
                return;
            }

            // The clock ticks in steps (16 ms on Windows): a check that came
            // early looks again when the wait is over.
            var quiet = TimeSpan.FromMilliseconds(Environment.TickCount64 - _lastInputTicks);
            if (quiet < EscapeTimeout)
            {
                _pendingCheck.Change(EscapeTimeout - quiet + ClockStep, Timeout.InfiniteTimeSpan);
                return;
            }

            foreach (var item in _parser.Flush())
            {
                Route(item);
            }
        }
    }

    public void OnEnded() => _events.Writer.TryComplete();

    public void Dispose() => _pendingCheck.Dispose();

    /// <summary>Registers the batch that answers go to until its fence arrives.</summary>
    public void Begin(QueryBatch batch)
    {
        lock (_lock)
        {
            _batch = batch;
        }
    }

    public void End(QueryBatch batch)
    {
        lock (_lock)
        {
            if (ReferenceEquals(_batch, batch))
            {
                _batch = null;
            }
        }
    }

    private void Route(object item)
    {
        switch (item)
        {
            case InputEvent e:
                _events.Writer.TryWrite(e);
                break;

            // CSI r;c R: a cursor position report, or F3 with modifiers.
            // Only a pending cursor query makes it an answer.
            case CsiReply { Prefix: null, Intermediates: "", Final: 'R' } r when _batch is not { WantsCursor: true }:
                var n = r.Numbers();
                _events.Writer.TryWrite(new KeyInput(KeyCode.F3, '\0', n.Length >= 2 ? VtInputParser.Modifiers(n[1]) : KeyModifiers.None));
                break;

            case OscReply osc when ClipboardText(osc) is { } text:
                _events.Writer.TryWrite(new ClipboardInput(text));
                break;

            case TerminalReply reply:
                _batch?.Accept(reply); // answers with no query waiting are dropped
                break;
        }
    }

    // OSC 52 ; selection ; base64: the clipboard, answering a request for it.
    private static string? ClipboardText(OscReply osc)
    {
        const string clipboard = "52";
        if (osc.Body.Split(';') is not [clipboard, _, var encoded])
        {
            return null;
        }

        var bytes = new byte[encoded.Length]; // base64 decodes to less than it is long
        return Convert.TryFromBase64String(encoded, bytes, out var length) ? System.Text.Encoding.UTF8.GetString(bytes, 0, length) : null;
    }
}

/// <summary>
/// One round trip of queries, fenced by DA1: the batch completes when the DA1
/// answer arrives (every terminal answers it, and in order), or on timeout.
/// </summary>
internal sealed class QueryBatch
{
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Dictionary<int, ModeState> _modes = [];

    public QueryBatch(bool wantsCursor) => WantsCursor = wantsCursor;

    public bool WantsCursor { get; }

    public Task Done => _done.Task;

    public bool Fenced { get; private set; }

    public IReadOnlyDictionary<int, ModeState> Modes => _modes;

    public (int Top, int Bottom)? ScrollRegion { get; private set; }

    public bool ScrollRegionAnswered { get; private set; }

    public CellPosition? Cursor { get; private set; }

    public int[] DeviceAttributes { get; private set; } = [];

    public string? Version { get; private set; }

    public (int Width, int Height)? CellPixels { get; private set; }

    public void Accept(TerminalReply reply)
    {
        switch (reply)
        {
            // DECRPM: CSI ? mode ; state $ y
            case CsiReply { Prefix: '?', Intermediates: "$", Final: 'y' } r when r.Numbers() is [var mode, var state]:
                _modes[mode] = state switch
                {
                    1 => ModeState.Set,
                    2 => ModeState.Reset,
                    3 => ModeState.PermanentlySet,
                    4 => ModeState.PermanentlyReset,
                    _ => ModeState.NotRecognized,
                };
                break;

            // CPR: CSI row ; col R
            case CsiReply { Prefix: null, Final: 'R' } r when WantsCursor && r.Numbers() is [var row, var col]:
                Cursor = new CellPosition(row - 1, col - 1);
                break;

            // XTWINOPS: CSI 6 ; height ; width t
            case CsiReply { Prefix: null, Final: 't' } r when r.Numbers() is [6, var h, var w]:
                CellPixels = (w, h);
                break;

            // DECRQSS answer: DCS 1 $ r top ; bottom r ST  (0 $ r = not supported)
            case DcsReply d when d.Body.StartsWith("1$r", StringComparison.Ordinal) && d.Body.EndsWith('r'):
                ScrollRegionAnswered = true;
                var parts = d.Body[3..^1].Split(';');
                if (parts.Length == 2 && int.TryParse(parts[0], out var top) && int.TryParse(parts[1], out var bottom))
                {
                    ScrollRegion = (top - 1, bottom - 1);
                }

                break;

            case DcsReply d when d.Body.StartsWith("0$r", StringComparison.Ordinal):
                ScrollRegionAnswered = true;
                break;

            // XTVERSION: DCS > | name ST
            case DcsReply d when d.Body.StartsWith(">|", StringComparison.Ordinal):
                Version = d.Body[2..];
                break;

            // DA1: CSI ? params c. The fence: everything before it has been answered.
            case CsiReply { Prefix: '?', Final: 'c' } r:
                DeviceAttributes = r.Numbers();
                Fenced = true;
                _done.TrySetResult();
                break;
        }
    }

    public void TimeOut() => _done.TrySetResult();
}
