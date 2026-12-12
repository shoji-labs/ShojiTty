using System.Text;
using ShojiTty.Controls;
using ShojiTty.Markdown;
using ShojiTty.Pty;
using ShojiTty.Syntax;
using ShojiTty.Terminal;

// Uses each library the way a program would, and exits with the number of
// checks that failed: 0 when the libraries work compiled ahead of time.
var failed = 0;
Check("Controls draws a pane's frame on a Terminal surface", PaneFrameIsDrawn);
Check("Markdown lays out a heading", HeadingIsLaidOut);
Check("Syntax colours a C# keyword", KeywordIsColoured);
Check("Pty runs a program on a pseudo console", ProgramRunsOnAPseudoConsole);
return failed;

void Check(string what, Func<bool> works)
{
    string result;
    try
    {
        result = works() ? "ok" : "FAILED";
    }
    catch (Exception ex)
    {
        result = $"FAILED: {ex}";
    }

    if (result != "ok")
    {
        failed++;
    }

    Console.WriteLine($"{result}: {what}");
}

static bool PaneFrameIsDrawn()
{
    const int rows = 10, columns = 40, titleRow = 2;
    const string title = "native";
    var screen = new Screen(rows, columns, new UiThread());
    screen.Add(new TerminalPane { Bounds = new Rect(titleRow, 0, rows - titleRow, columns), Title = title });
    var surface = new Surface(rows, columns);
    screen.Render(surface);
    return surface.RowText(titleRow).Contains(title, StringComparison.Ordinal);
}

static bool HeadingIsLaidOut()
{
    const int width = 40;
    const string title = "Getting started";
    return MarkdownSource.Of($"# {title}", null).Lay(width).Lines[0].Text == title;
}

static bool KeywordIsColoured()
{
    const string line = "public class Viewer";
    var colorizer = new SyntaxCatalog().ForFile("Program.cs");
    return colorizer is not null && colorizer.Colorize(line, null).Spans.Any(s => s.Role == SyntaxRole.Keyword);
}

static bool ProgramRunsOnAPseudoConsole()
{
    const string said = "PTY-SAYS-HELLO";
    var patience = TimeSpan.FromSeconds(20);
    var info = OperatingSystem.IsWindows()
        ? new PtyStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), ["/c", $"echo {said}"])
        : new PtyStartInfo("/bin/sh", ["-c", $"echo {said}"]);
    using var pty = PseudoConsole.Start(info);
    var heard = new StringBuilder();
    var reading = Task.Run(() =>
    {
        var buffer = new byte[4096];
        int read;
        while ((read = Read(pty.Output, buffer)) > 0)
        {
            lock (heard)
            {
                heard.Append(Encoding.UTF8.GetString(buffer, 0, read));
            }
        }
    });

    var until = DateTime.UtcNow + patience;
    while (DateTime.UtcNow < until && !Heard())
    {
        Thread.Sleep(20);
    }

    pty.Kill();
    return Heard();

    bool Heard()
    {
        lock (heard)
        {
            return heard.ToString().Contains(said, StringComparison.Ordinal);
        }
    }
}

// The end of a pseudo console is an error on some systems, not a zero read.
static int Read(Stream stream, byte[] buffer)
{
    try
    {
        return stream.Read(buffer, 0, buffer.Length);
    }
    catch (IOException)
    {
        return 0;
    }
}
