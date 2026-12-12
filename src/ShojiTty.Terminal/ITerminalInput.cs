using System.Text;

namespace ShojiTty.Terminal;

/// <summary>Receives raw input from an <see cref="ITerminalInput"/>.</summary>
public interface ITerminalInputSink
{
    /// <summary>Characters arrived (keys, mouse reports, query answers, all interleaved).</summary>
    void OnInput(ReadOnlySpan<char> text);

    /// <summary>No input for a short while: lets the parser resolve a lone ESC as the Escape key.</summary>
    void OnIdle();

    /// <summary>The terminal is gone (its window was closed, the connection dropped): no more input will come.</summary>
    void OnEnded();
}

/// <summary>Where input comes from. Must be pausable: commands borrow the keyboard.</summary>
public interface ITerminalInput : IDisposable
{
    /// <summary>Starts delivering input to <paramref name="sink"/>.</summary>
    void Start(ITerminalInputSink sink);

    /// <summary>Stops reading, without losing input: it stays for whoever reads next (a command, PSReadLine).</summary>
    void Pause();

    /// <summary>Starts reading again.</summary>
    void Unpause();
}

/// <summary>
/// Reads the process's console with <see cref="Console.ReadKey(bool)"/> on a
/// dedicated thread, normalising every key to the VT input it stands for.
/// </summary>
/// <remarks>
/// <para>
/// The thread polls <see cref="Console.KeyAvailable"/> instead of blocking in
/// <see cref="Console.ReadKey(bool)"/>: a blocked read could not be
/// interrupted, and would steal the keystrokes of a command that borrowed the
/// keyboard. While paused it does not read at all.
/// </para>
/// <para>
/// On Windows it turns on VT input mode while it reads, so the mouse wheel
/// and clicks arrive as VT text (otherwise they are console mouse records
/// that ReadKey drops), and puts the user's mode back while input is lent
/// (PSReadLine and commands see the console as before) and on dispose.
/// On every platform, Ctrl-C is read as a key meanwhile
/// (<see cref="Console.TreatControlCAsInput"/>), not raised as a signal.
/// TODO(verify): on Linux and macOS, that ReadKey passes unknown sequences
/// (query answers, mouse reports) through as characters.
/// </para>
/// </remarks>
public sealed class ConsoleTerminalInput : ITerminalInput
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(5);
    private readonly object _modeLock = new();
    private volatile bool _paused;
    private volatile bool _stopped;
    private Thread? _thread;
    private uint? _originalMode;

    /// <inheritdoc/>
    public void Start(ITerminalInputSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        if (_thread is not null)
        {
            throw new InvalidOperationException("Input has already been started.");
        }

        EnterVtInput();

        // Independent of whoever started it: never inherits a transaction's flow.
        using (ExecutionContext.SuppressFlow())
        {
            _thread = new Thread(() => Run(sink)) { IsBackground = true, Name = "ShojiTty.Terminal input" };
            _thread.Start();
        }
    }

    /// <inheritdoc/>
    public void Pause()
    {
        _paused = true;
        LeaveVtInput(); // the borrower gets the console mode it expects
    }

    /// <inheritdoc/>
    public void Unpause()
    {
        EnterVtInput();
        _paused = false;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _stopped = true;
        _thread?.Join(TimeSpan.FromSeconds(1));
        LeaveVtInput();
    }

    private void EnterVtInput()
    {
        lock (_modeLock)
        {
            _originalMode ??= NativeMethods.EnableVirtualTerminalInputMode();
            if (_controlCWasInput is null && !Console.IsInputRedirected)
            {
                // Ctrl-C is a key while PwrZTree reads: otherwise the console
                // makes it a signal, and pwsh stops the pipeline PwrZTree runs
                // in instead of the command the user meant (a command in an
                // eXecute console runs on another thread, in another runspace).
                _controlCWasInput = Console.TreatControlCAsInput;
                Console.TreatControlCAsInput = true;
            }
        }
    }

    private void LeaveVtInput()
    {
        lock (_modeLock)
        {
            if (_originalMode is { } mode)
            {
                NativeMethods.RestoreInputMode(mode);
                _originalMode = null;
            }

            if (_controlCWasInput is { } wasInput)
            {
                Console.TreatControlCAsInput = wasInput;
                _controlCWasInput = null;
            }
        }
    }

    private bool? _controlCWasInput;

    private void Run(ITerminalInputSink sink)
    {
        while (!_stopped)
        {
            if (_paused || !Console.KeyAvailable)
            {
                if (!_paused)
                {
                    sink.OnIdle();
                }

                Thread.Sleep(PollInterval);
                continue;
            }

            var text = VtKeyEncoder.Encode(Console.ReadKey(intercept: true));
            if (text.Length > 0)
            {
                sink.OnInput(text);
            }
        }
    }
}

