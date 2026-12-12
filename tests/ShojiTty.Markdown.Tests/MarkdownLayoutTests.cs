using ShojiTty.Controls;
using ShojiTty.Syntax;
using ShojiTty.Terminal;

namespace ShojiTty.Markdown.Tests;

/// <summary>
/// A Markdown document laid out to a width, as the viewer shows it:
/// headings with their rules and anchors, paragraphs wrapped at words, lists
/// and quotes under their marks, tables fitted, code in its colours.
/// </summary>
public sealed class MarkdownLayoutTests
{
    private const int Width = 40;
    private const string Marker = "│";
    private const string Bullet = "• ";
    private const string NestedBullet = "  ◦ ";
    private const string QuoteBar = "┃ ";
    private const string CodeBar = "│ ";
    private const string Unchecked = "☐ ";
    private const string Checked = "☒ ";
    private const string Ellipsis = "…";
    private const char TopRule = '═';

    private static DocumentLayout Lay(string markdown, int width = Width, Func<string, ILineColorizer?>? colorizer = null) =>
        MarkdownSource.Of(markdown, colorizer).Lay(width);

    private static string[] Texts(DocumentLayout layout) => layout.Lines.Select(l => l.Text).ToArray();

    [Fact]
    public void A_top_heading_is_bold_over_a_double_rule_and_listed_with_its_anchor()
    {
        var title = "Getting started";
        var anchor = "getting-started";

        var layout = Lay($"# {title}");

        var heading = Assert.Single(layout.Lines[0].Runs);
        Assert.Equal((title, DocumentRole.Heading, DocumentEmphasis.Bold), (heading.Text, heading.Role, heading.Emphasis));
        Assert.Equal(new string(TopRule, Width), layout.Lines[1].Text);
        var listed = Assert.Single(layout.Headings);
        Assert.Equal((1, title, 0, anchor), (listed.Level, listed.Text, listed.Line, listed.Anchor));
        Assert.Equal(0, layout.LineOf("#" + anchor));
    }

    [Fact]
    public void A_paragraph_wraps_at_words_to_the_width()
    {
        var word = "word";
        var words = Enumerable.Repeat(word, 20).ToArray();
        var narrow = 12;

        var lines = Texts(Lay(string.Join(' ', words), narrow));

        Assert.All(lines, line => Assert.True(TextCells.Width(line) <= narrow, line));
        Assert.Equal(words, lines.SelectMany(l => l.Split(' ')));
    }

    [Fact]
    public void Emphasis_is_set_on_the_runs_and_code_has_its_role()
    {
        var (bold, italic, struck, code) = ("strong", "slanted", "gone", "Get-Item");

        var runs = Lay($"**{bold}** *{italic}* ~~{struck}~~ `{code}`").Lines[0].Runs;

        Assert.Equal(DocumentEmphasis.Bold, runs.Single(r => r.Text == bold).Emphasis);
        Assert.Equal(DocumentEmphasis.Italic, runs.Single(r => r.Text == italic).Emphasis);
        Assert.Equal(DocumentEmphasis.Strikethrough, runs.Single(r => r.Text == struck).Emphasis);
        Assert.Equal(DocumentRole.Code, runs.Single(r => r.Text == code).Role);
    }

    [Fact]
    public void List_items_hang_under_their_bullets_and_numbers_count_from_the_first()
    {
        var (first, second, nested) = ("apples", "pears", "seeds");
        var start = 7;

        var bullets = Texts(Lay($"- {first}\n- {second}\n  - {nested}"));
        var numbers = Texts(Lay($"{start}. {first}\n{start + 1}. {second}"));

        Assert.Equal([Bullet + first, Bullet + second, NestedBullet + nested], bullets);
        Assert.Equal([$"{start}. {first}", $"{start + 1}. {second}"], numbers);
    }

    [Fact]
    public void A_wrapped_item_goes_on_under_its_text_not_its_bullet()
    {
        var narrow = 10;
        var text = "one two three four";

        var lines = Texts(Lay("- " + text, narrow));

        Assert.StartsWith(Bullet, lines[0], StringComparison.Ordinal);
        Assert.All(lines.Skip(1), line => Assert.StartsWith("  ", line, StringComparison.Ordinal));
    }

    [Fact]
    public void Task_items_show_their_check_boxes_in_place_of_the_bullet()
    {
        var (open, done) = ("write it", "test it");

        var lines = Texts(Lay($"- [ ] {open}\n- [x] {done}"));

        Assert.Equal([Unchecked + open, Checked + done], lines);
    }

    [Fact]
    public void A_quote_has_its_bar_on_every_row_blank_ones_too()
    {
        var (first, second) = ("said once", "said twice");

        var lines = Texts(Lay($"> {first}\n>\n> {second}"));

        Assert.Equal([QuoteBar + first, QuoteBar.TrimEnd(), QuoteBar + second], lines);
    }

