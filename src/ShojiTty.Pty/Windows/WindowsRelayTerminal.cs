using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using static ShojiTty.Pty.Windows.NativeMethods;

namespace ShojiTty.Pty.Windows;

/// <summary>
/// Windows: the console this process runs on, in VT mode both ways and
/// UTF-8 both ways while relaying, so keys, the mouse and query answers
/// arrive as the VT text a Unix terminal sends and Ctrl-C is a byte. Its
/// modes and code pages come back on dispose.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class WindowsRelayTerminal : RelayTerminal
{
    private readonly nint _input;
    private readonly nint _output;
    private readonly uint _inputMode;
    private readonly uint _outputMode;
    private readonly uint _inputCodePage;
    private readonly uint _outputCodePage;

    public WindowsRelayTerminal(ConsoleRelayOptions options)
    {
        _input = GetStdHandle(StdInput);
        _output = GetStdHandle(StdOutput);
        GetConsoleMode(_input, out _inputMode);
        GetConsoleMode(_output, out _outputMode);
        (_inputCodePage, _outputCodePage) = (GetConsoleCP(), GetConsoleOutputCP());
        SetConsoleMode(_input, EnableVirtualTerminalInput | EnableExtendedFlags);
        var relayedOutput = _outputMode | EnableProcessedOutput | EnableVirtualTerminalProcessing;
        SetConsoleMode(_output, options.WrapsWhereTold ? relayedOutput | DisableNewlineAutoReturn : relayedOutput);
        SetConsoleCP(Utf8CodePage);
        SetConsoleOutputCP(Utf8CodePage);
    }

    public override (int Columns, int Rows) Size => (Console.WindowWidth, Console.WindowHeight);

    public override int Read(Span<byte> buffer)
    {
        fixed (byte* p = buffer)
        {
            return ReadFile(_input, p, buffer.Length, out var read, 0) ? read : 0;
        }
    }

    public override void Write(ReadOnlySpan<byte> bytes)
    {
        fixed (byte* p = bytes)
        {
            var at = 0;
            while (at < bytes.Length && WriteFile(_output, p + at, bytes.Length - at, out var written, 0) && written > 0)
            {
                at += written;
            }
        }
    }

    // The text on this desktop's clipboard; empty when it holds none or
    // another program has it open. Windows Terminal answers no program that
    // asks for it, so the relay always does.
    public override string? ClipboardText()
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

    protected override void Dispose(bool disposing)
    {
        SetConsoleMode(_input, _inputMode);
        SetConsoleMode(_output, _outputMode);
        SetConsoleCP(_inputCodePage);
        SetConsoleOutputCP(_outputCodePage);
    }
}
