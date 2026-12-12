using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;
using static ShojiTty.Pty.Unix.NativeMethods;

namespace ShojiTty.Pty;

/// <summary>
/// Linux and macOS: the process's descriptors 0 to 2 are moved onto a
/// pseudo terminal of its own (<c>dup2</c>); the real terminal stays
/// reachable through duplicates made first, which stay valid, so no relay
/// process is needed.
/// </summary>
/// <remarks>
/// <para>
/// The process also lets go of its controlling terminal (<c>TIOCNOTTY</c>),
/// so a program that opens <c>/dev/tty</c> cannot reach the real terminal
/// either: it finds none. A process started by a terminal usually leads its
/// session, and then letting go sends the session SIGHUP: it is ignored
/// around the call (measured: it ended the probe until then). On the way
/// back a leader takes the real terminal as its controlling one again.
/// </para>
/// <para>
/// The real terminal is put in raw mode while taken over (what is typed
/// arrives as bytes, Ctrl-C included) and its settings come back on
/// dispose. Tools/Probe-UnixConsole.ps1 shows each call working on Linux.
/// </para>
/// </remarks>
[SupportedOSPlatform("linux")]
[SupportedOSPlatform("macos")]
internal sealed unsafe class UnixConsoleTakeover : ConsoleTakeover
{
    private readonly int _realIn;
    private readonly int _realOut;
    private readonly byte[] _settings = new byte[TermiosSize];
    private readonly bool _leader;
    private readonly FileStream _terminal;
    private readonly FileStream _typed;
    private bool _letGo;

    private UnixConsoleTakeover(int realIn, int realOut)
    {
        _realIn = realIn;
        _realOut = realOut;
        _leader = getsid(0) == getpid();
        fixed (byte* settings = _settings)
        {
            if (tcgetattr(realIn, settings) == 0)
            {
                var raw = new byte[TermiosSize];
                Array.Copy(_settings, raw, TermiosSize);
                fixed (byte* r = raw)
                {
                    cfmakeraw(r);
                    _ = tcsetattr(realIn, 0, r); // TCSANOW
                }
            }
        }

        _terminal = new FileStream(new SafeFileHandle(realOut, ownsHandle: false), FileAccess.Write, bufferSize: 0);
        _typed = new FileStream(new SafeFileHandle(realIn, ownsHandle: false), FileAccess.Read, bufferSize: 0);
    }

    public override Stream Terminal => _terminal;

    public override Stream TerminalInput => _typed;

    public override (int Columns, int Rows) TerminalSize
    {
        get
        {
            WindowSize size;
            return GetSize(_realOut, &size) == 0 ? (size.Columns, size.Rows) : (80, 24);
        }
    }

    public static UnixConsoleTakeover Create()
    {
        var realIn = dup(0);
        var realOut = dup(1);
        if (realIn < 0 || realOut < 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not keep the terminal's descriptors.");
        }

        return new UnixConsoleTakeover(realIn, realOut);
    }

    private protected override HostedConsole NewConsoleCore(int columns, int rows) => UnixHostedConsole.Create(columns, rows);

    private protected override void AttachCore(HostedConsole console)
    {
        if (!_letGo)
        {
            LetGoOfTheTerminal();
            _letGo = true;
        }

        var secondary = ((UnixHostedConsole)console).Secondary;
        for (var fd = 0; fd <= 2; fd++)
        {
            if (dup2(secondary, fd) < 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), $"Could not move descriptor {fd} to the pseudo terminal.");
            }
        }
    }

    private protected override void DetachCore()
    {
        _ = dup2(_realIn, 0);
        _ = dup2(_realOut, 1);
        _ = dup2(_realOut, 2);
        if (_letGo && _leader)
        {
            var was = signal(HangUpSignal, IgnoreSignal);
            _ = Request(_realIn, SetControllingTty);
            _ = tcsetpgrp(_realIn, getpgrp());
            _ = signal(HangUpSignal, was);
        }

        _letGo = false;
    }

    protected override void Dispose(bool disposing)
    {
        fixed (byte* settings = _settings)
        {
            _ = tcsetattr(_realIn, 0, settings);
        }

        if (disposing)
        {
            _terminal.Dispose();
            _typed.Dispose();
        }

        _ = close(_realIn);
        _ = close(_realOut);
    }

    // TIOCNOTTY through /dev/tty; a session leader's session gets SIGHUP, ignored meanwhile.
    private static void LetGoOfTheTerminal()
    {
        var was = signal(HangUpSignal, IgnoreSignal);
        var path = Encoding.UTF8.GetBytes("/dev/tty\0");
        int tty;
        fixed (byte* p = path)
        {
            tty = open(p, ReadWrite | NoControllingTerminal);
        }

        if (tty >= 0)
        {
            _ = Request(tty, NoControllingTty);
            _ = close(tty);
        }

        _ = signal(HangUpSignal, was);
    }
}

/// <summary>Linux and macOS: a pseudo terminal pair; the process's descriptors go to its secondary side.</summary>
[SupportedOSPlatform("linux")]
[SupportedOSPlatform("macos")]
internal sealed unsafe class UnixHostedConsole : HostedConsole
{
    private readonly int _main;
    private readonly PtyStream _output;
    private readonly PtyStream _input;

    private UnixHostedConsole(int main, int secondary, int columns, int rows)
        : base(columns, rows)
    {
        _main = main;
        Secondary = secondary;
        var writer = dup(main);
        _output = new PtyStream(new FileStream(new SafeFileHandle(main, ownsHandle: true), FileAccess.Read, 0), readable: true);
        _input = new PtyStream(new FileStream(new SafeFileHandle(writer, ownsHandle: true), FileAccess.Write, 0), readable: false);
    }

    public int Secondary { get; }

    public override Stream Output => _output;

    public override Stream Input => _input;

    public static UnixHostedConsole Create(int columns, int rows)
    {
        var main = posix_openpt(ReadWrite | NoControllingTerminal);
        if (main < 0 || grantpt(main) != 0 || unlockpt(main) != 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not open a pseudo terminal.");
        }

        string name;
        lock (typeof(UnixHostedConsole)) // ptsname returns a static buffer
        {
            name = Marshal.PtrToStringUTF8((nint)ptsname(main))!;
        }

        var path = Encoding.UTF8.GetBytes(name + '\0');
        int secondary;
        fixed (byte* p = path)
        {
            secondary = open(p, ReadWrite | NoControllingTerminal);
        }

        if (secondary < 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), $"Could not open {name}.");
        }

        var size = new WindowSize { Columns = (ushort)columns, Rows = (ushort)rows };
        _ = SetSize(main, &size);
        return new UnixHostedConsole(main, secondary, columns, rows);
    }

    private protected override void ResizeCore(int columns, int rows)
    {
        var size = new WindowSize { Columns = (ushort)columns, Rows = (ushort)rows };
        _ = SetSize(_main, &size);
    }

    protected override void Dispose(bool disposing)
    {
        _ = close(Secondary);
        if (disposing)
        {
            _input.Dispose();
            _output.Dispose();
        }
    }
}
