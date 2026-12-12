namespace ShojiTty.Terminal.Tests;

/// <summary>One-attribute scopes: start it, write, dispose restores only that attribute.</summary>
public class AttributeScopeTests
{
    private const string Csi = "\u001b[";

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
    public void Nested_attribute_scopes_each_restore_only_their_own_attribute()
    {
        var text = Render(tx =>
        {
            using (tx.PushBackground(Color.Blue))
            {
                using (tx.PushForeground(Color.BrightYellow))
                {
                    using (tx.PushUnderline())
                    {
                        tx.Write("A");
                    }

                    tx.Write("B");          // yellow on blue, no underline
                }

                tx.Write("C");              // default foreground on blue
            }
        });

        Assert.Equal($"{Csi}44m{Csi}93m{Csi}4mA{Csi}24mB{Csi}39mC{Csi}49m", text);
    }

    public static TheoryData<string, Func<WriteTransaction, IDisposable>, string, string> Attributes => new()
    {
        { "bold", tx => tx.PushBold(), "1", "22" },
        { "dim", tx => tx.PushDim(), "2", "22" },
        { "italic", tx => tx.PushItalic(), "3", "23" },
        { "underline", tx => tx.PushUnderline(), "4", "24" },
        { "blink", tx => tx.PushBlink(), "5", "25" },
        { "inverse", tx => tx.PushInverse(), "7", "27" },
        { "hidden", tx => tx.PushHidden(), "8", "28" },
        { "strike", tx => tx.PushStrikethrough(), "9", "29" },
        { "overline", tx => tx.PushOverline(), "53", "55" },
        { "foreground", tx => tx.PushForeground(Color.Red), "31", "39" },
        { "background", tx => tx.PushBackground(Color.Red), "41", "49" },
        { "underline colour", tx => tx.PushUnderlineColor(Color.Indexed(196)), "58;5;196", "59" },
    };

    [Theory]
    [MemberData(nameof(Attributes))]
    public void Each_attribute_starts_and_ends_with_its_own_codes(string name, Func<WriteTransaction, IDisposable> push, string on, string off)
    {
        var text = Render(tx =>
        {
            using (push(tx))
            {
                tx.Write("x");
            }
        });

        Assert.True(text == $"{Csi}{on}mx{Csi}{off}m", $"{name}: {text.Replace("\u001b", "ESC", StringComparison.Ordinal)}");
    }

    [Fact]
    public void Turning_an_attribute_off_inside_a_scope_turns_it_back_on_afterwards()
    {
        var text = Render(tx =>
        {
            using (tx.PushItalic())
            {
                using (tx.PushItalic(false))
                {
                    tx.Write("upright");
                }

                tx.Write("italic");
            }
        });

        Assert.Equal($"{Csi}3m{Csi}23mupright{Csi}3mitalic{Csi}23m", text);
    }
}
