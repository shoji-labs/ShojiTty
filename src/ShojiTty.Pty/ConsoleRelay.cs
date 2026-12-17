using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using static ShojiTty.Pty.Windows.NativeMethods;

namespace ShojiTty.Pty;

/// <summary>
/// Windows: the process that stays on the real console while another one
/// (<see cref="ConsoleTakeover"/>) lives on pseudo consoles of its own. It
/// writes what it receives to the real console, and sends back what is
/// typed there (VT input) and the window's size. Run it in a process
/// started on the real console, with the pipe name it is given; it ends
/// when the other side closes the pipe, putting the console's modes back.
/// </summary>
/// <remarks>
/// Two named pipes: <c>{name}.out</c> carries raw frames to the terminal;
/// <c>{name}.in</c> carries messages back, each a kind byte, a 16-bit
/// little-endian length and the payload (<see cref="RelayMessage"/>).
/// A host with a transport of its own (a multiplexer's client, which talks
/// to its server over a protocol of its own) gives an
/// <see cref="IConsoleRelayPeer"/> instead.
/// </remarks>
public static class ConsoleRelay
{
    private static readonly TimeSpan SizePoll = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Relays until the other process closes <paramref name="pipeName"/>.</summary>
    [SupportedOSPlatform("windows")]
    public static void Run(string pipeName)
    {
        ArgumentException.ThrowIfNullOrEmpty(pipeName);
        using var frames = new NamedPipeClientStream(".", pipeName + ".out", PipeDirection.In);
        using var back = new NamedPipeClientStream(".", pipeName + ".in", PipeDirection.Out);
        frames.Connect(ConnectTimeout);
        back.Connect(ConnectTimeout);
        Run(new PipePeer(frames, back), new ConsoleRelayOptions());
    }

    /// <summary>
    /// Relays between the real console and <paramref name="peer"/> until the
    /// peer has no more output (<see cref="IConsoleRelayPeer.Read"/> returns
    /// 0), then puts the console's modes back. The peer is called on threads
    /// of the relay's own as well as the caller's.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static unsafe void Run(IConsoleRelayPeer peer, ConsoleRelayOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(peer);
        options ??= new ConsoleRelayOptions();
        var input = GetStdHandle(StdInput);
        var output = GetStdHandle(StdOutput);
        GetConsoleMode(input, out var inputMode);
        GetConsoleMode(output, out var outputMode);
        var (inputCodePage, outputCodePage) = (GetConsoleCP(), GetConsoleOutputCP());
        // VT both ways, UTF-8 both ways: keys, the mouse and query answers
        // arrive as the VT text a Unix terminal sends; Ctrl-C is a byte.
        SetConsoleMode(input, EnableVirtualTerminalInput | EnableExtendedFlags);
        var relayedOutput = outputMode | EnableProcessedOutput | EnableVirtualTerminalProcessing;
        SetConsoleMode(output, options.WrapsWhereTold ? relayedOutput | DisableNewlineAutoReturn : relayedOutput);
        SetConsoleCP(Utf8CodePage);
        SetConsoleOutputCP(Utf8CodePage);

        void Write(ReadOnlySpan<byte> bytes)
        {
            fixed (byte* p = bytes)
            {
                var at = 0;
                while (at < bytes.Length && WriteFile(output, p + at, bytes.Length - at, out var written, 0) && written > 0)
                {
                    at += written;
                }
            }
        }

        if (options.AlternateScreen)
        {
            Write(VtRelay.EnterAlternateScreen);
        }

        var done = new CancellationTokenSource();
        var reader = new Thread(() =>
        {
            var buffer = new byte[4096];
            while (!done.IsCancellationRequested)
            {
                int read;
                fixed (byte* p = buffer)
                {
                    if (!ReadFile(input, p, buffer.Length, out read, 0) || read == 0)
                    {
                        return;
                    }
                }

                peer.Typed(buffer.AsSpan(0, read));
            }
        }) { IsBackground = true, Name = "VTree relay input" };
        var sizes = new Thread(() =>
        {
            var last = (Columns: -1, Rows: -1);
            while (!done.IsCancellationRequested)
            {
                var now = (Columns: Console.WindowWidth, Rows: Console.WindowHeight);
                if (now != last)
                {
                    last = now;
                    peer.Resized(now.Columns, now.Rows);
                }

                done.Token.WaitHandle.WaitOne(SizePoll);
            }
        }) { IsBackground = true, Name = "VTree relay size" };
        reader.Start();
        sizes.Start();

