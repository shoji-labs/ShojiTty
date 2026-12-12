using Markdig;
using Markdig.Extensions.Yaml;
using Markdig.Syntax;
using ShojiTty.Controls;

namespace ShojiTty.Markdown;

/// <summary>
/// A Markdown document for a view: read and parsed off the UI thread (its
/// code blocks coloured then too), laid out to whatever width the view has.
/// </summary>
/// <remarks>
/// CommonMark, with GitHub's pipe tables, task lists, strikethrough,
/// autolinks and heading anchors, footnotes and YAML front matter. The whole
/// text is parsed at once; laying it out is quick, and is kept for the last width.
/// </remarks>
public sealed class MarkdownSource : IDocumentSource
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseGridTables()
        .UseTaskLists()
        .UseEmphasisExtras(Markdig.Extensions.EmphasisExtras.EmphasisExtraOptions.Strikethrough)
        .UseAutoLinks()
        .UseAutoIdentifiers(Markdig.Extensions.AutoIdentifiers.AutoIdentifierOptions.GitHub)
        .UseFootnotes()
        .UseYamlFrontMatter()
        .Build();

    private readonly Task<Parsed> _parsed;
    private DocumentLayout? _laidOut;

    /// <summary>
    /// The document <paramref name="text"/> will hold; <paramref name="colorizer"/>
    /// gives a code block's colours by its language's name (<c>powershell</c>,
    /// <c>cs</c>, <c>json</c>; null: plain).
    /// </summary>
    public MarkdownSource(Task<string> text, Func<string, ILineColorizer?>? colorizer = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        _parsed = ParseAsync(text, colorizer);
    }

    /// <summary>The document of <paramref name="text"/>, parsed at once (tests, small documents).</summary>
    public static MarkdownSource Of(string text, Func<string, ILineColorizer?>? colorizer = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var source = new MarkdownSource(Task.FromResult(text), colorizer);
        source._parsed.Wait();
        return source;
    }

    /// <inheritdoc/>
    public Task Reading => _parsed;

    /// <inheritdoc/>
    public string? Status => _parsed.IsFaulted ? _parsed.Exception!.GetBaseException().Message : null;

    /// <inheritdoc/>
    public DocumentLayout Lay(int width)
    {
        if (!_parsed.IsCompletedSuccessfully || width <= 0)
        {
            return DocumentLayout.Empty;
        }

        if (_laidOut is not { } laidOut || laidOut.Width != width)
        {
            laidOut = new MarkdownLayout(width, _parsed.Result.Code).Lay(_parsed.Result.Document);
            _laidOut = laidOut;
        }

        return laidOut;
    }

    private static async Task<Parsed> ParseAsync(Task<string> text, Func<string, ILineColorizer?>? colorizer)
    {
        var markdown = await text.ConfigureAwait(false);
        return await Task.Run(() => Parse(markdown, colorizer)).ConfigureAwait(false);
    }

    private static Parsed Parse(string markdown, Func<string, ILineColorizer?>? colorizer)
    {
        var document = Markdig.Markdown.Parse(markdown, Pipeline);
        var code = new Dictionary<LeafBlock, IReadOnlyList<ColorizedLine>>();
        if (colorizer is not null)
        {
            foreach (var block in document.Descendants<LeafBlock>())
            {
                if (LanguageOf(block) is { } language && colorizer(language) is { } colors)
                {
                    code[block] = Colorize(block, colors);
                }
            }
        }

        return new Parsed(document, code);
    }

    // The language a code block says it is in: a fence's first word, YAML front matter, raw HTML.
    private static string? LanguageOf(LeafBlock block) => block switch
    {
        FencedCodeBlock { Info: { Length: > 0 } info } => info.Split(' ', 2)[0],
        YamlFrontMatterBlock => "yaml",
        HtmlBlock => "html",
        _ => null,
    };

    // Each line from the state the line above it ended in.
    private static List<ColorizedLine> Colorize(LeafBlock block, ILineColorizer colors)
    {
        var lines = new List<ColorizedLine>(block.Lines.Count);
        object? state = null;
        foreach (var line in MarkdownLayout.SourceLines(block))
        {
            var colored = colors.Colorize(line, state);
            lines.Add(colored);
            state = colored.EndState;
        }

        return lines;
    }

    private sealed record Parsed(MarkdownDocument Document, IReadOnlyDictionary<LeafBlock, IReadOnlyList<ColorizedLine>> Code);
}
