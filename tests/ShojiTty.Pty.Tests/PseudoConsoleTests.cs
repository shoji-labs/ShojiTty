using System.Text;
using System.Text.RegularExpressions;

namespace ShojiTty.Pty.Tests;

/// <summary>A real program on a real pseudo console, on every platform CI runs.</summary>
public class PseudoConsoleTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    // A shell command, run by the platform's shell.
    private static PtyStartInfo Shell(string windows, string unix, int columns = 80, int rows = 24) =>
        OperatingSystem.IsWindows()
            ? new PtyStartInfo("cmd.exe", ["/d", "/c", windows]) { Columns = columns, Rows = rows }
            : new PtyStartInfo("/bin/sh", ["-c", unix]) { Columns = columns, Rows = rows };

    // Everything the program writes until the console ends, and its exit code.
    // whileRunning is given what it has written so far, to wait for the program
    // to get somewhere before acting on it: a fixed delay is a guess a busy
    // machine proves wrong.
    private static async Task<(string Output, int Code)> RunAsync(PseudoConsole pty, Func<Transcript, Task>? whileRunning = null)
    {
        using var timeout = new CancellationTokenSource(Patience);
        var written = new Transcript();
        var reading = ReadAllAsync(pty, written, timeout.Token);
        if (whileRunning is not null)
        {
            await whileRunning(written);
        }

        var code = await pty.WaitForExitAsync(timeout.Token);
        if (OperatingSystem.IsWindows())
        {
            await Task.Delay(300, timeout.Token); // ConPTY flushes its last frame after the program ends
            pty.Dispose();                         // and only ends the stream when closed
        }

        await reading.WaitAsync(timeout.Token);
        return (written.ToString(), code);
    }

    private static async Task ReadAllAsync(PseudoConsole pty, Transcript written, CancellationToken cancellationToken)
    {
        var buffer = new byte[4096];
        int read;
        while ((read = await pty.Output.ReadAsync(buffer, cancellationToken)) > 0)
        {
            written.Append(Encoding.UTF8.GetString(buffer, 0, read));
        }
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out");
            await Task.Delay(50);
        }
    }

    // What the program has written so far: appended by the reading task, looked at by the test.
    private sealed class Transcript
    {
        private readonly StringBuilder _text = new();

        public void Append(string more)
        {
            lock (_text)
            {
                _text.Append(more);
            }
        }

        public override string ToString()
        {
            lock (_text)
            {
                return _text.ToString();
            }
        }
    }

    [Fact]
    public async Task A_program_writes_to_the_console_and_its_exit_code_comes_back()
    {
        using var pty = PseudoConsole.Start(Shell("echo hello-pty& exit 3", "echo hello-pty; exit 3"));

        var (output, code) = await RunAsync(pty);

        Assert.Contains("hello-pty", output, StringComparison.Ordinal);
        Assert.Equal(3, code);
    }

    [Fact]
    public async Task What_is_written_to_Input_is_typed_into_the_program()
    {
        using var pty = PseudoConsole.Start(Shell("set /p X=& call echo got:%X%", "read x; echo got:$x"));

        var (output, _) = await RunAsync(pty, async _ =>
        {
            await Task.Delay(500);
            await pty.Input.WriteAsync("abc\r"u8.ToArray());
        });

        Assert.Contains("got:abc", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_program_sees_the_console_size_and_its_changes()
    {
        var unix = "stty size; read x; stty size";
        var windows = "mode con& set /p X=& mode con";
        using var pty = PseudoConsole.Start(Shell(windows, unix, columns: 60, rows: 20));

        var firstSize = OperatingSystem.IsWindows() ? @"Columns:\s+60" : "20 60";

        var (output, _) = await RunAsync(pty, async written =>
        {
            // Resized before the program printed its first size, it would print the new one twice.
            await WaitForAsync(() => Regex.IsMatch(written.ToString(), firstSize));
            pty.Resize(100, 30);
            await Task.Delay(500);
            await pty.Input.WriteAsync("\r"u8.ToArray());
        });

        if (OperatingSystem.IsWindows())
        {
            Assert.Matches(@"Lines:\s+20", output);
            Assert.Matches(@"Columns:\s+60", output);
            Assert.Matches(@"Lines:\s+30", output);
            Assert.Matches(@"Columns:\s+100", output);
        }
        else
        {
            Assert.Contains("20 60", output, StringComparison.Ordinal);
            Assert.Contains("30 100", output, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task On_Unix_the_pty_is_the_programs_controlling_terminal()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // ConPTY has no sessions; covered by the other tests
        }

        // tty names the terminal; ps shows it as the process's controlling one.
        using var pty = PseudoConsole.Start(Shell(string.Empty, "tty; ps -o tty= -p $$"));

        var (output, code) = await RunAsync(pty);

        Assert.Equal(0, code);
        Assert.DoesNotContain("not a tty", output, StringComparison.Ordinal);
        Assert.DoesNotContain("?", output.Split('\n').Last(l => l.Trim().Length > 0), StringComparison.Ordinal);
    }

    [Fact]
    public async Task On_Unix_Ctrl_C_interrupts_the_program()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var pty = PseudoConsole.Start(new PtyStartInfo("/bin/sh", ["-c", "sleep 30"]));
        var started = DateTime.UtcNow;

        var (_, code) = await RunAsync(pty, async _ =>
        {
            await Task.Delay(500);
            await pty.Input.WriteAsync("\u0003"u8.ToArray()); // the line discipline turns it into SIGINT
        });

        Assert.Equal(128 + 2, code);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Kill_ends_the_program()
    {
        using var pty = PseudoConsole.Start(Shell("ping -n 30 127.0.0.1", "sleep 30"));
        var reading = ReadAllAsync(pty, new Transcript(), CancellationToken.None);

        await Task.Delay(500);
        pty.Kill();
        var code = await pty.WaitForExitAsync().WaitAsync(Patience);

        Assert.NotEqual(0, code);
        pty.Dispose();
        await reading.WaitAsync(Patience);
    }

    [Fact]
    public async Task The_working_directory_and_environment_are_the_given_ones()
    {
        var directory = Directory.CreateTempSubdirectory("pwrztree-pty-").FullName;
        try
        {
            var info = Shell("cd& echo %PTY_TEST%", "pwd; echo $PTY_TEST") with
            {
                WorkingDirectory = directory,
                Environment = new Dictionary<string, string?> { ["PTY_TEST"] = "from-the-test" },
            };
            using var pty = PseudoConsole.Start(info);

            var (output, _) = await RunAsync(pty);

            Assert.Contains("from-the-test", output, StringComparison.Ordinal);
            Assert.Contains(Path.GetFileName(directory), output, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory);
        }
    }

    [Fact]
    public void Windows_arguments_are_quoted_the_way_argv_splits_them()
    {
        Assert.Equal("a.exe plain \"two words\" \"\" \"q\\\"uote\" tail\\ \"end s\\\\\"\0",
            WindowsCommandLine.For("a.exe", ["plain", "two words", "", "q\"uote", "tail\\", "end s\\"]));
    }
}
