using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ShojiTty.Terminal;

/// <summary>
/// The library's ONLY native calls: the one Windows exception to "no Win32
/// console API" (CLAUDE.md rule 3). A test fails the build if a native import
/// appears in any other file.
/// </summary>
/// <remarks>
/// <para>
/// Windows Terminal reports the mouse wheel as console mouse records, which
/// <see cref="Console.ReadKey(bool)"/> drops. With
/// <c>ENABLE_VIRTUAL_TERMINAL_INPUT</c> on, the console delivers keys, mouse
/// reports and query answers as VT text instead: the same stream Linux and
/// macOS terminals send, so one parser handles every platform (verified:
/// the wheel arrives as ESC [ &lt; 64/65 ; col ; row M through ReadKey).
/// </para>
/// <para>
/// Platform-specific code uses the language and analyzer support rather than
/// conditional compilation: <see cref="LibraryImportAttribute"/> generates the
/// marshalling at compile time, <see cref="SupportedOSPlatformAttribute"/>
/// marks the Windows-only surface, and the platform compatibility analyzer
/// (CA1416) fails the build if a caller reaches it without an
/// <see cref="OperatingSystem.IsWindows"/> guard.
/// </para>
/// </remarks>
internal static partial class NativeMethods
{
    private const int StdInputHandle = -10;
    private const uint EnableVirtualTerminalInput = 0x0200;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [SupportedOSPlatform("windows")]
    private static partial nint GetStdHandle(int nStdHandle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [SupportedOSPlatform("windows")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetConsoleMode(nint hConsoleHandle, out uint lpMode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [SupportedOSPlatform("windows")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetConsoleMode(nint hConsoleHandle, uint dwMode);

    /// <summary>
    /// Turns VT input on for the console's stdin and returns the previous
    /// mode, or null when not applicable (not Windows, redirected input, or
    /// the call failed: input then works as before, without the wheel).
    /// </summary>
    public static uint? EnableVirtualTerminalInputMode()
    {
        if (!OperatingSystem.IsWindows() || Console.IsInputRedirected)
        {
            return null;
        }

        var handle = GetStdHandle(StdInputHandle);
        if (!GetConsoleMode(handle, out var mode))
        {
            return null;
        }

        return SetConsoleMode(handle, mode | EnableVirtualTerminalInput) ? mode : null;
    }

    /// <summary>Puts the console's stdin mode back. No-op off Windows.</summary>
    public static void RestoreInputMode(uint mode)
    {
        if (OperatingSystem.IsWindows())
        {
            SetConsoleMode(GetStdHandle(StdInputHandle), mode);
        }
    }
}
