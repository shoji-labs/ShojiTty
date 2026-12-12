namespace ShojiTty.Controls;

/// <summary>What a piece of a document is, for its colour (a <see cref="Theme"/> role each).</summary>
public enum DocumentRole
{
    /// <summary>Running text.</summary>
    Text,

    /// <summary>A heading's text.</summary>
    Heading,

    /// <summary>Code in running text.</summary>
    Code,

    /// <summary>A code block's text (its <see cref="DocumentRun.Syntax"/> colours it).</summary>
    CodeBlock,

    /// <summary>A link's text.</summary>
    Link,

    /// <summary>What the layout draws around the text: bullets, numbers, a quote's bar, rules, a table's lines.</summary>
    Marker,

    /// <summary>A quote's text.</summary>
    Quote,

    /// <summary>A table's header row.</summary>
    TableHeader,
}

/// <summary>How a run's text is set, on top of its role.</summary>
[Flags]
public enum DocumentEmphasis
{
    /// <summary>As its role.</summary>
    None = 0,

    /// <summary>Bold (strong emphasis).</summary>
    Bold = 1,

    /// <summary>Italic (emphasis).</summary>
    Italic = 2,

    /// <summary>Struck through.</summary>
    Strikethrough = 4,

    /// <summary>Underlined (a table's rows: their lines cost no rows).</summary>
    Underline = 8,
}

/// <summary>A piece of a laid-out line: text with no line breaks or control characters, in one style.</summary>
/// <param name="Text">What is drawn.</param>
/// <param name="Role">What it is.</param>
/// <param name="Emphasis">How it is set on top of that.</param>
/// <param name="Syntax">In a code block, its source colour.</param>
/// <param name="Link">Where it links to: <c>#anchor</c> inside the document, an absolute URI, or a path relative to the document.</param>
public readonly record struct DocumentRun(
    string Text,
    DocumentRole Role = DocumentRole.Text,
    DocumentEmphasis Emphasis = DocumentEmphasis.None,
    SyntaxRole Syntax = SyntaxRole.None,
    string? Link = null);

/// <summary>One row of a laid-out document.</summary>
/// <param name="Runs">Its pieces, left to right; together never wider than the layout's width.</param>
public sealed record DocumentLine(IReadOnlyList<DocumentRun> Runs)
{
    /// <summary>A blank row.</summary>
    public static DocumentLine Blank { get; } = new([]);

    /// <summary>Its text alone (what a search looks through).</summary>
    public string Text => string.Concat(Runs.Select(r => r.Text));
}

/// <summary>A heading of a document, for its table of contents.</summary>
/// <param name="Level">1 for the top level.</param>
/// <param name="Text">Its text.</param>
/// <param name="Line">The row it starts on.</param>
/// <param name="Anchor">The name links reach it by (<c>#anchor</c>), or null.</param>
public sealed record DocumentHeading(int Level, string Text, int Line, string? Anchor);

/// <summary>A document laid out to a width: its rows, and its headings.</summary>
/// <param name="Width">The width it was laid out to.</param>
/// <param name="Lines">The rows.</param>
/// <param name="Headings">The headings, in order.</param>
public sealed record DocumentLayout(int Width, IReadOnlyList<DocumentLine> Lines, IReadOnlyList<DocumentHeading> Headings)
{
    /// <summary>Nothing to show.</summary>
    public static DocumentLayout Empty { get; } = new(0, [], []);

    /// <summary>The row a <c>#anchor</c> link goes to (a heading's), or null.</summary>
    public int? LineOf(string anchor)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        var name = anchor.TrimStart('#');
        return Headings.FirstOrDefault(h => string.Equals(h.Anchor, name, StringComparison.OrdinalIgnoreCase))?.Line;
    }
}

/// <summary>
/// A document a view lays out to its width (a Markdown file's): it may still
/// be reading, and is laid out again when the width changes.
/// </summary>
/// <remarks>Read on the UI thread; implementations read and parse on another.</remarks>
public interface IDocumentSource
{
    /// <summary>The reading and parsing: completes when the document can be laid out, faults when it could not be read.</summary>
    Task Reading { get; }

    /// <summary>What the source says of itself (its format, a problem), or null.</summary>
    string? Status { get; }

    /// <summary>The document laid out to <paramref name="width"/> cells; <see cref="DocumentLayout.Empty"/> until <see cref="Reading"/> completes.</summary>
    DocumentLayout Lay(int width);
}
