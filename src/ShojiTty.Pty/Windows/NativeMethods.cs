using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ShojiTty.Pty.Windows;

/// <summary>
/// The Windows calls: ConPTY (Windows 10 1809+) and process creation, all in
/// kernel32. Blittable signatures only, so <see cref="LibraryImportAttribute"/>
/// marshals nothing at run time.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class NativeMethods
{
    public const uint ExtendedStartupInfoPresent = 0x0008_0000;
    public const uint CreateUnicodeEnvironment = 0x0000_0400;
    public const int StartfUseStdHandles = 0x0000_0100;
    public const nint ProcThreadAttributePseudoConsole = 0x0002_0016;
    public const uint Infinite = 0xFFFF_FFFF;
    public const uint InheritCursorFlag = 0x1; // PSEUDOCONSOLE_INHERIT_CURSOR

    [StructLayout(LayoutKind.Sequential)]
    public struct StartupInfo
    {
        public int Cb;
        public nint Reserved;
        public nint Desktop;
        public nint Title;
        public int X;
        public int Y;
        public int XSize;
        public int YSize;
        public int XCountChars;
        public int YCountChars;
        public int FillAttribute;
        public int Flags;
        public short ShowWindow;
        public short Reserved2Size;
        public nint Reserved2;
        public nint StdInput;
        public nint StdOutput;
        public nint StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct StartupInfoEx
    {
        public StartupInfo StartupInfo;
        public nint AttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessInformation
    {
        public nint Process;
        public nint Thread;
        public int ProcessId;
        public int ThreadId;
    }

    /// <summary>A COORD passed by value: X in the low word, Y in the high word.</summary>
    public static uint Coord(int columns, int rows) => (uint)(ushort)columns | ((uint)(ushort)rows << 16);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CreatePipe(out nint readPipe, out nint writePipe, nint attributes, uint size);

    [LibraryImport("kernel32.dll")]
    public static partial int CreatePseudoConsole(uint size, nint input, nint output, uint flags, out nint console);

    [LibraryImport("kernel32.dll")]
    public static partial int ResizePseudoConsole(nint console, uint size);

    [LibraryImport("kernel32.dll")]
    public static partial void ClosePseudoConsole(nint console);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UpdateProcThreadAttribute(nint list, uint flags, nint attribute, nint value, nint size, nint previousValue, nint returnSize);

    [LibraryImport("kernel32.dll")]
    public static partial void DeleteProcThreadAttributeList(nint list);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CreateProcessW(
        char* applicationName,
        char* commandLine,
        nint processAttributes,
        nint threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint creationFlags,
        char* environment,
        char* currentDirectory,
        StartupInfoEx* startupInfo,
        ProcessInformation* processInformation);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetExitCodeProcess(nint process, out uint exitCode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool TerminateProcess(nint process, uint exitCode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CloseHandle(nint handle);

    // Taking over the console (ConsoleTakeover, ConsoleRelay).
    public const uint CreateNewProcessGroup = 0x0000_0200; // the anchor: Ctrl-C is not for it
    public const int StdInput = -10;
    public const int StdOutput = -11;
    public const int StdError = -12;
    public const uint GenericReadWrite = 0xC000_0000;
    public const uint ShareReadWrite = 3;
    public const uint OpenExisting = 3;
    public const uint HandleFlagInherit = 1;
    public const uint ControlC = 0;
    public const uint ControlBreak = 1;
    public const uint EnableProcessedOutput = 0x0001;
    public const uint EnableVirtualTerminalProcessing = 0x0004;
    public const uint EnableExtendedFlags = 0x0080;
    public const uint EnableVirtualTerminalInput = 0x0200;
    public const uint Utf8CodePage = 65001;
    public const uint DisableNewlineAutoReturn = 0x0008;
    public const uint UnicodeTextFormat = 13; // CF_UNICODETEXT: UTF-16, ending in a zero

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool OpenClipboard(nint owner);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nint GetClipboardData(uint format);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CloseClipboard();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial nint GlobalLock(nint memory);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GlobalUnlock(nint memory);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FreeConsole();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AttachConsole(uint processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial nint GetStdHandle(int which);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetStdHandle(int which, nint handle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial nint CreateFileW(char* name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetHandleInformation(nint handle, uint mask, uint flags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetConsoleCtrlHandler(nint handler, [MarshalAs(UnmanagedType.Bool)] bool add);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetConsoleMode(nint handle, out uint mode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetConsoleMode(nint handle, uint mode);

    [LibraryImport("kernel32.dll")]
    public static partial uint GetConsoleCP();

    [LibraryImport("kernel32.dll")]
    public static partial uint GetConsoleOutputCP();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetConsoleCP(uint codePage);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetConsoleOutputCP(uint codePage);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ReadFile(nint handle, byte* buffer, int count, out int read, nint overlapped);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WriteFile(nint handle, byte* buffer, int count, out int written, nint overlapped);

    /// <summary>Opens <c>CONIN$</c> or <c>CONOUT$</c> of the console the process is on, inheritable (its children get it).</summary>
    public static nint OpenConsoleDevice(string name)
    {
        nint handle;
        fixed (char* path = name)
        {
            handle = CreateFileW(path, GenericReadWrite, ShareReadWrite, 0, OpenExisting, 0, 0);
        }

        if (handle == -1)
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError(), $"Could not open {name}.");
        }

        SetHandleInformation(handle, HandleFlagInherit, HandleFlagInherit);
        return handle;
    }
}
