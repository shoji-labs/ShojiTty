using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ShojiTty.Syntax;

/// <summary>
/// Where TextMateSharp's regex engine (Oniguruma: <c>libonigwrap</c>, a native
/// library of its own) is loaded from when ShojiTty is compiled ahead of time.
/// </summary>
/// <remarks>
/// The runtime looks for it in the program's folder. That is not where it is
/// when ShojiTty is part of a native library a host loads from elsewhere
/// (measured: loaded by pwsh, <see cref="AppContext.BaseDirectory"/> was
/// pwsh's folder and the load failed). It is published beside the module
/// this code is compiled into, so that folder is tried first. With a JIT the
/// runtime finds it itself (runtimes/ beside the assembly), and nothing
/// changes.
/// </remarks>
internal static unsafe class RegexEngineLocation
{
    private const string Engine = "libonigwrap";
    private static int s_registered;

    /// <summary>Before the first use of a grammar. Once per process.</summary>
    public static void Register()
    {
        if (RuntimeFeature.IsDynamicCodeSupported || Interlocked.Exchange(ref s_registered, 1) != 0)
        {
            return;
        }

        NativeLibrary.SetDllImportResolver(typeof(Onigwrap.OnigRegExp).Assembly, Resolve);
    }

    // Zero leaves the search to the runtime.
    private static nint Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (name != Engine || ModuleDirectory() is not { } directory)
        {
            return 0;
        }

        var extension = OperatingSystem.IsWindows() ? ".dll" : OperatingSystem.IsMacOS() ? ".dylib" : ".so";
        return NativeLibrary.TryLoad(Path.Combine(directory, Engine + extension), out var handle) ? handle : 0;
    }

    // The folder of the native module (program or library) this code is in:
    // the module that holds the address of one of its functions.
    private static string? ModuleDirectory()
    {
        var address = (nint)(delegate* unmanaged<void>)&Anchor;
        var path = OperatingSystem.IsWindows() ? WindowsModulePath(address) : UnixModulePath(address);
        return string.IsNullOrEmpty(path) ? null : Path.GetDirectoryName(Path.GetFullPath(path));
    }

    [UnmanagedCallersOnly]
    private static void Anchor()
    {
    }

    private static string? WindowsModulePath(nint address)
    {
        // GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT (libloaderapi.h).
        const uint fromAddressUnchangedRefCount = 0x4 | 0x2;
        // The longest path Windows gives, in UTF-16 units.
        const int maxPathUnits = 32_768;
        if (!GetModuleHandleExW(fromAddressUnchangedRefCount, address, out var module))
        {
            return null;
        }

        var buffer = new char[maxPathUnits];
        fixed (char* p = buffer)
        {
            var length = GetModuleFileNameW(module, p, (uint)buffer.Length);
            return length == 0 ? null : new string(p, 0, (int)length);
        }
    }

    private static string? UnixModulePath(nint address) =>
        dladdr(address, out var info) != 0 ? Marshal.PtrToStringUTF8(info.FileName) : null;

    // Dl_info (dlfcn.h): the file the address belongs to comes first.
    [StructLayout(LayoutKind.Sequential)]
    private struct DlInfo
    {
        public nint FileName;
        public nint FileBase;
        public nint SymbolName;
        public nint SymbolAddress;
    }

    [DllImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetModuleHandleExW(uint flags, nint address, out nint module);

    [DllImport("kernel32", SetLastError = true)]
    private static extern uint GetModuleFileNameW(nint module, char* fileName, uint size);

    [DllImport("libc")]
    private static extern int dladdr(nint address, out DlInfo info);
}
