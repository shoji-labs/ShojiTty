using System.Runtime.InteropServices;
using System.Text;
using ShojiTty.Controls;
using ShojiTty.Markdown;
using ShojiTty.Pty;
using ShojiTty.Syntax;
using ShojiTty.Terminal;

namespace ShojiTty.NativeAot;

/// <summary>
/// The native library's export: uses each library the way a program would
/// and returns the number of checks that failed, 0 when the libraries work
/// compiled ahead of time. Each check's result goes to standard output.
/// </summary>
public static class SelfTest
{
    [UnmanagedCallersOnly(EntryPoint = "self_test")]
    public static int Run()
    {
        var failed = 0;
        failed += Check("Controls draws a pane's frame on a Terminal surface", PaneFrameIsDrawn);
        failed += Check("Markdown lays out a heading", HeadingIsLaidOut);
        failed += Check("Syntax colours a C# keyword", KeywordIsColoured);
        failed += Check("Pty runs a program on a pseudo console", ProgramRunsOnAPseudoConsole);
        failed += Check("Terminal keeps a program's screen, wide characters too", ScreenModelKeepsTheScreen);
        return failed;
    }

    // 1 when the check failed. No exception may leave an export: it would end the host.
    private static int Check(string what, Func<bool> works)
    {
        string result;
        try
        {
            result = works() ? "ok" : "FAILED";
        }
#pragma warning disable CA1031 // whatever went wrong is the check's result
        catch (Exception ex)
#pragma warning restore CA1031
        {
            result = $"FAILED: {ex}";
        }

        Console.WriteLine($"{result}: {what}");
        return result == "ok" ? 0 : 1;
    }

    private static bool PaneFrameIsDrawn()
    {
        const int rows = 10, columns = 40, titleRow = 2;
        const string title = "native";
        var screen = new Screen(rows, columns, new UiThread());
        screen.Add(new TerminalPane { Bounds = new Rect(titleRow, 0, rows - titleRow, columns), Title = title });
        var surface = new Surface(rows, columns);
        screen.Render(surface);
        return surface.RowText(titleRow).Contains(title, StringComparison.Ordinal);
    }

    private static bool ScreenModelKeepsTheScreen()
    {
        const int rows = 2, columns = 4, history = 10;
        const string text = "あa";
        var model = new ScreenModel(rows, columns, history);
        model.Write(Encoding.UTF8.GetBytes(text));
        return model.LineText(0) == text && model.Cell(0, 0).Width == 2;
    }

    private static bool HeadingIsLaidOut()
    {
        const int width = 40;
        const string title = "Getting started";
        return MarkdownSource.Of($"# {title}", null).Lay(width).Lines[0].Text == title;
    }

    private static bool KeywordIsColoured()
    {
        const string line = "public class Viewer";
        var colorizer = new SyntaxCatalog().ForFile("Program.cs");
        return colorizer is not null && colorizer.Colorize(line, null).Spans.Any(s => s.Role == SyntaxRole.Keyword);
    }

    private static bool ProgramRunsOnAPseudoConsole()
    {
        const string said = "PTY-SAYS-HELLO";
        var patience = TimeSpan.FromSeconds(20);
        var poll = TimeSpan.FromMilliseconds(20);
        var info = OperatingSystem.IsWindows()
            ? new PtyStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), ["/c", $"echo {said}"])
            : new PtyStartInfo("/bin/sh", ["-c", $"echo {said}"]);
        using var pty = PseudoConsole.Start(info);
        var heard = new StringBuilder();
        Task.Run(() => Listen(pty.Output, heard));

        var until = DateTime.UtcNow + patience;
        while (DateTime.UtcNow < until && !Heard(heard, said))
        {
            Thread.Sleep(poll);
        }

        pty.Kill();
        return Heard(heard, said);
    }

    private static bool Heard(StringBuilder heard, string said)
    {
        lock (heard)
        {
            return heard.ToString().Contains(said, StringComparison.Ordinal);
        }
    }

    // The end of a pseudo console is an error on some systems, not a zero read.
    private static void Listen(Stream output, StringBuilder heard)
    {
        var buffer = new byte[4096];
        try
        {
            int read;
            while ((read = output.Read(buffer, 0, buffer.Length)) > 0)
            {
                lock (heard)
                {
                    heard.Append(Encoding.UTF8.GetString(buffer, 0, read));
                }
            }
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