/// <summary>
/// Reads input from a stream that carries what is typed at the terminal as
/// UTF-8 VT text (a relay's pipe, a kept terminal descriptor in raw mode):
/// keys, mouse reports and query answers, as a Unix terminal sends them.
/// </summary>
/// <remarks>
/// One thread reads (a blocking read), another delivers to the sink and
/// reports quiet periods (<see cref="ITerminalInputSink.OnIdle"/>) every few
/// milliseconds, so a lone ESC resolves. While paused, input waits in order.
/// </remarks>
public sealed class StreamTerminalInput(Stream stream) : ITerminalInput
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(5);
    private readonly Stream _stream = stream ?? throw new ArgumentNullException(nameof(stream));
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _chunks = new();
    private volatile bool _paused;
    private volatile bool _stopped;
    private volatile bool _ended; // the stream ended: what was read is still delivered, then the sink is told
    private Thread? _delivery;

    /// <inheritdoc/>
    public void Start(ITerminalInputSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        if (_delivery is not null)
        {
            throw new InvalidOperationException("Input has already been started.");
        }

        using (ExecutionContext.SuppressFlow())
        {
            new Thread(Read) { IsBackground = true, Name = "ShojiTty.Terminal stream input" }.Start();
            _delivery = new Thread(() => Deliver(sink)) { IsBackground = true, Name = "ShojiTty.Terminal input" };
            _delivery.Start();
        }
    }

    /// <inheritdoc/>
    public void Pause() => _paused = true;

    /// <inheritdoc/>
    public void Unpause() => _paused = false;

    /// <inheritdoc/>
    public void Dispose()
    {
        _stopped = true;
        _delivery?.Join(TimeSpan.FromSeconds(1));
    }

    private void Read()
    {
        var decoder = Encoding.UTF8.GetDecoder();
        var bytes = new byte[4096];
        var chars = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
        while (!_stopped)
        {
            int read;
            try
            {
                read = _stream.Read(bytes, 0, bytes.Length);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                _ended = true; // the terminal is gone
                return;
            }

            if (read == 0)
            {
                _ended = true;
                return;
            }

            var count = decoder.GetChars(bytes, 0, read, chars, 0);
            if (count > 0)
            {
                _chunks.Enqueue(new string(chars, 0, count));
            }
        }
    }

    private void Deliver(ITerminalInputSink sink)
    {
        while (!_stopped)
        {
            if (!_paused && _chunks.TryDequeue(out var chunk))
            {
                sink.OnInput(chunk);
                continue;
            }

            if (_ended && _chunks.IsEmpty)
            {
                sink.OnEnded();
                return;
            }

            if (!_paused)
            {
                sink.OnIdle();
            }

            Thread.Sleep(PollInterval);
        }
    }
}

/// <summary>Input pushed by code: for tests, and for feeding recorded input.</summary>
public sealed class MemoryTerminalInput : ITerminalInput
{
    private ITerminalInputSink? _sink;
    private readonly List<string> _held = [];
    private bool _paused;

    /// <inheritdoc/>
    public void Start(ITerminalInputSink sink) => _sink = sink;

    /// <inheritdoc/>
    public void Pause() => _paused = true;

    /// <inheritdoc/>
    public void Unpause()
    {
        _paused = false;
        foreach (var text in _held)
        {
            _sink?.OnInput(text);
        }

        _held.Clear();
    }

    /// <summary>Delivers <paramref name="text"/> as if typed (held while paused).</summary>
    public void Push(string text)
    {
        if (_paused)
        {
            _held.Add(text);
            return;
        }

        _sink?.OnInput(text);
    }

    /// <summary>Simulates a quiet period.</summary>
    public void Idle() => _sink?.OnIdle();

    /// <inheritdoc/>
    public void Dispose() { }
}
