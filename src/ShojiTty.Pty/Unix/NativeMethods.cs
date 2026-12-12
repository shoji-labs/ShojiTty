using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ShojiTty.Pty.Unix;

/// <summary>
/// The Unix calls, all in the C library that every Linux and macOS system
/// has. No <c>fork()</c>: a forked .NET process may run nothing but
/// async-signal-safe code before <c>exec</c>, so the program is started with
/// <c>posix_spawn</c>, which forks and execs inside the C library.
/// </summary>
[SupportedOSPlatform("linux")]
[SupportedOSPlatform("macos")]
internal static unsafe partial class NativeMethods
{
    private const string Libc = "libc";

    public const int ReadWrite = 2;      // O_RDWR, the same everywhere
    public const int SignalDefault = 4;  // POSIX_SPAWN_SETSIGDEF
    public const int SignalMask = 8;     // POSIX_SPAWN_SETSIGMASK
    public const int KillSignal = 9;     // SIGKILL

    // Opaque C types: generous buffers fit glibc's structs (336 and 80 bytes)
    // and macOS's (a pointer each).
    public const int SpawnAttributesSize = 1024;
    public const int FileActionsSize = 1024;
    public const int SignalSetSize = 256;

    /// <summary>O_NOCTTY: opening the pty's main side must not make it our terminal.</summary>
    public static int NoControllingTerminal => OperatingSystem.IsMacOS() ? 0x20000 : 0x100;

    /// <summary>POSIX_SPAWN_SETSID: the program leads a new session, so the terminal it opens becomes its controlling terminal.</summary>
    public static short NewSession => OperatingSystem.IsMacOS() ? (short)0x400 : (short)0x80;

    /// <summary>TIOCSWINSZ.</summary>
    public static nuint SetWindowSize => OperatingSystem.IsMacOS() ? 0x80087467 : 0x5414;

    /// <summary>FIONREAD: how many bytes are waiting to be read.</summary>
    public static nuint BytesWaiting => OperatingSystem.IsMacOS() ? 0x4004667Fu : 0x541Bu;

    [StructLayout(LayoutKind.Sequential)]
    public struct WindowSize
    {
        public ushort Rows;
        public ushort Columns;
        public ushort XPixels;
        public ushort YPixels;
    }

    [LibraryImport(Libc, SetLastError = true)]
    public static partial int posix_openpt(int flags);

    [LibraryImport(Libc, SetLastError = true)]
    public static partial int grantpt(int fd);

    [LibraryImport(Libc, SetLastError = true)]
    public static partial int unlockpt(int fd);

    [LibraryImport(Libc, SetLastError = true)]
    public static partial byte* ptsname(int fd);

    [LibraryImport(Libc, SetLastError = true)]
    public static partial int dup(int fd);

    /// <summary><c>open(path, flags)</c>: the variadic mode is only read with O_CREAT, which is never passed here.</summary>
    [LibraryImport(Libc, SetLastError = true)]
    public static partial int open(byte* path, int flags);

    [LibraryImport(Libc, SetLastError = true)]
    public static partial int close(int fd);

    /// <summary>
    /// <c>ioctl(fd, TIOCSWINSZ, &amp;size)</c>. <c>ioctl</c> is variadic,
    /// which only matters on Apple's arm64: variadic arguments go on the
    /// stack there, so six unused register arguments push the pointer to
    /// where the callee looks for it.
    /// </summary>
    public static int SetSize(int fd, WindowSize* size) => Control(fd, SetWindowSize, size);

    /// <summary>Bytes waiting on <paramref name="fd"/>, or -1.</summary>
    public static int Waiting(int fd)
    {
        int count;
        return Control(fd, BytesWaiting, &count) == 0 ? count : -1;
    }

    private static int Control(int fd, nuint request, void* argument) =>
        OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64
            ? ioctl_variadic_stack(fd, request, 0, 0, 0, 0, 0, 0, argument)
            : ioctl(fd, request, argument);

    [LibraryImport(Libc, SetLastError = true)]
    private static partial int ioctl(int fd, nuint request, void* argument);

