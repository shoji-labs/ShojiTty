using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;
using static ShojiTty.Pty.Unix.NativeMethods;

namespace ShojiTty.Pty;

/// <summary>
/// A Unix pseudo terminal: <c>posix_openpt</c> for the main side, and the
/// program started by <c>posix_spawnp</c> in a new session
/// (<c>POSIX_SPAWN_SETSID</c>) that opens the secondary side as its standard
/// input, output and error. Opening a terminal as a session leader makes it
/// the controlling terminal, so job control, Ctrl-C and <c>SIGWINCH</c>
/// work as in a real terminal.
/// </summary>
[SupportedOSPlatform("linux")]
[SupportedOSPlatform("macos")]
internal sealed unsafe class UnixPseudoConsole : PseudoConsole
{
    private static readonly object PtsName = new();

    private readonly int _main;
    private readonly string _secondary;
    private int _held;
    private readonly PtyStream _output;
    private readonly PtyStream _input;
    private readonly Task<int> _exit;

    private UnixPseudoConsole(PtyStartInfo info, int main, string secondary, int held, int pid)
        : base(info.Columns, info.Rows)
    {
        _main = main;
        _secondary = secondary;
        _held = held;
        ProcessId = pid;
        var writer = dup(main);
        if (writer < 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "dup failed.");
        }

