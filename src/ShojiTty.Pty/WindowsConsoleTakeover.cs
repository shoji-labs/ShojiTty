using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using static ShojiTty.Pty.Windows.NativeMethods;

namespace ShojiTty.Pty;

/// <summary>
/// Windows: the process moves between ConPTYs of its own
/// (<c>FreeConsole</c>, <c>AttachConsole</c>), with its standard handles
/// reopened on each (inheritable, so its children get them), and a relay
/// process left on the real console (<see cref="ConsoleRelay"/>).
/// </summary>
/// <remarks>
/// Measured (tools/Probe-OwnConsole.ps1): handles to the real console die
/// with <c>FreeConsole</c>, so only a process still on it can reach it; the
/// relay is that process, and the one attached back to.
/// <para>
/// While on a ConPTY, Ctrl-C typed there would be a signal for this process
/// too: a handler of its own takes it (handlers are not inherited, so the
/// programs it starts still stop on Ctrl-C).
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
internal sealed unsafe class WindowsConsoleTakeover : ConsoleTakeover
{
    private static readonly TimeSpan RelayStartTimeout = TimeSpan.FromSeconds(20);

    private readonly NamedPipeServerStream _frames;
    private readonly NamedPipeServerStream _back;
    private readonly Process _relay;
    private readonly AnonymousPipeServerStream _typed = new(PipeDirection.Out);
    private readonly AnonymousPipeClientStream _typedReader;
    private readonly uint _inputCodePage = GetConsoleCP();
    private readonly uint _outputCodePage = GetConsoleOutputCP();
    private readonly TaskCompletionSource _sized = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private (int Columns, int Rows) _size;
    private bool _handling;

    private WindowsConsoleTakeover(NamedPipeServerStream frames, NamedPipeServerStream back, Process relay)
    {
        _frames = frames;
        _back = back;
        _relay = relay;
        _typedReader = new AnonymousPipeClientStream(PipeDirection.In, _typed.ClientSafePipeHandle);
        new Thread(ReadBack) { IsBackground = true, Name = "PwrZTree takeover input" }.Start();
    }

    public override Stream Terminal => _frames;

    public override Stream TerminalInput => _typedReader;

    public override (int Columns, int Rows) TerminalSize => _size;

