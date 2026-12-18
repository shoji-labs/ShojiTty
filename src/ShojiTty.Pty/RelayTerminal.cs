namespace ShojiTty.Pty;

/// <summary>
/// The real terminal a <see cref="ConsoleRelay"/> runs on, set up for
/// relaying while it is open (VT and UTF-8 both ways, keys as bytes) and put
/// back as it was when disposed. One per system:
/// <see cref="Windows.WindowsRelayTerminal"/> and
/// <see cref="Unix.UnixRelayTerminal"/>.
/// </summary>
internal abstract class RelayTerminal : IDisposable
{
    /// <summary>The terminal this process runs on, made ready to relay.</summary>
    public static RelayTerminal Open(ConsoleRelayOptions options)
    {
        if (OperatingSystem.IsWindows())
        {
            return new Windows.WindowsRelayTerminal(options);
        }

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            return new Unix.UnixRelayTerminal();
        }

        throw new PlatformNotSupportedException("A console relay needs Windows, Linux or macOS.");
    }

    /// <summary>The terminal's size in cells.</summary>
    public abstract (int Columns, int Rows) Size { get; }

    /// <summary>Waits for what is typed and puts it in <paramref name="buffer"/>: its length, or 0 when nothing more can be read.</summary>
    public abstract int Read(Span<byte> buffer);

    /// <summary>Shows <paramref name="bytes"/> (VT) on the terminal.</summary>
    public abstract void Write(ReadOnlySpan<byte> bytes);

    /// <summary>
    /// The text on the system's clipboard, for a program that asked for it;
    /// <see langword="null"/> when it cannot be read here, and the request
    /// goes to the terminal instead.
    /// </summary>
    public abstract string? ClipboardText();

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Puts the terminal back as it was.</summary>
    protected abstract void Dispose(bool disposing);
}
