namespace ShojiTty.Controls;

/// <summary>
/// What a piece of source text is, for its colour: each is a <see cref="Theme"/>
/// role of the same name (<see cref="Theme.Syntax"/>), so every theme colours code.
/// </summary>
public enum SyntaxRole
{
    /// <summary>Plain text: the view's own colour.</summary>
    None,

    /// <summary>A comment.</summary>
    Comment,

    /// <summary>A keyword (<c>if</c>, <c>public</c>, <c>function</c>).</summary>
    Keyword,

    /// <summary>A string, its quotes and escapes.</summary>
    StringLiteral,

    /// <summary>A number.</summary>
    NumberLiteral,

    /// <summary>A language constant (<c>true</c>, <c>null</c>, <c>$null</c>).</summary>
    Constant,

    /// <summary>A type, class or interface name.</summary>
    TypeName,

    /// <summary>A function or method name.</summary>
    FunctionName,

    /// <summary>A variable or parameter.</summary>
    VariableName,

    /// <summary>A markup tag (XML, HTML).</summary>
    TagName,

    /// <summary>A markup attribute.</summary>
    AttributeName,

    /// <summary>A heading (Markdown).</summary>
    Heading,
}

/// <summary>A run of a line's text in one role, in characters of the line.</summary>
/// <param name="Start">The first character.</param>
/// <param name="Length">How many characters.</param>
/// <param name="Role">What it is.</param>
public readonly record struct SyntaxSpan(int Start, int Length, SyntaxRole Role);

/// <summary>A line's colours, and the state the next line starts from.</summary>
/// <param name="Spans">Its runs, in order, none overlapping; text not in one is plain.</param>
/// <param name="EndState">The colorizer's state after the line (a comment or string still open), for the next line.</param>
public sealed record ColorizedLine(IReadOnlyList<SyntaxSpan> Spans, object? EndState)
{
    /// <summary>A line with no colours, which starts the next one afresh.</summary>
    public static ColorizedLine Plain { get; } = new([], null);
}

/// <summary>
/// Colours source text a line at a time, so a view of a file of any size
/// colours only what it shows: each line is given the state the line before
/// it ended in (a block comment still open), and returns its own.
/// </summary>
/// <remarks>The state is the colorizer's own, opaque to the caller; null starts afresh, as at the top of a file.</remarks>
public interface ILineColorizer
{
    /// <summary>The language, as people name it (<c>C#</c>, <c>PowerShell</c>, <c>MSBuild</c>).</summary>
    string Language { get; }

    /// <summary>Colours <paramref name="line"/> (without its line end), starting from <paramref name="state"/>.</summary>
    ColorizedLine Colorize(string line, object? state);
}
