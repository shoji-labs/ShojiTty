using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using static ShojiTty.Pty.Unix.NativeMethods;

namespace ShojiTty.Pty.Unix;

/// <summary>
/// Linux and macOS: the terminal on descriptors 0 and 1, in raw mode while
/// relaying (what is typed arrives as bytes, Ctrl-C and Ctrl-Z included, as
/// in <see cref="UnixConsoleTakeover"/>); its settings come back on dispose.
/// </summary>
[SupportedOSPlatform("linux")]
[SupportedOSPlatform("macos")]
internal sealed unsafe class UnixRelayTerminal : RelayTerminal
{
    private const int TypedAt = 0;  // standard input
    private const int ShownAt = 1;  // standard output
    private const int Now = 0;      // TCSANOW

    /// <summary>
    /// What reads the system's clipboard, first that works: macOS has one;
    /// Linux has one per display server, if any is installed.
    /// </summary>
    private static readonly string[][] ClipboardReaders = OperatingSystem.IsMacOS()
        ? [["pbpaste"]]
        : [["wl-paste", "--no-newline"], ["xclip", "-selection", "clipboard", "-out"], ["xsel", "--clipboard", "--output"]];

    private static readonly TimeSpan ClipboardWait = TimeSpan.FromSeconds(2);

    private readonly byte[] _settings = new byte[TermiosSize];
    private readonly bool _isTerminal;
    private readonly FileStream _typed;
    private readonly FileStream _shown;

    public UnixRelayTerminal()
    {
        fixed (byte* settings = _settings)
        {
            _isTerminal = tcgetattr(TypedAt, settings) == 0;
        }

        if (_isTerminal)
        {
            var raw = (byte[])_settings.Clone();
            fixed (byte* r = raw)
            {
                cfmakeraw(r);
                _ = tcsetattr(TypedAt, Now, r);
            }
        }

        _typed = new FileStream(new SafeFileHandle(TypedAt, ownsHandle: false), FileAccess.Read, bufferSize: 0);
        _shown = new FileStream(new SafeFileHandle(ShownAt, ownsHandle: false), FileAccess.Write, bufferSize: 0);
    }

    public override (int Columns, int Rows) Size
    {
        get
        {
            WindowSize size;
            foreach (var fd in (ReadOnlySpan<int>)[ShownAt, TypedAt])
            {
                if (GetSize(fd, &size) == 0 && size.Columns > 0)
                {
                    return (size.Columns, size.Rows);
                }
            }

            return (80, 24);
        }
    }

    public override int Read(Span<byte> buffer)
    {
        try
        {
            return _typed.Read(buffer);
        }
        catch (IOException)
        {
            return 0;
        }
    }

    public override void Write(ReadOnlySpan<byte> bytes) => _shown.Write(bytes);

    public override string? ClipboardText()
    {
        foreach (var reader in ClipboardReaders)
        {
            var start = new ProcessStartInfo(reader[0])
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var argument in reader.AsSpan(1))
            {
                start.ArgumentList.Add(argument);
            }

            try
            {
                using var process = Process.Start(start);
                if (process is null)
                {
                    continue;
                }

                // Its input and its errors are not the relayed terminal's.
                process.StandardInput.Close();
                var errors = process.StandardError.ReadToEndAsync();
                var text = process.StandardOutput.ReadToEndAsync();
                if (!process.WaitForExit(ClipboardWait))
                {
                    process.Kill();
                    continue;
                }

                errors.Wait(ClipboardWait);
                if (process.ExitCode == 0 && text.Wait(ClipboardWait))
                {
                    return text.Result;
                }
            }
            catch (Win32Exception)
            {
                // Not installed here: the next one.
            }
        }

        return null;
    }

    protected override void Dispose(bool disposing)
    {
        if (_isTerminal)
        {
            fixed (byte* settings = _settings)
            {
                _ = tcsetattr(TypedAt, Now, settings);
            }
        }

        if (disposing)
        {
            _typed.Dispose();
            _shown.Dispose();
        }
    }
}