        try
        {
            var frame = new byte[64 * 1024];
            int n;
            while ((n = peer.Read(frame)) > 0)
            {
                var relayed = frame.AsSpan(0, n);
                if (options.AnswersClipboard && VtRelay.WithoutClipboardRequest(relayed) is { } rest)
                {
                    // Asked what the clipboard holds: answered here, as the
                    // terminal would, since Windows Terminal answers no one.
                    Write(rest);
                    peer.Typed(VtRelay.ClipboardAnswer(ClipboardText()));
                    continue;
                }

                Write(relayed);
            }
        }
        catch (IOException)
        {
            // The other side went away: the same as its output ending.
        }
        finally
        {
            done.Cancel();
            if (options.GivesBackModes)
            {
                Write(VtRelay.GiveBackModes);
            }

            if (options.AlternateScreen)
            {
                Write(VtRelay.LeaveAlternateScreen);
            }

            SetConsoleMode(input, inputMode);
            SetConsoleMode(output, outputMode);
            SetConsoleCP(inputCodePage);
            SetConsoleOutputCP(outputCodePage);
        }
    }

    // The text on this desktop's clipboard; empty when it holds none or
    // another program has it open.
    [SupportedOSPlatform("windows")]
    private static unsafe string ClipboardText()
    {
        if (!OpenClipboard(0))
        {
            return string.Empty;
        }

        try
        {
            var data = GetClipboardData(UnicodeTextFormat);
            var text = data == 0 ? 0 : GlobalLock(data);
            if (text == 0)
            {
                return string.Empty;
            }

            try
            {
                return Marshal.PtrToStringUni(text) ?? string.Empty;
            }
            finally
            {
                GlobalUnlock(data);
            }
        }
        finally
        {
            CloseClipboard();
        }
    }

    // The two named pipes of Run(pipeName): frames in, messages back.
    private sealed class PipePeer(Stream frames, Stream back) : IConsoleRelayPeer
    {
        private readonly object _sending = new();

        public int Read(Span<byte> frame) => frames.Read(frame);

        public void Typed(ReadOnlySpan<byte> input) => Send(RelayMessage.Input, input);

        public void Resized(int columns, int rows)
        {
            Span<byte> size = stackalloc byte[4];
            BinaryPrimitives.WriteUInt16LittleEndian(size, (ushort)columns);
            BinaryPrimitives.WriteUInt16LittleEndian(size[2..], (ushort)rows);
            Send(RelayMessage.Size, size);
        }

        private void Send(RelayMessage kind, ReadOnlySpan<byte> payload)
        {
            Span<byte> header = stackalloc byte[3];
            header[0] = (byte)kind;
            BinaryPrimitives.WriteUInt16LittleEndian(header[1..], (ushort)payload.Length);
            lock (_sending)
            {
                back.Write(header);
                back.Write(payload);
                back.Flush();
            }
        }
    }
}

/// <summary>
/// The other side of a <see cref="ConsoleRelay"/>, however it is reached:
/// what the terminal is to show, and where what is typed there and the
/// terminal's size go.
/// </summary>
public interface IConsoleRelayPeer
{
    /// <summary>Waits for what the terminal is to show next and puts it in <paramref name="frame"/>: its length, or 0 when there will be no more.</summary>
    int Read(Span<byte> frame);

    /// <summary>Bytes typed at the terminal (VT input), or the relay's answers for it. From any thread.</summary>
    void Typed(ReadOnlySpan<byte> input);

    /// <summary>The terminal's size: once at the start, then each time it changes. From any thread.</summary>
    void Resized(int columns, int rows);
}

/// <summary>What a <see cref="ConsoleRelay"/> does for the terminal besides relaying, as a multiplexer's client does.</summary>
public sealed record ConsoleRelayOptions
{
    /// <summary>
    /// Shows what is relayed on the terminal's alternate screen, and leaves
    /// it at the end: the screen and cursor of the shell that started the
    /// relay come back untouched, as with tmux.
    /// </summary>
    public bool AlternateScreen { get; init; }

    /// <summary>
    /// Answers a request for the clipboard's text (OSC 52 with <c>?</c>) in
    /// what is relayed, from this desktop's clipboard, instead of passing it
    /// to the terminal: Windows Terminal lets no program read the clipboard.
    /// </summary>
    public bool AnswersClipboard { get; init; }

    /// <summary>
    /// At the end, turns off what a program may have left on (mouse reports,
    /// a hidden cursor, colours), so the shell the user returns to is not
    /// wearing the relayed program's modes.
    /// </summary>
    public bool GivesBackModes { get; init; }

    /// <summary>
    /// The console adds no line break of its own at the right margin
    /// (<c>DISABLE_NEWLINE_AUTO_RETURN</c>): what is relayed wraps where it
    /// says, and a redraw does not drift.
    /// </summary>
    public bool WrapsWhereTold { get; init; }
}

/// <summary>What a message from <see cref="ConsoleRelay"/> carries.</summary>
internal enum RelayMessage : byte
{
    /// <summary>Bytes typed at the real terminal.</summary>
    Input = 1,

    /// <summary>The real terminal's size: columns and rows, 16-bit little-endian each.</summary>
    Size = 2,
}
