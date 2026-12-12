using System.Globalization;
using System.Text;
using Markdig.Extensions.Footnotes;
using Markdig.Renderers.Html;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using ShojiTty.Controls;
using ShojiTty.Terminal;

namespace ShojiTty.Markdown;

/// <summary>
/// A parsed Markdown document laid out to a width: paragraphs wrapped at
/// words, lists and quotes indented under their marks, tables fitted with
/// their lines, code blocks in their colours, cut where too wide.
/// </summary>
internal sealed class MarkdownLayout(int width, IReadOnlyDictionary<LeafBlock, IReadOnlyList<ColorizedLine>> code)
{
    private const string Break = "\n";       // a hard line break among a paragraph's runs
    private const string ControlMark = "·";  // nothing in a file reaches the terminal as a command
    private const int TabWidth = 4;
    private const int Padding = 1;           // a table cell's blank on each side
    private const int NarrowestColumn = 3;
    private const string QuoteBar = "┃ ";
    private const string CodeBar = "│ ";
    private const string Unchecked = "☐";
    private const string Checked = "☒";
    private static readonly string[] Bullets = ["•", "◦", "-"];

    private readonly List<DocumentLine> _lines = [];
    private readonly List<DocumentHeading> _headings = [];
    private int _listDepth;

    public DocumentLayout Lay(MarkdownDocument document)
    {
        Blocks(document, Prefix.None, DocumentRole.Text, tight: false);
        while (_lines.Count > 0 && _lines[^1].Runs.Count == 0)
        {
            _lines.RemoveAt(_lines.Count - 1);
        }

        return new DocumentLayout(width, _lines, _headings);
    }

    /// <summary>A code block's source lines, as written.</summary>
    internal static List<string> SourceLines(LeafBlock block)
    {
        var lines = new List<string>(block.Lines.Count);
        for (var i = 0; i < block.Lines.Count; i++)
        {
            lines.Add(block.Lines.Lines[i].Slice.ToString());
        }

        return lines;
    }

    // A container's blocks, a blank row between them (none in a tight list).
    private void Blocks(ContainerBlock container, Prefix prefix, DocumentRole role, bool tight)
    {
        var first = true;
        foreach (var block in container)
        {
            if (block is LinkReferenceDefinitionGroup or BlankLineBlock or HtmlBlock { Type: HtmlBlockType.Comment })
            {
                continue;
            }

            if (!first && !tight)
            {
                Blank(prefix);
            }

            first = false;
            Block(block, prefix, role);
        }
    }

    private void Block(Block block, Prefix prefix, DocumentRole role)
    {
        switch (block)
        {
            case HeadingBlock heading:
                Heading(heading, prefix);
                break;
            case ThematicBreakBlock:
                Emit(prefix, [new DocumentRun(new string('─', Available(prefix)), DocumentRole.Marker)]);
                break;
            case QuoteBlock quote:
                Blocks(quote, prefix.Then(QuoteBar, QuoteBar), DocumentRole.Quote, tight: false);
                break;
            case ListBlock list:
                List(list, prefix, role);
                break;
            case Table table:
                Table(table, prefix);
                break;
            case FootnoteGroup footnotes:
                Footnotes(footnotes, prefix, role);
                break;
            case CodeBlock or HtmlBlock:
                Code((LeafBlock)block, prefix);
                break;
            case ContainerBlock container:
                Blocks(container, prefix, role, tight: false);
                break;
            case LeafBlock { Inline: { } inline }:
                Wrap(Inlines(inline, new Context(role)), prefix);
                break;
            case LeafBlock leaf:
                Code(leaf, prefix);
                break;
        }
    }

    // The heading's text, a rule under the top two levels; kept for the table of contents.
    private void Heading(HeadingBlock heading, Prefix prefix)
    {
        var runs = Inlines(heading.Inline, new Context(DocumentRole.Heading, DocumentEmphasis.Bold));
        _headings.Add(new DocumentHeading(heading.Level, Sanitize(string.Concat(runs.Select(r => r.Text == Break ? " " : r.Text))).Trim(), _lines.Count, heading.GetAttributes().Id));
        Wrap(runs, prefix);
        if (heading.Level <= 2)
        {
            Emit(prefix, [new DocumentRun(new string(heading.Level == 1 ? '═' : '─', Available(prefix)), DocumentRole.Marker)]);
        }
    }

