using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;
using static ShojiTty.Pty.Windows.NativeMethods;

namespace ShojiTty.Pty;

/// <summary>
/// ConPTY: <c>CreatePseudoConsole</c> on two pipes, and the program started
/// with <c>PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE</c>. The inbox ConPTY of the
/// running Windows; nothing is shipped.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class WindowsPseudoConsole : PseudoConsole
{
    private readonly nint _console;
    private readonly SafeWaitHandle _process;
    private readonly PtyStream _output;
    private readonly PtyStream _input;
    private readonly Lazy<Task<int>> _exit;

    private WindowsPseudoConsole(PtyStartInfo info, nint console, ProcessInformation process, nint outputRead, nint inputWrite)
        : base(info.Columns, info.Rows)
    {
        _console = console;
        ProcessId = process.ProcessId;
        _process = new SafeWaitHandle(process.Process, ownsHandle: true);
        CloseHandle(process.Thread);
        _output = new PtyStream(new FileStream(new SafeFileHandle(outputRead, ownsHandle: true), FileAccess.Read, 1), readable: true);
        _input = new PtyStream(new FileStream(new SafeFileHandle(inputWrite, ownsHandle: true), FileAccess.Write, 1), readable: false);
        _exit = new Lazy<Task<int>>(WatchExit);
    }

    public override int ProcessId { get; }

    public override Stream Output => _output;

    public override Stream Input => _input;

    public static WindowsPseudoConsole Create(PtyStartInfo info)
    {
        nint inputRead = 0, inputWrite = 0, outputRead = 0, outputWrite = 0, console = 0, attributes = 0;
        try
        {
            if (!CreatePipe(out inputRead, out inputWrite, 0, 0) || !CreatePipe(out outputRead, out outputWrite, 0, 0))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreatePipe failed.");
            }

            var result = CreatePseudoConsole(Coord(info.Columns, info.Rows), inputRead, outputWrite, info.InheritCursor ? InheritCursorFlag : 0, out console);
            if (result != 0)
            {
                throw new Win32Exception(result, "CreatePseudoConsole failed (ConPTY needs Windows 10 1809 or later).");
            }

            nint size = 0;
            InitializeProcThreadAttributeList(0, 1, 0, ref size);
            attributes = Marshal.AllocHGlobal(size);
            if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref size)
                || !UpdateProcThreadAttribute(attributes, 0, ProcThreadAttributePseudoConsole, console, sizeof(nint), 0, 0))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "Setting the pseudo console attribute failed.");
            }

            var startup = new StartupInfoEx { AttributeList = attributes };
            startup.StartupInfo.Cb = sizeof(StartupInfoEx);
            // No standard handles of ours: the program gets the pseudo console's.
            startup.StartupInfo.Flags = StartfUseStdHandles;

            // CreateProcessW may write into the command line: give it a buffer of our own.
            var commandLine = WindowsCommandLine.For(info.FileName, info.Arguments).ToCharArray();
            var environment = EnvironmentBlock(info.Environment);
            var flags = ExtendedStartupInfoPresent | (environment is null ? 0 : CreateUnicodeEnvironment) | (info.NewProcessGroup ? CreateNewProcessGroup : 0);
            ProcessInformation process;
            fixed (char* command = commandLine)
            fixed (char* env = environment)
            fixed (char* directory = info.WorkingDirectory)
            {
                if (!CreateProcessW(null, command, 0, 0, false, flags, env, directory, &startup, &process))
                {
                    var error = Marshal.GetLastPInvokeError();
                    throw new Win32Exception(error, $"Could not start '{info.FileName}'{(info.WorkingDirectory is { } at ? $" in '{at}'" : "")}: {new Win32Exception(error).Message}");
                }
            }

            // The console holds its own ends of the pipes now.
            CloseHandle(inputRead);
            CloseHandle(outputWrite);
            inputRead = outputWrite = 0;
            var started = new WindowsPseudoConsole(info, console, process, outputRead, inputWrite);
            console = outputRead = inputWrite = 0;
            return started;
        }
        finally
        {
            if (attributes != 0)
            {
                DeleteProcThreadAttributeList(attributes);
                Marshal.FreeHGlobal(attributes);
            }

            if (console != 0)
            {
                ClosePseudoConsole(console);
            }

            foreach (var handle in new[] { inputRead, inputWrite, outputRead, outputWrite })
            {
                if (handle != 0)
                {
                    CloseHandle(handle);
                }
            }
        }
    }

    public override Task<int> WaitForExitAsync(CancellationToken cancellationToken = default) =>
        _exit.Value.WaitAsync(cancellationToken);

    public override void Kill()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        TerminateProcess(_process.DangerousGetHandle(), 1);
    }

    protected override void ResizeCore(int columns, int rows)
    {
        var result = ResizePseudoConsole(_console, Coord(columns, rows));
        if (result != 0)
        {
            throw new Win32Exception(result, "ResizePseudoConsole failed.");
        }
    }

    protected override void Dispose(bool disposing)
    {
        // Closing the console ends the program's console session; its output
        // pipe then breaks, so a reader still reading gets the end.
        ClosePseudoConsole(_console);
        if (disposing)
        {
            _input.Dispose();
            _output.Dispose();
            _process.Dispose();
        }
    }

    // Null: inherit ours. Otherwise "name=value\0...\0\0", sorted (Windows wants it sorted).
    private static string? EnvironmentBlock(IReadOnlyDictionary<string, string?> changes)
    {
        if (changes.Count == 0)
        {
            return null;
        }

        var block = new StringBuilder();
        foreach (var (name, value) in Merge(changes, StringComparer.OrdinalIgnoreCase))
        {
            block.Append(name).Append('=').Append(value).Append('\0');
        }

        return block.Append('\0').ToString();
    }

    private Task<int> WatchExit()
    {
        var exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = new ProcessWait(_process);
        RegisteredWaitHandle? registration = null;
        registration = ThreadPool.RegisterWaitForSingleObject(wait, (_, _) =>
        {
            registration?.Unregister(null);
            exited.TrySetResult(GetExitCodeProcess(_process.DangerousGetHandle(), out var code) ? unchecked((int)code) : -1);
        }, null, Timeout.Infinite, executeOnlyOnce: true);
        return exited.Task;
    }

    private sealed class ProcessWait : WaitHandle
    {
        public ProcessWait(SafeWaitHandle process) =>
            SafeWaitHandle = new SafeWaitHandle(process.DangerousGetHandle(), ownsHandle: false);
    }
}

/// <summary>Windows has no argv: a program gets one command line and splits it itself (usually as the C runtime does).</summary>
internal static class WindowsCommandLine
{
    /// <summary>
    /// The arguments quoted the way the C runtime's <c>argv</c> parser
    /// splits them again: quotes around an argument with spaces, tabs or
    /// quotes; backslashes doubled before a quote.
    /// </summary>
    public static string For(string fileName, IReadOnlyList<string> arguments)
    {
        var line = new StringBuilder();
        foreach (var argument in arguments.Prepend(fileName))
        {
            if (line.Length > 0)
            {
                line.Append(' ');
            }

            if (argument.Length > 0 && argument.IndexOfAny([' ', '\t', '"']) < 0)
            {
                line.Append(argument);
                continue;
            }

            line.Append('"');
            var backslashes = 0;
            foreach (var c in argument)
            {
                if (c == '\\')
                {
                    backslashes++;
                    continue;
                }

                line.Append('\\', c == '"' ? (backslashes * 2) + 1 : backslashes);
                backslashes = 0;
                line.Append(c);
            }

            line.Append('\\', backslashes * 2).Append('"');
        }

        return line.Append('\0').ToString();
    }

}