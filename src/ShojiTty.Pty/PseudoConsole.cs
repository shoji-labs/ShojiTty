namespace ShojiTty.Pty;

/// <summary>What to run on a pseudo console, and how big the console is.</summary>
/// <param name="FileName">The program: a path, or a name found on <c>PATH</c>.</param>
/// <param name="Arguments">Its arguments, one per element (quoted for Windows as needed).</param>
public sealed record PtyStartInfo(string FileName, IReadOnlyList<string> Arguments)
{
    /// <summary>A program without arguments.</summary>
    public PtyStartInfo(string fileName)
        : this(fileName, [])
    {
    }

    /// <summary>The console's width in cells.</summary>
    public int Columns { get; init; } = 80;

    /// <summary>The console's height in cells.</summary>
    public int Rows { get; init; } = 24;

    /// <summary>
    /// Start drawing where the terminal's cursor is, instead of on a cleared
    /// screen: the program continues below what is already shown, as in a
    /// terminal. Windows: ConPTY's <c>PSEUDOCONSOLE_INHERIT_CURSOR</c> (it asks
    /// for the cursor position on its output, and waits for the answer on its
    /// input). A Unix pseudo terminal never clears, so it changes nothing there.
    /// </summary>
    public bool InheritCursor { get; init; }

    /// <summary>Where the program starts; null: this process's current directory.</summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>
    /// Variables to set (or, with a null value, remove) on top of this
    /// process's environment. Unix: <c>TERM</c> defaults to
    /// <c>xterm-256color</c> when neither sets it.
    /// </summary>
    public IReadOnlyDictionary<string, string?> Environment { get; init; } = new Dictionary<string, string?>();

    /// <summary>Windows: a process group of its own, so Ctrl-C typed on the console does not end it (a hosted console's anchor).</summary>
    internal bool NewProcessGroup { get; init; }
}

/// <summary>
/// A program running on a pseudo console: it believes it has a terminal of
/// <see cref="Columns"/> × <see cref="Rows"/> cells. Its screen output
/// (VT text) is read from <see cref="Output"/>; what it should receive as
/// typed (VT-encoded keys) is written to <see cref="Input"/>.
/// </summary>
/// <remarks>
/// Read <see cref="Output"/> continuously: a program blocks when its output
/// is not drained (and on Windows, closing the console waits for it).
/// <see cref="Output"/> ends (a read returns 0) once the program and the
/// console are gone. Disposing closes the console: the program gets a hang-up
/// (Unix <c>SIGHUP</c>, Windows: its console closes).
/// </remarks>
public abstract class PseudoConsole : IDisposable
{
    private protected PseudoConsole(int columns, int rows)
    {
        Columns = columns;
        Rows = rows;
    }

    /// <summary>The program's process id.</summary>
    public abstract int ProcessId { get; }

    /// <summary>The program's output: the VT stream a terminal would draw.</summary>
    public abstract Stream Output { get; }

    /// <summary>The program's input: VT-encoded keys, as a terminal would send them.</summary>
    public abstract Stream Input { get; }

    /// <summary>The console's width in cells.</summary>
    public int Columns { get; private set; }

    /// <summary>The console's height in cells.</summary>
    public int Rows { get; private set; }

    /// <summary>Whether <see cref="Dispose()"/> was called.</summary>
    protected bool IsDisposed { get; private set; }

    /// <summary>
    /// Starts <paramref name="info"/> on a new pseudo console of the
    /// current platform: ConPTY on Windows 10 1809 and later, a Unix pseudo
    /// terminal on Linux and macOS.
    /// </summary>
    public static PseudoConsole Start(PtyStartInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        ArgumentException.ThrowIfNullOrEmpty(info.FileName);
        ArgumentOutOfRangeException.ThrowIfLessThan(info.Columns, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(info.Rows, 1);
        if (OperatingSystem.IsWindows())
        {
            return WindowsPseudoConsole.Create(info);
        }

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            return UnixPseudoConsole.Create(info);
        }

        throw new PlatformNotSupportedException("No pseudo console on this platform.");
    }

    /// <summary>Changes the console's size; the program is told (Unix <c>SIGWINCH</c>; Windows a buffer-size event) and usually redraws.</summary>
    public void Resize(int columns, int rows)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(columns, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ResizeCore(columns, rows);
        Columns = columns;
        Rows = rows;
    }

    /// <summary>The program's exit code once it ends (killed by a Unix signal: 128 + the signal).</summary>
    public abstract Task<int> WaitForExitAsync(CancellationToken cancellationToken = default);

    /// <summary>Ends the program at once.</summary>
    public abstract void Kill();

    /// <summary>Closes the console (the program gets a hang-up) and releases everything.</summary>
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

    /// <summary>The platform's resize.</summary>
    protected abstract void ResizeCore(int columns, int rows);

    /// <summary>Releases the platform's resources.</summary>
    protected abstract void Dispose(bool disposing);

    /// <summary>This process's environment with <paramref name="changes"/> applied, sorted by name.</summary>
    private protected static SortedDictionary<string, string> Merge(IReadOnlyDictionary<string, string?> changes, StringComparer comparer)
    {
        var merged = new SortedDictionary<string, string>(comparer);
        foreach (System.Collections.DictionaryEntry entry in System.Environment.GetEnvironmentVariables())
        {
            merged[(string)entry.Key] = (string?)entry.Value ?? string.Empty;
        }

        foreach (var (name, value) in changes)
        {
            if (value is null)
            {
                merged.Remove(name);
            }
            else
            {
                merged[name] = value;
            }
        }

        return merged;
    }
}

/// <summary>
/// A stream over one end of a pseudo console. A read that fails because the
/// other side is gone (Linux reports <c>EIO</c> once the program exits), or
/// after the console was disposed, is the end of the stream, not an error.
/// </summary>
internal sealed class PtyStream(Stream inner, bool readable) : Stream
{
    public override bool CanRead => readable;

    public override bool CanSeek => false;

    public override bool CanWrite => !readable;

    public override long Length => throw new NotSupportedException();

    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        try
        {
            return inner.Read(buffer);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            return 0; // the program, or the console, is gone
        }
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        try
        {
            return await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            return 0; // the program, or the console, is gone
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        inner.Write(buffer);
        inner.Flush();
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        await inner.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush() => inner.Flush();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
        }

        base.Dispose(disposing);
    }
}