    [Fact]
    public void A_table_has_its_columns_lined_up_and_underlined_and_numbers_aligned_as_asked()
    {
        var (name, count) = ("Name", "Count");
        var (ada, eleven) = ("Ada", "11");
        var markdown = $"| {name} | {count} |\n|---|---:|\n| {ada} | {eleven} |";

        var layout = Lay(markdown);

        var lines = Texts(layout);
        Assert.Equal(2, lines.Length);
        Assert.Equal(lines[0].IndexOf(Marker, 1, StringComparison.Ordinal), lines[1].IndexOf(Marker, 1, StringComparison.Ordinal));
        var countEnd = lines[0].IndexOf(count, StringComparison.Ordinal) + count.Length;
        Assert.Equal(countEnd, lines[1].IndexOf(eleven, StringComparison.Ordinal) + eleven.Length); // right-aligned under its header
        Assert.All(layout.Lines.SelectMany(l => l.Runs), r => Assert.True(r.Emphasis.HasFlag(DocumentEmphasis.Underline)));
        Assert.Equal(DocumentRole.TableHeader, layout.Lines[0].Runs.Single(r => r.Text == name).Role);
    }

    [Fact]
    public void A_table_too_wide_gives_way_and_cuts_its_cells()
    {
        var narrow = 20;
        var long1 = new string('a', 30);
        var long2 = new string('b', 30);

        var lines = Texts(Lay($"| {long1} | {long2} |\n|---|---|\n| x | y |", narrow));

        Assert.All(lines, line => Assert.Equal(narrow, TextCells.Width(line)));
        Assert.Contains(Ellipsis, lines[0], StringComparison.Ordinal);
    }

    [Fact]
    public void A_fenced_block_is_coloured_by_the_grammar_its_fence_names()
    {
        var catalog = new SyntaxCatalog();
        var keyword = "function";
        var markdown = $"```powershell\n{keyword} Get-Thing {{ }}\n```";

        var line = Lay(markdown, colorizer: catalog.ForName).Lines[0];

        Assert.Equal(CodeBar, line.Runs[0].Text);
        var run = line.Runs.Single(r => r.Text == keyword);
        Assert.Equal((DocumentRole.CodeBlock, SyntaxRole.Keyword), (run.Role, run.Syntax));
    }

    [Theory]
    [InlineData("cs")]
    [InlineData("C#")]
    [InlineData("ps1")]
    [InlineData("json")]
    [InlineData("cpp")]
    [InlineData("c++")]
    [InlineData("C++")]
    [InlineData("hpp")]
    public void A_fence_finds_its_grammar_by_id_alias_or_extension(string name)
    {
        Assert.NotNull(new SyntaxCatalog().ForName(name));
    }

    [Fact]
    public void A_code_line_too_wide_goes_on_in_the_next_row()
    {
        var narrow = 12;
        var code = new string('x', 25);

        var lines = Texts(Lay($"```\n{code}\n```", narrow));

        Assert.All(lines, line => Assert.True(TextCells.Width(line) <= narrow, line));
        Assert.Equal(code, string.Concat(lines.Select(l => l[CodeBar.Length..])));
    }

    [Fact]
    public void Links_keep_where_they_go_and_an_anchor_finds_its_heading()
    {
        var (text, url) = ("the site", "https://example.com/a");
        var (section, anchorText) = ("Usage", "below");

        var layout = Lay($"# Intro\n\nSee [{text}]({url}) and [{anchorText}](#usage).\n\n## {section}");

        var runs = layout.Lines.SelectMany(l => l.Runs).ToList();
        Assert.Equal(url, runs.Single(r => r.Text == text).Link);
        Assert.Equal(DocumentRole.Link, runs.Single(r => r.Text == text).Role);
        var below = runs.Single(r => r.Text == anchorText);
        Assert.Equal(layout.Headings.Single(h => h.Text == section).Line, layout.LineOf(below.Link!));
    }

    [Fact]
    public void A_control_character_in_the_file_never_reaches_a_run()
    {
        var escape = "\u001b[31m";

        var runs = Lay($"before{escape} after\n\n```\ncode{escape}\n```").Lines.SelectMany(l => l.Runs);

        Assert.All(runs, r => Assert.DoesNotContain(r.Text, c => char.IsControl(c)));
    }

    [Fact]
    public void A_new_width_lays_the_document_out_again()
    {
        var source = MarkdownSource.Of(string.Join(' ', Enumerable.Repeat("word", 30)));
        var (narrow, wide) = (20, 80);

        var few = source.Lay(wide).Lines.Count;
        var many = source.Lay(narrow).Lines.Count;

        Assert.True(many > few);
        Assert.Equal(narrow, source.Lay(narrow).Width);
    }
}
