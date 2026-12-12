using System.Text;

namespace ShojiTty.Terminal;

/// <summary>
/// Where frames go. <see cref="Write"/> is called exactly once per
/// transaction, with the whole frame.
/// </summary>
public interface ITerminalOutput
{
    /// <summary>Writes one frame (UTF-8 text and VT sequences).</summary>
    void Write(ReadOnlySpan<byte> frame);
}

/// <summary>
/// Writes frames to the process's standard output stream: one
/// <see cref="Stream.Write(ReadOnlySpan{byte})"/> and one flush per frame.
/// Cross-platform (no Win32 console API): on Windows it ends in a single
/// WriteFile/WriteConsole, on Unix and over SSH in a single write().
/// </summary>
/// <remarks>
/// <para>
/// Frames are UTF-8. On Windows the console decodes output with its output
/// code page, often 437 (OEM), which turns every non-ASCII character into
/// mojibake (box drawing became "Γöî"). So, while it is in use, this switches
/// the console's output encoding to UTF-8 through
/// <see cref="Console.OutputEncoding"/> (a .NET API; no-op on Unix) and
/// restores the previous one on <see cref="Dispose"/>. Not changed when
/// output is redirected (a file or pipe has no code page to fix).
/// </para>
/// <para>
/// Disposing does not close the process's stdout: writing to the console
/// still works afterwards (verified).
/// TODO(verify): that the runtime does not split a large frame into several
/// OS calls on any platform.
/// </para>
/// </remarks>
public sealed class ConsoleTerminalOutput : ITerminalOutput, IDisposable
{
    private readonly Stream _stdout = Console.OpenStandardOutput();
    private readonly Encoding? _previousEncoding;

    /// <summary>Opens the console's output and makes it UTF-8 until disposed.</summary>
    public ConsoleTerminalOutput()
    {
        if (!Console.IsOutputRedirected && Console.OutputEncoding.CodePage != Encoding.UTF8.CodePage)
        {
            _previousEncoding = Console.OutputEncoding;
            Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }
    }

    /// <inheritdoc/>
    public void Write(ReadOnlySpan<byte> frame)
    {
        _stdout.Write(frame);
        _stdout.Flush();
    }

    /// <summary>Restores the console's previous output encoding.</summary>
    public void Dispose()
    {
        if (_previousEncoding is not null)
        {
            Console.OutputEncoding = _previousEncoding;
        }

        _stdout.Dispose();
    }
}

/// <summary>
/// Writes frames to a stream that reaches the terminal some other way than
/// the process's console (a relay's pipe, a kept terminal descriptor): one
/// write and one flush per frame.
/// </summary>
public sealed class StreamTerminalOutput(Stream stream) : ITerminalOutput
{
    private readonly Stream _stream = stream ?? throw new ArgumentNullException(nameof(stream));

    /// <summary>
    /// The terminal went away (its window closed, the relay ended): frames
    /// are dropped from then on, there being nowhere to show them, so the
    /// program can still close what it has open.
    /// </summary>
    public bool IsClosed { get; private set; }

    /// <inheritdoc/>
    public void Write(ReadOnlySpan<byte> frame)
    {
        if (IsClosed || !_stream.CanWrite || _stream is System.IO.Pipes.PipeStream { IsConnected: false })
        {
            IsClosed = true;
            return;
        }

        // The other end can still close between the test and the write.
        try
        {
            _stream.Write(frame);
            _stream.Flush();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            IsClosed = true;
        }
    }
}

/// <summary>Records every frame in memory. For tests and for rendering to a string.</summary>
public sealed class MemoryTerminalOutput : ITerminalOutput
{
    private readonly List<byte[]> _frames = [];

    /// <summary>Each frame, in order.</summary>
    public IReadOnlyList<byte[]> Frames => _frames;

    /// <summary>Each frame decoded as UTF-8.</summary>
    public IEnumerable<string> FrameTexts => _frames.Select(f => Encoding.UTF8.GetString(f));

    /// <summary>Everything written so far, as one string.</summary>
    public string Text => string.Concat(FrameTexts);

    /// <inheritdoc/>
    public void Write(ReadOnlySpan<byte> frame) => _frames.Add(frame.ToArray());

    /// <summary>Forgets all recorded frames.</summary>
    public void Clear() => _frames.Clear();
}
