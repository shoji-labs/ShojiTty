using System.Buffers.Binary;
using System.IO.Pipes;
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
/// </remarks>
public static class ConsoleRelay
{
    private static readonly TimeSpan SizePoll = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Relays until the other process closes <paramref name="pipeName"/>.</summary>
    [SupportedOSPlatform("windows")]
    public static unsafe void Run(string pipeName)
    {
        ArgumentException.ThrowIfNullOrEmpty(pipeName);
        using var frames = new NamedPipeClientStream(".", pipeName + ".out", PipeDirection.In);
        using var back = new NamedPipeClientStream(".", pipeName + ".in", PipeDirection.Out);
        frames.Connect(ConnectTimeout);
        back.Connect(ConnectTimeout);

        var input = GetStdHandle(StdInput);
        var output = GetStdHandle(StdOutput);
        GetConsoleMode(input, out var inputMode);
        GetConsoleMode(output, out var outputMode);
        var (inputCodePage, outputCodePage) = (GetConsoleCP(), GetConsoleOutputCP());
        // VT both ways, UTF-8 both ways: keys, the mouse and query answers
        // arrive as the VT text a Unix terminal sends; Ctrl-C is a byte.
        SetConsoleMode(input, EnableVirtualTerminalInput | EnableExtendedFlags);
        SetConsoleMode(output, outputMode | EnableProcessedOutput | EnableVirtualTerminalProcessing);
        SetConsoleCP(Utf8CodePage);
        SetConsoleOutputCP(Utf8CodePage);
        var sending = new object();
        void Send(RelayMessage kind, ReadOnlySpan<byte> payload)
        {
            Span<byte> header = stackalloc byte[3];
            header[0] = (byte)kind;
            BinaryPrimitives.WriteUInt16LittleEndian(header[1..], (ushort)payload.Length);
            lock (sending)
            {
                back.Write(header);
                back.Write(payload);
                back.Flush();
            }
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

                Send(RelayMessage.Input, buffer.AsSpan(0, read));
            }
        }) { IsBackground = true, Name = "PwrZTree relay input" };
        var sizes = new Thread(() =>
        {
            Span<byte> size = stackalloc byte[4];
            var last = (Columns: -1, Rows: -1);
            while (!done.IsCancellationRequested)
            {
                var now = (Columns: Console.WindowWidth, Rows: Console.WindowHeight);
                if (now != last)
                {
                    last = now;
                    BinaryPrimitives.WriteUInt16LittleEndian(size, (ushort)now.Columns);
                    BinaryPrimitives.WriteUInt16LittleEndian(size[2..], (ushort)now.Rows);
                    Send(RelayMessage.Size, size);
                }

                done.Token.WaitHandle.WaitOne(SizePoll);
            }
        }) { IsBackground = true, Name = "PwrZTree relay size" };
        reader.Start();
        sizes.Start();

        try
        {
            var frame = new byte[64 * 1024];
            int n;
            while ((n = frames.Read(frame, 0, frame.Length)) > 0)
            {
                fixed (byte* p = frame)
                {
                    var at = 0;
                    while (at < n && WriteFile(output, p + at, n - at, out var written, 0) && written > 0)
                    {
                        at += written;
                    }
                }
            }
        }
        catch (IOException)
        {
            // The other process went away: the same as the pipe ending.
        }
        finally
        {
            done.Cancel();
            SetConsoleMode(input, inputMode);
            SetConsoleMode(output, outputMode);
            SetConsoleCP(inputCodePage);
            SetConsoleOutputCP(outputCodePage);
        }
    }
}

/// <summary>What a message from <see cref="ConsoleRelay"/> carries.</summary>
internal enum RelayMessage : byte
{
    /// <summary>Bytes typed at the real terminal.</summary>
    Input = 1,

    /// <summary>The real terminal's size: columns and rows, 16-bit little-endian each.</summary>
    Size = 2,
}