    // Each item under its bullet, number or check box; items of a nested list under the next bullet.
    private void List(ListBlock list, Prefix prefix, DocumentRole role)
    {
        var items = list.OfType<ListItemBlock>().ToList();
        if (items.Count == 0)
        {
            return;
        }

        _listDepth++;
        var start = list.IsOrdered && int.TryParse(list.OrderedStart, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : 1;
        var marks = items.Select((item, i) =>
            TaskOf(item) is { } task ? (task.Checked ? Checked : Unchecked)
            : list.IsOrdered ? string.Create(CultureInfo.InvariantCulture, $"{start + i}{list.OrderedDelimiter}")
            : Bullets[(_listDepth - 1) % Bullets.Length]).ToList();
        var markWidth = marks.Max(TextCells.Width) + 1;
        var tight = !list.IsLoose;
        for (var i = 0; i < items.Count; i++)
        {
            if (i > 0 && !tight)
            {
                Blank(prefix);
            }

            var mark = marks[i] + new string(' ', markWidth - TextCells.Width(marks[i]));
            Blocks(items[i], prefix.Then(mark, new string(' ', markWidth)), role, tight);
        }

        _listDepth--;
    }

    // A task item's check box: the task list mark that starts its first paragraph.
    private static TaskList? TaskOf(ListItemBlock item) =>
        item.FirstOrDefault() is ParagraphBlock { Inline.FirstChild: TaskList task } ? task : null;

    // A table as the grid draws one: columns divided by lines, every row underlined.
    private void Table(Table table, Prefix prefix)
    {
        var rows = table.OfType<TableRow>().Select(row => (row.IsHeader, Cells: row.OfType<TableCell>().Select(CellRuns).ToList())).ToList();
        var columns = rows.Count == 0 ? 0 : rows.Max(r => r.Cells.Count);
        if (columns == 0)
        {
            return;
        }

        var widths = new int[columns];
        foreach (var (_, cells) in rows)
        {
            for (var c = 0; c < cells.Count; c++)
            {
                widths[c] = Math.Max(widths[c], Math.Max(1, Cells(cells[c])));
            }
        }

        // The widest column gives way first, down to a few cells each.
        var available = Available(prefix);
        while (widths.Sum() + (columns * 2 * Padding) + columns + 1 > available && widths.Max() > NarrowestColumn)
        {
            widths[Array.IndexOf(widths, widths.Max())]--;
        }

        foreach (var (isHeader, cells) in rows)
        {
            var line = new List<DocumentRun> { new("│", DocumentRole.Marker, DocumentEmphasis.Underline) };
            for (var c = 0; c < columns; c++)
            {
                var role = isHeader ? DocumentRole.TableHeader : DocumentRole.Text;
                var emphasis = DocumentEmphasis.Underline | (isHeader ? DocumentEmphasis.Bold : DocumentEmphasis.None);
                var content = c < cells.Count ? Truncate(cells[c], widths[c]) : [];
                var room = widths[c] - Cells(content);
                var before = Padding + (AlignmentOf(table, c) switch { TableColumnAlign.Right => room, TableColumnAlign.Center => room / 2, _ => 0 });
                var after = (2 * Padding) + room - before;
                line.Add(new DocumentRun(new string(' ', before), role, emphasis));
                line.AddRange(content.Select(r => r with { Emphasis = r.Emphasis | emphasis, Role = r.Role == DocumentRole.Text ? role : r.Role }));
                line.Add(new DocumentRun(new string(' ', after), role, emphasis));
                line.Add(new DocumentRun("│", DocumentRole.Marker, DocumentEmphasis.Underline));
            }

            Emit(prefix, Truncate(line, available));
        }
    }

    private static TableColumnAlign? AlignmentOf(Table table, int column) =>
        column < table.ColumnDefinitions.Count ? table.ColumnDefinitions[column].Alignment : null;

    // A cell's text on one line.
    private static List<DocumentRun> CellRuns(TableCell cell)
    {
        var runs = new List<DocumentRun>();
        foreach (var leaf in cell.OfType<LeafBlock>())
        {
            if (runs.Count > 0)
            {
                runs.Add(new DocumentRun(" "));
            }

            runs.AddRange(leaf.Inline is { } inline ? Inlines(inline, new Context(DocumentRole.Text)).Select(r => r.Text == Break ? r with { Text = " " } : r) : []);
        }

        return runs.Select(r => r with { Text = Sanitize(r.Text) }).ToList();
    }

    // Footnotes at the end, each under its number.
    private void Footnotes(FootnoteGroup footnotes, Prefix prefix, DocumentRole role)
    {
        Emit(prefix, [new DocumentRun(new string('─', Math.Min(Available(prefix), 12)), DocumentRole.Marker)]);
        foreach (var footnote in footnotes.OfType<Footnote>())
        {
            var mark = string.Create(CultureInfo.InvariantCulture, $"[{footnote.Order}] ");
            Blocks(footnote, prefix.Then(mark, new string(' ', TextCells.Width(mark))), role, tight: true);
        }
    }

    // A code block behind its bar, in its colours; a line too wide goes on in the next row.
    private void Code(LeafBlock block, Prefix prefix)
    {
        var inner = prefix.Then(CodeBar, CodeBar);
        var available = Available(inner);
        code.TryGetValue(block, out var colored);
        var lines = SourceLines(block);
        for (var i = 0; i < lines.Count; i++)
        {
            var runs = CodeRuns(lines[i], colored is not null && i < colored.Count ? colored[i] : null);
            if (runs.Count == 0)
            {
                Emit(inner, []);
                continue;
            }

            while (runs.Count > 0)
            {
                var (head, rest) = Cut(runs, available);
                Emit(inner, head);
                runs = rest;
            }
        }
    }

    // A source line's runs: its colours' spans, plain code between them.
    private static List<DocumentRun> CodeRuns(string line, ColorizedLine? colors)
    {
        var runs = new List<DocumentRun>();
        var at = 0;
        foreach (var span in colors?.Spans ?? [])
        {
            var start = Math.Clamp(span.Start, at, line.Length);
            var end = Math.Clamp(span.Start + span.Length, start, line.Length);
            Add(at, start, SyntaxRole.None);
            Add(start, end, span.Role);
            at = end;
        }

        Add(at, line.Length, SyntaxRole.None);
        return runs;

        void Add(int start, int end, SyntaxRole role)
        {
            if (end > start)
            {
                runs.Add(new DocumentRun(Sanitize(line[start..end]), DocumentRole.CodeBlock, Syntax: role));
            }
        }
    }

    // Runs wrapped at spaces to the width after the prefix; a word too long for a row is cut.
    private void Wrap(List<DocumentRun> runs, Prefix prefix)
    {
        var available = Available(prefix);
        var line = new List<DocumentRun>();
        var cells = 0;
        DocumentRun? space = null;
        foreach (var run in runs)
        {
            if (run.Text == Break)
            {
                Flush();
                continue;
            }

            foreach (var (token, isSpace) in Tokens(Sanitize(run.Text)))
            {
                if (isSpace)
                {
                    space = cells > 0 ? run with { Text = " " } : null;
                    continue;
                }

                var word = run with { Text = token };
                var w = TextCells.Width(token);
                if (cells > 0 && cells + (space is null ? 0 : 1) + w > available)
                {
                    Flush();
                }

                if (cells > 0 && space is { } before)
                {
                    line.Add(before);
                    cells++;
                }

                space = null;
                List<DocumentRun> rest = [word];
                while (cells + w > available && rest.Count > 0)
                {
                    var (head, tail) = Cut(rest, available - cells);
                    line.AddRange(head);
                    cells += Cells(head);
                    Flush();
                    rest = tail;
                    w = Cells(rest);
                }

                line.AddRange(rest);
                cells += w;
            }
        }

        if (line.Count > 0)
        {
            Flush();
        }

        void Flush()
        {
            Emit(prefix, Merge(line));
            line = [];
            cells = 0;
            space = null;
        }
    }

    // Words and the spaces between them (a run of spaces is one).
    private static IEnumerable<(string Text, bool IsSpace)> Tokens(string text)
    {
        var start = 0;
        while (start < text.Length)
        {
            var isSpace = text[start] == ' ';
            var end = start;
            while (end < text.Length && (text[end] == ' ') == isSpace)
            {
                end++;
            }

            yield return (text[start..end], isSpace);
            start = end;
        }
    }

    private void Emit(Prefix prefix, IReadOnlyList<DocumentRun> runs) =>
        _lines.Add(new DocumentLine([.. prefix.Take(), .. runs]));

    // A blank row: only the marks that go on down (a quote's bar).
    private void Blank(Prefix prefix)
    {
        var marks = prefix.Rest.ToList();
        while (marks.Count > 0 && marks[^1].Text.TrimEnd().Length == 0)
        {
            marks.RemoveAt(marks.Count - 1);
        }

        if (marks.Count > 0)
        {
            marks[^1] = marks[^1] with { Text = marks[^1].Text.TrimEnd() };
        }

        _lines.Add(marks.Count == 0 ? DocumentLine.Blank : new DocumentLine(marks));
    }

    private int Available(Prefix prefix) => Math.Max(1, width - Cells(prefix.Rest));

    private static int Cells(IEnumerable<DocumentRun> runs) => runs.Sum(r => TextCells.Width(r.Text));

    // The first `cells` cells of the runs, and what is left, cut between characters.
    private static (List<DocumentRun> Head, List<DocumentRun> Tail) Cut(List<DocumentRun> runs, int cells)
    {
        var head = new List<DocumentRun>();
        var room = Math.Max(1, cells);
        for (var i = 0; i < runs.Count; i++)
        {
            var w = TextCells.Width(runs[i].Text);
            if (w <= room)
            {
                head.Add(runs[i]);
                room -= w;
                continue;
            }

            var (fits, left) = CutText(runs[i].Text, room);
            if (head.Count == 0 && fits.Length == 0)
            {
                (fits, left) = CutText(runs[i].Text, TextCells.Width(StringInfo.GetNextTextElement(runs[i].Text))); // a wide character in one cell: it goes anyway
            }

            if (fits.Length > 0)
            {
                head.Add(runs[i] with { Text = fits });
            }

            return (head, [runs[i] with { Text = left }, .. runs.Skip(i + 1)]);
        }

        return (head, []);
    }

    private static (string Fits, string Left) CutText(string text, int cells)
    {
        var used = 0;
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
            var w = TextCells.Width(element);
            if (used + w > cells)
            {
                return (text[..elements.ElementIndex], text[elements.ElementIndex..]);
            }

            used += w;
        }

        return (text, string.Empty);
    }

