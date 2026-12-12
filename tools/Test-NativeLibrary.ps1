#Requires -PSEdition Core
#Requires -Version 7.0
<#
.SYNOPSIS
    Loads a native library the way a native host does and calls its export.

.DESCRIPTION
    For a library published with NativeAOT (tests/ShojiTty.NativeAot): finds
    <Name>.dll, .so or .dylib in -Directory, loads it, calls the export, which
    takes nothing and returns an int, and exits with what it returned.
#>
[CmdletBinding()]
param(
    # The folder `dotnet publish` wrote to.
    [Parameter(Mandatory)][string]$Directory,
    # The library's name without its extension.
    [Parameter(Mandatory)][string]$Name,
    [string]$Export = 'self_test'
)

$library = Get-ChildItem -LiteralPath $Directory -File |
    Where-Object { $_.BaseName -eq $Name -and $_.Extension -in '.dll', '.so', '.dylib' } |
    Select-Object -First 1
if (-not $library) {
    throw "No native library named $Name in $Directory."
}

Add-Type -TypeDefinition 'public delegate int NativeSelfTest();'
$handle = [Runtime.InteropServices.NativeLibrary]::Load($library.FullName)
$address = [Runtime.InteropServices.NativeLibrary]::GetExport($handle, $Export)
$call = [Runtime.InteropServices.Marshal]::GetDelegateForFunctionPointer($address, [NativeSelfTest])
$result = $call.Invoke()
Write-Verbose "$($library.Name): $Export returned $result"
exit $result