        _output = new PtyStream(new FileStream(new SafeFileHandle(main, ownsHandle: true), FileAccess.Read, 0), readable: true);
        _input = new PtyStream(new FileStream(new SafeFileHandle(writer, ownsHandle: true), FileAccess.Write, 0), readable: false);
        _exit = Task.Factory.StartNew(() => WaitAndRelease(pid), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public override int ProcessId { get; }

    public override Stream Output => _output;

    public override Stream Input => _input;

    public static UnixPseudoConsole Create(PtyStartInfo info)
    {
        var main = posix_openpt(ReadWrite | NoControllingTerminal);
        if (main < 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "posix_openpt failed.");
        }

        try
        {
            if (grantpt(main) != 0 || unlockpt(main) != 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "grantpt/unlockpt failed.");
            }

            string secondary;
            lock (PtsName) // ptsname returns a static buffer
            {
                var name = ptsname(main);
                if (name is null)
                {
                    throw new Win32Exception(Marshal.GetLastPInvokeError(), "ptsname failed.");
                }

                secondary = Marshal.PtrToStringUTF8((nint)name)!;
            }

            // One secondary descriptor of our own (never our controlling
            // terminal), held while the program runs: macOS forgets the size,
            // and drops output not yet read, when the last one closes.
            var held = OpenSecondary(secondary);
            try
            {
                ApplySize(main, secondary, info.Columns, info.Rows);
                var pid = Spawn(info, main, secondary);
                return new UnixPseudoConsole(info, main, secondary, held, pid);
            }
            catch
            {
                _ = close(held);
                throw;
            }
        }
        catch
        {
            _ = close(main);
            throw;
        }
    }

    public override Task<int> WaitForExitAsync(CancellationToken cancellationToken = default) => _exit.WaitAsync(cancellationToken);

    public override void Kill()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (!_exit.IsCompleted)
        {
            kill(ProcessId, KillSignal);
        }
    }

    protected override void ResizeCore(int columns, int rows) => ApplySize(columns, rows);

    protected override void Dispose(bool disposing)
    {
        // Closing the main side hangs up the terminal: the session gets SIGHUP.
        ReleaseHeld();
        if (disposing)
        {
            _input.Dispose();
            _output.Dispose();
        }
    }

    private void ApplySize(int columns, int rows) => ApplySize(_main, _secondary, columns, rows);

    // On the main side; where that is refused, on the secondary side, opened
    // just for the call (keeping it open would stop the main side from
    // seeing the program's end).
    private static int OpenSecondary(string secondary)
    {
        var path = Encoding.UTF8.GetBytes(secondary + '\0');
        int fd;
        fixed (byte* p = path)
        {
            fd = open(p, ReadWrite | NoControllingTerminal);
        }

        return fd >= 0 ? fd : throw new Win32Exception(Marshal.GetLastPInvokeError(), $"Could not open {secondary}.");
    }

    private static void ApplySize(int main, string secondary, int columns, int rows)
    {
        var size = new WindowSize { Columns = (ushort)columns, Rows = (ushort)rows };
        if (SetSize(main, &size) == 0)
        {
            return;
        }

        var mainError = Marshal.GetLastPInvokeError();
        var fd = OpenSecondary(secondary);

        try
        {
            if (SetSize(fd, &size) != 0)
            {
                var error = Marshal.GetLastPInvokeError();
                throw new Win32Exception(error, $"Setting the terminal size failed (errno {mainError} on the main side, {error} on {secondary}).");
            }
        }
        finally
        {
            close(fd);
        }
    }

    private static int Spawn(PtyStartInfo info, int main, string secondary)
    {
        var environment = Merge(info.Environment, StringComparer.Ordinal);
        if (!environment.ContainsKey("TERM"))
        {
            environment["TERM"] = "xterm-256color";
        }

        var fileName = info.FileName;
        IEnumerable<string> arguments = info.Arguments;
        var chdir = info.WorkingDirectory;
        var attributes = Marshal.AllocHGlobal(SpawnAttributesSize);
        var actions = Marshal.AllocHGlobal(FileActionsSize);
        var signals = Marshal.AllocHGlobal(SignalSetSize);
        var strings = new List<nint>();
        try
        {
            Check(posix_spawnattr_init(attributes), "posix_spawnattr_init");
            Check(posix_spawn_file_actions_init(actions), "posix_spawn_file_actions_init");

            // A fresh session (so the terminal becomes the controlling one),
            // no blocked signals, and every signal at its default: .NET
            // ignores SIGPIPE, which the program would otherwise inherit.
            Check(posix_spawnattr_setflags(attributes, (short)(NewSession | SignalMask | SignalDefault)), "posix_spawnattr_setflags");
            _ = sigemptyset(signals);
            Check(posix_spawnattr_setsigmask(attributes, signals), "posix_spawnattr_setsigmask");
            _ = sigfillset(signals);
            Check(posix_spawnattr_setsigdefault(attributes, signals), "posix_spawnattr_setsigdefault");

            if (chdir is not null)
            {
                try
                {
                    Check(posix_spawn_file_actions_addchdir_np(actions, Utf8(chdir, strings)), "posix_spawn_file_actions_addchdir_np");
                }
                catch (EntryPointNotFoundException)
                {
                    // An older C library: let a shell change directory, then exec.
                    arguments = ["-c", "cd \"$0\" && exec \"$@\"", chdir, fileName, .. arguments];
                    fileName = "/bin/sh";
                }
            }

            // The secondary side as 0, 1 and 2; opened without O_NOCTTY by a
            // session leader, it becomes the controlling terminal.
            Check(posix_spawn_file_actions_addclose(actions, main), "posix_spawn_file_actions_addclose");
            Check(posix_spawn_file_actions_addopen(actions, 0, Utf8(secondary, strings), ReadWrite, 0), "posix_spawn_file_actions_addopen");
            Check(posix_spawn_file_actions_adddup2(actions, 0, 1), "posix_spawn_file_actions_adddup2");
            Check(posix_spawn_file_actions_adddup2(actions, 0, 2), "posix_spawn_file_actions_adddup2");

            var argv = Array(arguments.Prepend(fileName), strings);
            var envp = Array(environment.Select(e => $"{e.Key}={e.Value}"), strings);
            var result = posix_spawnp(out var pid, Utf8(fileName, strings), actions, attributes, (byte**)argv, (byte**)envp);
            if (result != 0)
            {
                throw new Win32Exception(result, $"Could not start '{info.FileName}'{(info.WorkingDirectory is { } at ? $" in '{at}'" : "")}: {new Win32Exception(result).Message}");
            }

            return pid;
        }
        finally
        {
            _ = posix_spawn_file_actions_destroy(actions);
            _ = posix_spawnattr_destroy(attributes);
            Marshal.FreeHGlobal(actions);
            Marshal.FreeHGlobal(attributes);
            Marshal.FreeHGlobal(signals);
            strings.ForEach(Marshal.FreeHGlobal);
        }
    }

    private static void Check(int result, string call)
    {
        if (result != 0)
        {
            throw new Win32Exception(result, $"{call} failed.");
        }
    }

    // A NUL-terminated UTF-8 copy, freed with the others.
    private static byte* Utf8(string text, List<nint> strings)
    {
        var bytes = Encoding.UTF8.GetBytes(text + '\0');
        var memory = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, memory, bytes.Length);
        strings.Add(memory);
        return (byte*)memory;
    }

    // A NULL-terminated array of NUL-terminated UTF-8 strings.
    private static nint Array(IEnumerable<string> items, List<nint> strings)
    {
        var pointers = items.Select(i => (nint)Utf8(i, strings)).Append(0).ToArray();
        var memory = Marshal.AllocHGlobal(pointers.Length * sizeof(nint));
        Marshal.Copy(pointers, 0, memory, pointers.Length);
        strings.Add(memory);
        return memory;
    }

    // The program's exit code; then, once its last output has been read (or
    // after a few seconds nobody reads it), the held descriptor goes, so the
    // main side reports the end.
    private int WaitAndRelease(int pid)
    {
        var code = Wait(pid);
        for (var i = 0; i < 200 && Waiting(_main) > 0; i++)
        {
            Thread.Sleep(10);
        }

        ReleaseHeld();
        return code;
    }

    private void ReleaseHeld()
    {
        var held = Interlocked.Exchange(ref _held, -1);
        if (held >= 0)
        {
            _ = close(held);
        }
    }

    private static int Wait(int pid)
    {
        while (true)
        {
            if (waitpid(pid, out var status, 0) == pid)
            {
                var signal = status & 0x7F;
                return signal == 0 ? (status >> 8) & 0xFF : 128 + signal;
            }

            if (Marshal.GetLastPInvokeError() != 4) // EINTR: try again; anything else: unknown
            {
                return -1;
            }
        }
    }
}
