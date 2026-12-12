using System.Text.RegularExpressions;

namespace ShojiTty.Terminal.Tests;

/// <summary>Design rules that are checked mechanically.</summary>
public partial class ArchitectureTests
{
    /// <summary>The Vt layer: the only files allowed to contain escape sequences (Vt.cs, VtInput.cs, ...).</summary>
    private static bool IsVtLayer(string path) =>
        Path.GetFileName(path).StartsWith("Vt", StringComparison.Ordinal);

    // The escape character in any of its C# spellings, or a char cast to 27.
    [GeneratedRegex(@"\\x0*1[bB]|\\u001[bB]|\\U0000001[bB]|\\e(?![a-zA-Z])|\(char\)\s*(27|0x1[bB])\b")]
    private static partial Regex EscapePattern();

    [Fact]
    public void Escape_sequences_exist_only_in_the_Vt_layer()
    {
        var src = Path.Combine(RepoRoot(), "src");
        var offenders = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => !IsVtLayer(f))
            .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (File: f, Line: i + 1, Text: line)))
            .Where(l => EscapePattern().IsMatch(l.Text))
            .Select(l => $"{Path.GetRelativePath(src, l.File)}:{l.Line}: {l.Text.Trim()}")
            .ToList();

        Assert.True(offenders.Count == 0,
            "Escape sequences outside the Vt layer (move them into a Vt*.cs file behind a named method):"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void The_pattern_recognises_every_spelling()
    {
        foreach (var sample in new[] { "\"\\x1b[\"", "\"\\u001B\"", "\"\\e[0m\"", "(char)27", "(char) 0x1b" })
        {
            Assert.Matches(EscapePattern(), sample);
        }

        Assert.DoesNotMatch(EscapePattern(), "\"\\exec\"");
    }

    [Fact]
    public void Native_imports_exist_only_in_NativeMethods()
    {
        var src = Path.Combine(RepoRoot(), "src");
        var offenders = SourceLines(src)
            .Where(l => !string.Equals(Path.GetFileName(l.File), "NativeMethods.cs", StringComparison.Ordinal))
            .Where(l => l.Text.Contains("[DllImport", StringComparison.Ordinal) || l.Text.Contains("[LibraryImport", StringComparison.Ordinal))
            .Select(l => $"{Path.GetRelativePath(src, l.File)}:{l.Line}: {l.Text.Trim()}")
            .ToList();

        Assert.True(offenders.Count == 0,
            "Native calls outside NativeMethods.cs (the one platform-specific file):"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    private static IEnumerable<(string File, int Line, string Text)> SourceLines(string src) =>
        Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (File: f, Line: i + 1, Text: line)));

    /// <summary>
    /// The repository root, found from this source file's own path, not from
    /// the test binary (which may be built anywhere, e.g. --artifacts-path).
    /// </summary>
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
