namespace ShojiTty.Pty;

/// <summary>
/// This process, moved off the real terminal onto pseudo consoles of its
/// own (<see cref="HostedConsole"/>): every program it starts from then on,
/// however it is started (<c>Process.Start</c> with inherited handles, a
/// shell, a script), inherits the console the process is on, so nothing it
/// runs can draw on the real terminal. The real terminal is reached only
/// through this object: <see cref="Terminal"/> for output,
/// <see cref="TerminalInput"/> for what is typed there, and
/// <see cref="TerminalSize"/>. Disposing puts the process back on the real
/// terminal.
/// </summary>
/// <remarks>
/// <para>
/// Windows: a console is per process, and handles to the real console die
/// when the process leaves it, so a relay process stays on the real console
/// (<see cref="ConsoleRelay"/>), carrying frames out and input in, and it is
/// the console the process attaches back to. Unix: the process's
/// descriptors 0 to 2 are moved onto the pseudo terminal, and the real
/// terminal is kept on duplicated descriptors.
/// </para>
/// <para>
/// One console at a time: <see cref="Attach"/> moves the process (and so
/// whatever it starts afterwards) to another console; a program keeps the
/// console it started on. Code running in the process (a runspace) is not
/// tied to a console: it writes wherever the process is when it writes.
/// </para>
/// </remarks>
public abstract class ConsoleTakeover : IDisposable
{
    private readonly List<HostedConsole> _consoles = [];

    /// <summary>Frames for the real terminal.</summary>
    public abstract Stream Terminal { get; }

    /// <summary>What is typed at the real terminal (VT input: keys, mouse reports, query answers), as UTF-8.</summary>
    public abstract Stream TerminalInput { get; }

    /// <summary>The real terminal's size in cells.</summary>
    public abstract (int Columns, int Rows) TerminalSize { get; }

    /// <summary>The console the process is on, or null (still the real one).</summary>
    public HostedConsole? Attached { get; private set; }

    /// <summary>
    /// The process moved to another console (or back to the real one): the
    /// host refreshes whatever it cached about the old one (a PowerShell
    /// host's console handles, <see cref="Console"/>'s writers).
    /// </summary>
    public event EventHandler? Switched;

    /// <summary>
    /// Ctrl-C (or Ctrl-Break) was typed on the console the process is on
    /// (Windows): it is not a signal for this process, which goes on; the
    /// programs it started there stop as usual, and the host may stop what
    /// it runs itself (a PowerShell command). Raised on a thread of the
    /// system's.
    /// </summary>
    public event EventHandler? Interrupted;

    /// <summary>Whether <see cref="Dispose()"/> was called.</summary>
    protected bool IsDisposed { get; private set; }

    private protected void OnInterrupted() => Interrupted?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Takes this process off the real terminal. Windows needs a relay
    /// process on the real console: <paramref name="relay"/> says how to
    /// start one that runs <see cref="ConsoleRelay.Run(string)"/> with the
    /// pipe name it is given (for example, pwsh loading this assembly).
    /// Until <see cref="Attach"/>, the process stays on the real console.
    /// </summary>
    public static ConsoleTakeover Start(Func<string, PtyStartInfo> relay)
    {
        ArgumentNullException.ThrowIfNull(relay);
        if (OperatingSystem.IsWindows())
        {
            return WindowsConsoleTakeover.Create(relay);
        }

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            return UnixConsoleTakeover.Create();
        }

        throw new PlatformNotSupportedException("No pseudo console on this platform.");
    }

    /// <summary>A new pseudo console the process can be moved to.</summary>
    public HostedConsole NewConsole(int columns, int rows)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(columns, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        var console = NewConsoleCore(columns, rows);
        _consoles.Add(console);
        return console;
    }

    /// <summary>
    /// Moves the process to <paramref name="console"/>: what it starts from
    /// now on lands there. Nothing to do when it is already there.
    /// </summary>
    public void Attach(HostedConsole console)
    {
        ArgumentNullException.ThrowIfNull(console);
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (!_consoles.Contains(console))
        {
            throw new ArgumentException("The console is not one of this takeover's.", nameof(console));
        }

        if (Attached == console)
        {
            return;
        }

        AttachCore(console);
        Attached = console;
        Switched?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Puts the process back on the real terminal and closes every hosted console.</summary>
    public void Dispose()
    {
        if (IsDisposed)
        {
            return;
        }

        IsDisposed = true;
        if (Attached is not null)
        {
            DetachCore();
            Attached = null;
            Switched?.Invoke(this, EventArgs.Empty);
        }

        foreach (var console in _consoles)
        {
            console.Dispose();
        }

        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    private protected abstract HostedConsole NewConsoleCore(int columns, int rows);

    private protected abstract void AttachCore(HostedConsole console);

    /// <summary>Back on the real terminal.</summary>
    private protected abstract void DetachCore();

    /// <summary>Releases the platform's resources (the relay, the kept descriptors).</summary>
    protected abstract void Dispose(bool disposing);
}

/// <summary>
/// A pseudo console the process can live on (<see cref="ConsoleTakeover.Attach"/>):
/// what the process and the programs it starts there write comes out of
/// <see cref="Output"/> as VT, and what is written to <see cref="Input"/>
/// reaches them as typed.
/// </summary>
public abstract class HostedConsole : IDisposable
{
    private protected HostedConsole(int columns, int rows)
    {
        Columns = columns;
        Rows = rows;
    }

    /// <summary>Everything written on this console, as a terminal would draw it.</summary>
    public abstract Stream Output { get; }

    /// <summary>Keys for whoever reads this console, VT-encoded.</summary>
    public abstract Stream Input { get; }

    /// <summary>The width in cells.</summary>
    public int Columns { get; private set; }

    /// <summary>The height in cells.</summary>
    public int Rows { get; private set; }

    /// <summary>Whether <see cref="Dispose()"/> was called.</summary>
    protected bool IsDisposed { get; private set; }

    /// <summary>Changes the size; what runs there is told, as by a terminal's resize.</summary>
    public void Resize(int columns, int rows)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(columns, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ResizeCore(columns, rows);
        Columns = columns;
        Rows = rows;
    }

    /// <summary>Closes the console; programs still on it get a hang-up.</summary>
    public void Dispose()
    {
        if (IsDisposed)
        {
            return;
        }

        IsDisposed = true;
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    private protected abstract void ResizeCore(int columns, int rows);

    /// <summary>Releases the platform's resources.</summary>
    protected abstract void Dispose(bool disposing);
}