    // At most `cells` cells, the last of them an ellipsis when something was cut.
    private static List<DocumentRun> Truncate(List<DocumentRun> runs, int cells)
    {
        if (Cells(runs) <= cells)
        {
            return runs;
        }

        var (head, _) = Cut(runs, Math.Max(0, cells - 1));
        var last = head.Count > 0 ? head[^1] : runs[0];
        head.Add(last with { Text = "…" });
        return head;
    }

    // Neighbouring runs of one style are one.
    private static List<DocumentRun> Merge(List<DocumentRun> runs)
    {
        var merged = new List<DocumentRun>(runs.Count);
        foreach (var run in runs)
        {
            if (merged.Count > 0 && merged[^1] with { Text = "" } == run with { Text = "" })
            {
                merged[^1] = merged[^1] with { Text = merged[^1].Text + run.Text };
            }
            else
            {
                merged.Add(run);
            }
        }

        return merged;
    }

    // Tabs as spaces; any other control or format character as a mark.
    private static string Sanitize(string text)
    {
        if (!text.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format))
        {
            return text;
        }

        var clean = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            clean.Append(c == '\t' ? new string(' ', TabWidth)
                : c is '\r' or '\n' ? " "
                : char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format ? ControlMark
                : c.ToString());
        }

        return clean.ToString();
    }

    private readonly record struct Context(DocumentRole Role, DocumentEmphasis Emphasis = DocumentEmphasis.None, string? Link = null);

    private static List<DocumentRun> Inlines(ContainerInline? inline, Context context)
    {
        var runs = new List<DocumentRun>();
        Add(inline, context, runs);
        return runs;
    }

    private static void Add(ContainerInline? container, Context context, List<DocumentRun> runs)
    {
        if (container is null)
        {
            return;
        }

        foreach (var inline in container)
        {
            switch (inline)
            {
                case LiteralInline literal:
                    runs.Add(new DocumentRun(literal.Content.ToString(), context.Role, context.Emphasis, Link: context.Link));
                    break;
                case CodeInline codeInline:
                    runs.Add(new DocumentRun(codeInline.Content, DocumentRole.Code, context.Emphasis, Link: context.Link));
                    break;
                case EmphasisInline emphasis:
                    Add(emphasis, context with { Emphasis = context.Emphasis | EmphasisOf(emphasis) }, runs);
                    break;
                case LinkInline { IsImage: true } image:
                    var alt = string.Concat(Inlines(image, context).Select(r => r.Text));
                    runs.Add(new DocumentRun($"[image: {(alt.Length > 0 ? alt : image.Url)}]", DocumentRole.Marker, DocumentEmphasis.Italic, Link: image.Url));
                    break;
                case LinkInline link:
                    Add(link, context with { Role = DocumentRole.Link, Link = link.Url ?? link.GetDynamicUrl?.Invoke() }, runs);
                    break;
                case AutolinkInline autolink:
                    runs.Add(new DocumentRun(autolink.Url, DocumentRole.Link, context.Emphasis, Link: autolink.IsEmail ? "mailto:" + autolink.Url : autolink.Url));
                    break;
                case LineBreakInline lineBreak:
                    runs.Add(new DocumentRun(lineBreak.IsHard ? Break : " ", context.Role, context.Emphasis, Link: context.Link));
                    break;
                case HtmlInline html when html.Tag.StartsWith("<br", StringComparison.OrdinalIgnoreCase):
                    runs.Add(new DocumentRun(Break));
                    break;
                case HtmlEntityInline entity:
                    runs.Add(new DocumentRun(entity.Transcoded.ToString(), context.Role, context.Emphasis, Link: context.Link));
                    break;
                case FootnoteLink { IsBackLink: false } footnote:
                    runs.Add(new DocumentRun(string.Create(CultureInfo.InvariantCulture, $"[{footnote.Footnote.Order}]"), DocumentRole.Marker));
                    break;
                case ContainerInline other:
                    Add(other, context, runs);
                    break;
            }
        }
    }

    // ** bold, * italic, ~~ struck through.
    private static DocumentEmphasis EmphasisOf(EmphasisInline emphasis) =>
        emphasis.DelimiterChar == '~' ? DocumentEmphasis.Strikethrough
        : emphasis.DelimiterCount >= 2 ? DocumentEmphasis.Bold
        : DocumentEmphasis.Italic;

    /// <summary>
    /// What goes before a block's rows: its first row takes the marks of the
    /// first row of every block it is in (a list item's bullet), the others
    /// the marks that go on down (the indent under it, a quote's bar).
    /// </summary>
    private sealed class Prefix(Prefix? parent, string first, string rest)
    {
        private bool _taken;

        public static Prefix None => new(null, string.Empty, string.Empty);

        public IReadOnlyList<DocumentRun> Rest => [.. parent?.Rest ?? [], .. Marks(rest)];

        public IReadOnlyList<DocumentRun> Take()
        {
            if (_taken)
            {
                return Rest;
            }

            _taken = true;
            return [.. parent?.Take() ?? [], .. Marks(first)];
        }

        public Prefix Then(string first, string rest) => new(this, first, rest);

        private static IEnumerable<DocumentRun> Marks(string text) =>
            text.Length == 0 ? [] : [new DocumentRun(text, DocumentRole.Marker)];
    }
}
