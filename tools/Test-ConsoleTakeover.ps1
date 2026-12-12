<#
.SYNOPSIS
    Exercises ShojiTty.Pty's ConsoleTakeover in a real terminal: the
    process moves onto a hosted console, programs started every way land
    there, and the real terminal is reached only through the takeover.

.DESCRIPTION
    Run in a terminal (Windows Terminal, or over SSH on Linux), after
    `dotnet build`. Writes a report to -Log; the terminal shows only what
    went through ConsoleTakeover.Terminal.
#>
[CmdletBinding()]
param(
    [string]$Bin = (Join-Path $PSScriptRoot '..\src\ShojiTty.Pty\bin\Debug\net10.0'),
    [Parameter(Mandatory)][string]$Log,
    # Seconds to stay open at the end (for a screenshot).
    [int]$Hold = 0
)

$report = [Collections.Generic.List[string]]::new()
function Note([string]$text) { $report.Add(("{0:HH:mm:ss.fff} {1}" -f (Get-Date), $text)); Set-Content -LiteralPath $Log -Value $report }
trap { Note "ERROR: $_ at $($_.InvocationInfo.ScriptLineNumber)"; break }

$shadow = Join-Path ([IO.Path]::GetTempPath()) ('PwrZTree.Takeover-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $shadow | Out-Null
Copy-Item (Join-Path $Bin '*') $shadow -Recurse
$dll = Join-Path $shadow 'ShojiTty.Pty.dll'
Add-Type -LiteralPath $dll

$pwsh = (Get-Process -Id $PID).Path
$relay = [Func[string, ShojiTty.Pty.PtyStartInfo]] {
    param($pipe)
    [ShojiTty.Pty.PtyStartInfo]::new($pwsh, [string[]]@('-NoProfile', '-NonInteractive', '-NoLogo', '-Command', "Add-Type -LiteralPath '$dll'; [ShojiTty.Pty.ConsoleRelay]::Run('$pipe')"))
}.GetNewClosure()

# The host has written through .NET's Console before the takeover (pwsh does when it shows progress,
# which depends on how long a command took): its writer must still reach the terminal afterwards.
[Console]::Out.Flush()
$started = Get-Date
$takeover = [ShojiTty.Pty.ConsoleTakeover]::Start($relay)
Note ("started in {0:N0} ms; terminal {1}x{2}" -f ((Get-Date) - $started).TotalMilliseconds, $takeover.TerminalSize.Item1, $takeover.TerminalSize.Item2)
function Draw([string]$text) { $b = [Text.Encoding]::UTF8.GetBytes($text); $takeover.Terminal.Write($b, 0, $b.Length); $takeover.Terminal.Flush() }
Draw "takeover: drawing through the relay`r`n"

$console = $takeover.NewConsole(80, 25)
$sink = [IO.MemoryStream]::new()
$reader = $console.Output.CopyToAsync($sink)
$takeover.Attach($console)
Note "attached"

$psi = [Diagnostics.ProcessStartInfo]::new($IsWindows ? 'cmd.exe' : '/bin/sh')
foreach ($a in ($IsWindows ? @('/c', 'echo CHILD-PROCESS-START') : @('-c', 'echo CHILD-PROCESS-START; echo CHILD-TTY > /dev/tty 2>/dev/null || echo CHILD-NO-TTY'))) { $psi.ArgumentList.Add($a) }
$psi.UseShellExecute = $false
[Diagnostics.Process]::Start($psi).WaitForExit()
$size = [Diagnostics.ProcessStartInfo]::new($pwsh)
foreach ($a in '-NoProfile', '-Command', 'Write-Host ("CHILD-SIZE {0}x{1}" -f $Host.UI.RawUI.WindowSize.Width, $Host.UI.RawUI.WindowSize.Height)') { $size.ArgumentList.Add($a) }
$size.UseShellExecute = $false
[Diagnostics.Process]::Start($size).WaitForExit()
# What the children wrote arrives through the hosted console some time after they end: wait for the
# last of it. The sink is being written on another thread, so it is read without resizing or copying
# it (GetBuffer), and read again until the text is there.
$caughtBy = (Get-Date).AddSeconds(20)
do {
    $caught = $sink.GetBuffer()
    $all = [Text.Encoding]::UTF8.GetString($caught, 0, [Math]::Min($sink.Length, $caught.Length))
    if ($all -match 'CHILD-SIZE \d+x\d+') { break }
    Start-Sleep -Milliseconds 50
} while ((Get-Date) -lt $caughtBy)
Note ("console caught: START={0} SIZE80x25={1} TTY={2} NO-TTY={3}" -f $all.Contains('CHILD-PROCESS-START'), $all.Contains('CHILD-SIZE 80x25'), $all.Contains('CHILD-TTY'), $all.Contains('CHILD-NO-TTY'))
Draw "takeover: children ran on the hosted console (see the log)`r`n"

# Typed at the real terminal: arrives through TerminalInput (pressing a key is not possible here; report how many bytes are waiting).
Note 'disposing'
$takeover.Dispose()
Note 'disposed: back on the real terminal'
Write-Host 'BACK: Write-Host from the host'
Note 'back: Write-Host returned'
# Natives use the standard handles: they must be the real terminal's again.
if ($IsWindows) { cmd.exe /c echo BACK-NATIVE } else { /bin/sh -c 'echo BACK-NATIVE' }
Note "back: native returned $LASTEXITCODE"
# The writer Console made before the takeover is on a handle the takeover killed: a write goes
# through a ConsoleOutputScope, which puts that writer back when it ends.
$before = [Console]::Out
$scope = [ShojiTty.Pty.ConsoleOutputScope]::OnStandardHandles()
try { [Console]::Out.WriteLine('BACK-CONSOLE') } finally { $scope.Dispose() }
Note ("back: Console.Out restored={0}" -f [object]::ReferenceEquals($before, [Console]::Out))
Note 'host works'
Start-Sleep -Seconds $Hold
