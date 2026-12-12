namespace ShojiTty.Terminal.Tests;

/// <summary>OSC 8 hyperlinks as scopes.</summary>
public class HyperlinkTests
{
    private const string Osc8 = "\u001b]8;";
    private const string St = "\u001b\\";

    private static string Render(Action<WriteTransaction> draw)
    {
        var output = new MemoryTerminalOutput();
        var terminal = new Terminal(output, new TerminalSize(40, 5));
        using (var tx = terminal.BeginWrite())
        {
            draw(tx);
        }

        return output.Text;
    }

    [Fact]
    public void A_link_wraps_its_text_and_closes_on_dispose()
    {
        var text = Render(tx =>
        {
            tx.Write("see ");
            using (tx.PushHyperlink(new Hyperlink(new Uri("https://example.com/a b"), "item-1")))
            {
                tx.Write("here");
            }

            tx.Write(".");
        });

        Assert.Equal($"see {Osc8}id=item-1;https://example.com/a%20b{St}here{Osc8};{St}.", text);
    }

    [Fact]
    public void A_link_inside_a_link_switches_and_switches_back_exactly()
    {
        var outer = new Hyperlink(new Uri("https://example.com/outer"), "o");
        var inner = new Hyperlink(new Uri("https://example.com/inner"), "i");
        var text = Render(tx =>
        {
            using (tx.PushHyperlink(outer))
            {
                tx.Write("a");
                using (tx.PushHyperlink(inner))
                {
                    tx.Write("b");
                }

                tx.Write("c");
            }
        });

        Assert.Equal(
            $"{Osc8}id=o;https://example.com/outer{St}a" +
            $"{Osc8}id=i;https://example.com/inner{St}b" +
            $"{Osc8}id=o;https://example.com/outer{St}c" +
            $"{Osc8};{St}",
            text);
    }

    [Fact]
    public void Links_and_colours_are_independent()
    {
        var text = Render(tx =>
        {
            using (tx.PushForeground(Color.Cyan))
            using (tx.PushHyperlink(new Hyperlink(new Uri("https://example.com/"))))
            {
                tx.Write("x");
            }
        });

        Assert.Equal($"\u001b[36m{Osc8};https://example.com/{St}x{Osc8};{St}\u001b[39m", text);
    }

    [Fact]
    public void File_links_are_file_scheme_then_the_full_path()
    {
        var path = Path.Combine(Path.GetTempPath(), "dir with space", "file.txt");
        var link = Hyperlink.ForFile(path);
        var uri = new Uri(link.Uri);

        var expected = "file:///" + Path.GetFullPath(path).Replace('\\', '/').TrimStart('/').Replace(" ", "%20", StringComparison.Ordinal);
        Assert.Equal(expected, link.Uri); // file:///C:/… or file:///tmp/…: no host, which Windows read as a share
        Assert.True(uri.IsFile);
        Assert.Equal(Path.GetFullPath(path), uri.LocalPath);
    }

    [Theory]
    [InlineData("has:colon")]
    [InlineData("has;semicolon")]
    [InlineData("")]
    [InlineData("ünïcode")]
    public void Invalid_ids_are_rejected(string id) =>
        Assert.Throws<ArgumentException>(() => new Hyperlink(new Uri("https://example.com/"), id));

    [Fact]
    public void Relative_and_oversized_uris_are_rejected()
    {
        Assert.Throws<ArgumentException>(() => new Hyperlink(new Uri("relative/path", UriKind.Relative)));
        Assert.Throws<ArgumentException>(() => new Hyperlink(new Uri("https://example.com/" + new string('a', 3000))));
    }

    [Fact]
    public void An_unclosed_link_is_an_unclosed_scope()
    {
        var output = new MemoryTerminalOutput();
        var terminal = new Terminal(output, new TerminalSize(40, 5));
        var tx = terminal.BeginWrite();
        tx.PushHyperlink(new Hyperlink(new Uri("https://example.com/")));
        var ex = Assert.Throws<UnclosedScopeException>(tx.Dispose);
        Assert.StartsWith("PushHyperlink opened in", ex.OpenScopes[0]);
        Assert.Empty(output.Frames);
    }
}