    [LibraryImport(Libc, EntryPoint = "ioctl", SetLastError = true)]
    private static partial int ioctl_variadic_stack(int fd, nuint request, nint x2, nint x3, nint x4, nint x5, nint x6, nint x7, void* argument);

    [LibraryImport(Libc)]
    public static partial int posix_spawnattr_init(nint attributes);

    [LibraryImport(Libc)]
    public static partial int posix_spawnattr_destroy(nint attributes);

    [LibraryImport(Libc)]
    public static partial int posix_spawnattr_setflags(nint attributes, short flags);

    [LibraryImport(Libc)]
    public static partial int posix_spawnattr_setsigmask(nint attributes, nint signals);

    [LibraryImport(Libc)]
    public static partial int posix_spawnattr_setsigdefault(nint attributes, nint signals);

    [LibraryImport(Libc)]
    public static partial int sigemptyset(nint signals);

    [LibraryImport(Libc)]
    public static partial int sigfillset(nint signals);

    [LibraryImport(Libc)]
    public static partial int posix_spawn_file_actions_init(nint actions);

    [LibraryImport(Libc)]
    public static partial int posix_spawn_file_actions_destroy(nint actions);

    [LibraryImport(Libc)]
    public static partial int posix_spawn_file_actions_addopen(nint actions, int fd, byte* path, int flags, int mode);

    [LibraryImport(Libc)]
    public static partial int posix_spawn_file_actions_adddup2(nint actions, int fd, int newFd);

    [LibraryImport(Libc)]
    public static partial int posix_spawn_file_actions_addclose(nint actions, int fd);

    /// <summary>glibc 2.29+, macOS 10.15+; older systems lack it (<see cref="EntryPointNotFoundException"/>).</summary>
    [LibraryImport(Libc)]
    public static partial int posix_spawn_file_actions_addchdir_np(nint actions, byte* path);

    [LibraryImport(Libc)]
    public static partial int posix_spawnp(out int pid, byte* file, nint actions, nint attributes, byte** argv, byte** envp);

    [LibraryImport(Libc, SetLastError = true)]
    public static partial int waitpid(int pid, out int status, int options);

    [LibraryImport(Libc, SetLastError = true)]
    public static partial int kill(int pid, int signal);

    // Taking over the terminal (UnixConsoleTakeover).
    public const int HangUpSignal = 1; // SIGHUP
    public const nint IgnoreSignal = 1; // SIG_IGN
    public const int TermiosSize = 256; // larger than glibc's (60) and macOS's (72) struct termios

    /// <summary>TIOCNOTTY: let go of the controlling terminal.</summary>
    public static nuint NoControllingTty => OperatingSystem.IsMacOS() ? 0x20007471u : 0x5422u;

    /// <summary>TIOCSCTTY: make a terminal the controlling one (a session leader only).</summary>
    public static nuint SetControllingTty => OperatingSystem.IsMacOS() ? 0x20007461u : 0x540Eu;

    /// <summary>TIOCGWINSZ.</summary>
    public static nuint GetWindowSize => OperatingSystem.IsMacOS() ? 0x40087468u : 0x5413u;

    public static int Request(int fd, nuint request) => Control(fd, request, null);

    public static int GetSize(int fd, WindowSize* size) => Control(fd, GetWindowSize, size);

    [LibraryImport(Libc, SetLastError = true)]
    public static partial int dup2(int fd, int newFd);

    [LibraryImport(Libc, SetLastError = true)]
    public static partial int getsid(int pid);

    [LibraryImport(Libc)]
    public static partial int getpid();

    [LibraryImport(Libc)]
    public static partial int getpgrp();

    [LibraryImport(Libc, SetLastError = true)]
    public static partial int tcsetpgrp(int fd, int processGroup);

    [LibraryImport(Libc, SetLastError = true)]
    public static partial nint signal(int signal, nint handler);

    [LibraryImport(Libc, SetLastError = true)]
    public static partial int tcgetattr(int fd, byte* termios);

    [LibraryImport(Libc, SetLastError = true)]
    public static partial int tcsetattr(int fd, int when, byte* termios);

    [LibraryImport(Libc)]
    public static partial void cfmakeraw(byte* termios);
}
