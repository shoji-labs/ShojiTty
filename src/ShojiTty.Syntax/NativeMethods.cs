using System.Runtime.InteropServices;

namespace ShojiTty.Syntax;

/// <summary>The system calls that say which native module an address belongs to (<see cref="RegexEngineLocation"/>).</summary>
internal static unsafe class NativeMethods
{
    /// <summary>GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT (libloaderapi.h).</summary>
    public const uint FromAddressUnchangedRefCount = 0x4 | 0x2;

    /// <summary>Dl_info (dlfcn.h): the file the address belongs to comes first.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct DlInfo
    {
        public nint FileName;
        public nint FileBase;
        public nint SymbolName;
        public nint SymbolAddress;
    }

    [DllImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetModuleHandleExW(uint flags, nint address, out nint module);

    [DllImport("kernel32", SetLastError = true)]
    public static extern uint GetModuleFileNameW(nint module, char* fileName, uint size);

    [DllImport("libc")]
    public static extern int dladdr(nint address, out DlInfo info);
}
