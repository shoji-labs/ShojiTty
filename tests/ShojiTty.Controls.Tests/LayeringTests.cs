namespace ShojiTty.Controls.Tests;

/// <summary>
/// The low-level terminal write component (ShojiTty.Terminal) stays separate
/// from the UI component (ShojiTty.Controls): Controls → Terminal only, and
/// Controls draws into a Canvas but never writes to the terminal.
/// </summary>
public class LayeringTests
{
    // Terminal APIs that put bytes on the wire; the host does that, never a control.
    private static readonly string[] TerminalWriteApis =
        ["BeginWrite", "SurfaceRenderer", "ForConsole", "new Terminal(", "UseAlternateScreen", "SetScrollRegion", "EnableMouse", "Console."];

    [Fact]
    public void Terminal_does_not_depend_on_the_controls()
    {
        var terminal = typeof(Terminal.Surface).Assembly;
        Assert.DoesNotContain(terminal.GetReferencedAssemblies(), a => a.Name == "ShojiTty.Controls");

        var offenders = SourceLines("ShojiTty.Terminal")
            .Where(l => l.Text.Contains("ShojiTty.Controls", StringComparison.Ordinal))
            .ToList();
        Assert.True(offenders.Count == 0, "Terminal mentions the controls:" + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Theory]
    [InlineData("ShojiTty.Controls")]
    public void Controls_never_write_to_the_terminal(string project)
    {
        var offenders = SourceLines(project)
            .Where(l => !l.Text.TrimStart().StartsWith("///", StringComparison.Ordinal))
            .Where(l => TerminalWriteApis.Any(api => l.Text.Contains(api, StringComparison.Ordinal)))
            .ToList();

        Assert.True(offenders.Count == 0,
            "Controls draw into a Canvas; putting frames on the terminal is the host's job:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    private static IEnumerable<(string Where, string Text)> SourceLines(string project)
    {
        var dir = Path.Combine(RepoRoot(), "src", project);
        var obj = $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}";
        return Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(obj, StringComparison.Ordinal))
            .SelectMany(f => File.ReadAllLines(f).Select((text, i) => ($"{Path.GetFileName(f)}:{i + 1}", text)));
    }

    private static string RepoRoot([System.Runtime.CompilerServices.CallerFilePath] string thisFile = "")
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(thisFile)!);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShojiTty.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException($"Repository root (ShojiTty.slnx) not found above {thisFile}.");
    }
}
