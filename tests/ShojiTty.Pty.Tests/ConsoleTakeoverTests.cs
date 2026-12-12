using System.Text;

namespace ShojiTty.Pty.Tests;

/// <summary>
/// A process that takes over its console (tools/Test-ConsoleTakeover.ps1,
/// run by pwsh on a pseudo console of its own, so it has a terminal): the
/// programs it starts land on the hosted console, the real terminal is
/// reached only through the takeover, and the process gets its terminal back.
/// </summary>
public class ConsoleTakeoverTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(90); // pwsh starts twice on Windows (the relay)

    private static string Pwsh()
    {
        var name = OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh";
        return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator)
            .Select(dir => Path.Combine(dir, name))
            .FirstOrDefault(File.Exists) ?? throw new InvalidOperationException("pwsh is not on PATH.");
    }

    // Above the test output, or under $env:SHOJITTY_ROOT (a build elsewhere: --artifacts-path).
    private static string Script()
    {
        if (Environment.GetEnvironmentVariable("SHOJITTY_ROOT") is { Length: > 0 } root)
        {
            return Path.Combine(root, "tools", "Test-ConsoleTakeover.ps1");
        }

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var script = Path.Combine(dir.FullName, "tools", "Test-ConsoleTakeover.ps1");
            if (File.Exists(script))
            {
                return script;
            }
        }

        throw new FileNotFoundException("tools/Test-ConsoleTakeover.ps1 was not found above the test output.");
    }

    [Fact]
    public async Task Programs_land_on_the_hosted_console_and_the_terminal_comes_back()
    {
        const int terminalColumns = 100, terminalRows = 30;
        var log = Path.Combine(Path.GetTempPath(), $"pwrztree-takeover-{Guid.NewGuid():N}.log");
        var bin = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        var terminal = new PtyStartInfo(Pwsh(), ["-NoProfile", "-NonInteractive", "-File", Script(), "-Bin", bin, "-Log", log])
        {
            Columns = terminalColumns,
            Rows = terminalRows,
        };
        using var timeout = new CancellationTokenSource(Patience);
        using var pty = PseudoConsole.Start(terminal);
        var shown = new Transcript();
        var reading = Task.Run(async () =>
        {
            var buffer = new byte[4096];
            int read;
            while ((read = await pty.Output.ReadAsync(buffer, timeout.Token)) > 0)
            {
                shown.Append(Encoding.UTF8.GetString(buffer, 0, read));
            }
        });

        var exitCode = await pty.WaitForExitAsync(timeout.Token);
        if (OperatingSystem.IsWindows())
        {
            // ConPTY writes its last frame some time after the program ends, and only ends the
            // stream when closed: closed once the last thing the script writes has arrived.
            var lastWritten = "BACK-CONSOLE";
            var poll = TimeSpan.FromMilliseconds(50);
            while (exitCode == 0 && !shown.ToString().Contains(lastWritten, StringComparison.Ordinal) && !timeout.IsCancellationRequested)
            {
                await Task.Delay(poll);
            }

            pty.Dispose();
        }

        await reading.WaitAsync(timeout.Token);
        var report = File.Exists(log) ? await File.ReadAllTextAsync(log) : "(no report)";
        File.Delete(log);

        Assert.Contains($"terminal {terminalColumns}x{terminalRows}", report, StringComparison.Ordinal); // the real terminal's size, through the takeover
        Assert.Contains("START=True", report, StringComparison.Ordinal);                                // Process.Start with inherited handles landed there
        Assert.Contains("SIZE80x25=True", report, StringComparison.Ordinal);                            // and saw the hosted console's size
        var terminalText = shown.ToString();
        // xUnit cuts a long string short: a failure here shows everything the script and the terminal said.
        var story = $"exit code {exitCode}\nreport:\n{report}\nterminal:\n{terminalText}";
        Assert.True(report.Contains("host works", StringComparison.Ordinal), story);
        Assert.True(report.Contains("Console.Out restored=True", StringComparison.Ordinal), story); // the ConsoleWriters scope put the writer back
        Assert.Contains("BACK-NATIVE", terminalText, StringComparison.Ordinal);   // a native program writes to the terminal again
        Assert.Contains("BACK-CONSOLE", terminalText, StringComparison.Ordinal);  // and so does Console.Out
        Assert.DoesNotContain("CHILD-PROCESS-START", terminalText, StringComparison.Ordinal); // what ran on the hosted console never reached it
        Assert.DoesNotContain("ERROR", report, StringComparison.Ordinal);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Contains("TTY=False", report, StringComparison.Ordinal); // /dev/tty did not reach the real terminal
        }
    }
}