    public static WindowsConsoleTakeover Create(Func<string, PtyStartInfo> relayCommand)
    {
        var name = "pwrztree-" + Guid.NewGuid().ToString("N");
        var frames = new NamedPipeServerStream(name + ".out", PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var back = new NamedPipeServerStream(name + ".in", PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var info = relayCommand(name);
        var start = new ProcessStartInfo(info.FileName) { UseShellExecute = false }; // no redirection: on the real console
        foreach (var argument in info.Arguments)
        {
            start.ArgumentList.Add(argument);
        }

        var relay = Process.Start(start) ?? throw new InvalidOperationException($"Could not start the relay '{info.FileName}'.");
        var connected = Task.WhenAll(frames.WaitForConnectionAsync(), back.WaitForConnectionAsync());
        if (!connected.Wait(RelayStartTimeout) || relay.HasExited)
        {
            relay.Kill();
            frames.Dispose();
            back.Dispose();
            throw new TimeoutException($"The relay ('{info.FileName}') did not connect within {RelayStartTimeout.TotalSeconds:0} s.");
        }

        var takeover = new WindowsConsoleTakeover(frames, back, relay);
        takeover._sized.Task.Wait(RelayStartTimeout); // the relay's first message is the window's size
        s_active = takeover;
        return takeover;
    }

    private protected override HostedConsole NewConsoleCore(int columns, int rows) => WindowsHostedConsole.Create(columns, rows);

    private protected override void AttachCore(HostedConsole console)
    {
        var hosted = (WindowsHostedConsole)console;
        Move((uint)hosted.AnchorId, hosted);
        // The new console starts with the system's code pages: the user's, as on the real console.
        SetConsoleCP(_inputCodePage);
        SetConsoleOutputCP(_outputCodePage);
        if (!_handling)
        {
            SetConsoleCtrlHandler((nint)(delegate* unmanaged<uint, int>)&OnControl, add: true);
            _handling = true;
        }
    }

    private protected override void DetachCore() => Move((uint)_relay.Id, null);

    protected override void Dispose(bool disposing)
    {
        if (_handling)
        {
            SetConsoleCtrlHandler((nint)(delegate* unmanaged<uint, int>)&OnControl, add: false);
            _handling = false;
        }

        if (s_active == this)
        {
            s_active = null;
        }

        if (disposing)
        {
            _frames.Dispose(); // the relay sees the end, puts its console's modes back and exits
            _back.Dispose();
            _relay.WaitForExit(TimeSpan.FromSeconds(2));
            _relay.Dispose();
            _typed.Dispose();
            _typedReader.Dispose();
        }

        // The handles opened last are the process's standard handles on the
        // real console now (DetachCore): they stay open. Closing them left
        // native programs and Console.Out writing nowhere (measured). A hosted
        // console's own close with it.
    }

    // Ctrl-C and Ctrl-Break on a hosted console are not for this process: the
    // host hears of them (Interrupted) and the process goes on.
    [UnmanagedCallersOnly]
    private static int OnControl(uint kind)
    {
        if (kind is not (ControlC or ControlBreak))
        {
            return 0;
        }

        s_active?.OnInterrupted();
        return 1;
    }

    private static WindowsConsoleTakeover? s_active; // the one the handler reports to (one takeover per process)

    // Off this console, onto the one `processId` is on (a hosted console's
    // anchor, or the relay on the real one), with standard handles there.
    // A console just made may not have its program attached yet: a few
    // tries, a moment apart. The handles opened for a hosted console are
    // closed with it, never at a switch: a read still waiting on one
    // (PSReadLine on a console left with its prompt open) makes CloseHandle
    // wait for it, for ever (measured: leaving PwrZTree hung there).
    private static void Move(uint processId, WindowsHostedConsole? console)
    {
        const int tries = 100;
        var wait = TimeSpan.FromMilliseconds(20);
        FreeConsole();
        var error = 0;
        for (var i = 0; i < tries; i++)
        {
            if (AttachConsole(processId))
            {
                error = 0;
                break;
            }

            error = Marshal.GetLastPInvokeError();
            Thread.Sleep(wait);
        }

        if (error != 0)
        {
            throw new Win32Exception(error, $"Could not attach to the console of process {processId} (error {error}).");
        }

        var output = OpenConsoleDevice("CONOUT$");
        var input = OpenConsoleDevice("CONIN$");
        console?.Opened.AddRange([output, input]);
        SetStdHandle(StdOutput, output);
        SetStdHandle(StdError, output);
        SetStdHandle(StdInput, input);
        ReopenConsoleWriters();
    }

    // .NET's Console keeps the writers it made on the standard handles of the
    // console just left, and those handles died with FreeConsole: a host that
    // wrote through Console.Out before a switch (pwsh, drawing progress) got
    // "The handle is invalid" on its next write (measured). New writers on
    // the handles just set, the way Console makes its own.
    private static void ReopenConsoleWriters()
    {
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), Console.OutputEncoding) { AutoFlush = true });
        Console.SetError(new StreamWriter(Console.OpenStandardError(), Console.OutputEncoding) { AutoFlush = true });
    }

    // The relay's messages: typed input to TerminalInput, sizes to TerminalSize.
    private void ReadBack()
    {
        var header = new byte[3];
        var payload = new byte[ushort.MaxValue];
        try
        {
            while (ReadExactly(_back, header) && ReadExactly(_back, payload.AsSpan(0, BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(1)))))
            {
                var length = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(1));
                switch ((RelayMessage)header[0])
                {
                    case RelayMessage.Input:
                        _typed.Write(payload, 0, length);
                        _typed.Flush();
                        break;
                    case RelayMessage.Size when length >= 4:
                        _size = (BinaryPrimitives.ReadUInt16LittleEndian(payload), BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(2)));
                        _sized.TrySetResult();
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The relay, or this object, is gone.
        }
        finally
        {
            _sized.TrySetResult();
            _typed.Dispose(); // TerminalInput ends
        }
    }

    private static bool ReadExactly(Stream stream, Span<byte> buffer)
    {
        var at = 0;
        while (at < buffer.Length)
        {
            var n = stream.Read(buffer[at..]);
            if (n == 0)
            {
                return false;
            }

            at += n;
        }

        return true;
    }
}

/// <summary>
/// Windows: a ConPTY kept alive by an anchor program that reads nothing
/// (<c>waitfor</c>, waiting for a signal that never comes), in a process
/// group of its own so Ctrl-C does not end it; the process attaches to the
/// console through the anchor's id.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsHostedConsole : HostedConsole
{
    private readonly PseudoConsole _console;

    private WindowsHostedConsole(PseudoConsole console)
        : base(console.Columns, console.Rows) => _console = console;

    public int AnchorId => _console.ProcessId;

    // CONOUT$ and CONIN$ handles opened for the process each time it came
    // here: closed once the console is closed (no read can wait on them then).
    public List<nint> Opened { get; } = [];

    public override Stream Output => _console.Output;

    public override Stream Input => _console.Input;

    public static WindowsHostedConsole Create(int columns, int rows)
    {
        var waitfor = Path.Combine(Environment.SystemDirectory, "waitfor.exe");
        var anchor = new PtyStartInfo(waitfor, ["PwrZTree" + Guid.NewGuid().ToString("N")])
        {
            Columns = columns,
            Rows = rows,
            NewProcessGroup = true,
        };
        return new WindowsHostedConsole(PseudoConsole.Start(anchor));
    }

    private protected override void ResizeCore(int columns, int rows) => _console.Resize(columns, rows);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _console.Kill();
            _console.Dispose();
        }

        // Closed on a thread of their own: a read still waiting on one (a
        // PSReadLine left reading here) keeps CloseHandle waiting even after
        // the console closed (measured: leaving PwrZTree hung here), and only
        // that thread may wait.
        var opened = Opened.ToArray();
        Opened.Clear();
        if (opened.Length > 0)
        {
            new Thread(() => Array.ForEach(opened, h => CloseHandle(h))) { IsBackground = true, Name = "PwrZTree console handles" }.Start();
        }
    }
}
