namespace ShojiTty.Terminal.Tests;

/// <summary>Targeted resets: a scope restores only what it changed, never with SGR 0.</summary>
public class StyleTests
{
    private const string Csi = "\u001b[";

    private static (Terminal Terminal, MemoryTerminalOutput Output) Create()
    {
        var output = new MemoryTerminalOutput();
        return (new Terminal(output, new TerminalSize(40, 10)), output);
    }

    [Fact]
    public void Popping_a_foreground_restores_only_the_foreground()
    {
        var (terminal, output) = Create();
        using (var tx = terminal.BeginWrite())
        {
            using (tx.PushStyle(new Style { Background = Color.Blue, Underline = true }))
            {
                using (tx.PushStyle(new Style { Foreground = Color.BrightYellow }))
                {
                    tx.Write("a");
                }

                tx.Write("b"); // still blue background, still underlined
            }
        }

        Assert.Equal(
            $"{Csi}4;44m" +   // outer: underline + blue background
            $"{Csi}93ma" +    // inner: bright yellow foreground
            $"{Csi}39mb" +    // inner popped: default foreground ONLY
            $"{Csi}24;49m",   // outer popped: underline off, default background
            output.Text);
    }

    [Fact]
    public void Scopes_never_emit_a_global_reset()
    {
        var (terminal, output) = Create();
        using (var tx = terminal.BeginWrite())
        {
            using (tx.PushStyle(new Style { Bold = true, Italic = true, Foreground = Color.Red, Background = Color.FromRgb(1, 2, 3) }))
            {
                tx.Write("x");
            }
        }

        Assert.DoesNotContain($"{Csi}0m", output.Text);
        Assert.DoesNotContain($"{Csi}m", output.Text);
    }

    [Fact]
    public void Removing_dim_keeps_bold_despite_the_shared_reset_code()
    {
        var (terminal, output) = Create();
        using (var tx = terminal.BeginWrite())
        {
            using (tx.PushStyle(new Style { Bold = true }))
            {
                using (tx.PushStyle(new Style { Dim = true }))
                {
                    tx.Write("d");
                }

                tx.Write("b");
            }
        }

        // 22 clears bold AND dim, so leaving the dim scope must re-assert bold.
        Assert.Equal($"{Csi}1m{Csi}2md{Csi}22;1mb{Csi}22m", output.Text);
    }

    [Fact]
    public void Setting_an_attribute_to_its_current_value_emits_nothing()
    {
        var (terminal, output) = Create();
        using (var tx = terminal.BeginWrite())
        {
            using (tx.PushStyle(new Style { Foreground = Color.Green }))
            using (tx.PushStyle(new Style { Foreground = Color.Green }))
            {
                tx.Write("g");
            }
        }

        Assert.Equal($"{Csi}32mg{Csi}39m", output.Text);
    }

    [Theory]
    [InlineData(2, "32")]
    [InlineData(11, "93")]
    public void Basic_colours_use_the_16_colour_codes(int index, string code)
    {
        var (terminal, output) = Create();
        using (var tx = terminal.BeginWrite())
        {
            using (tx.PushStyle(new Style { Foreground = Color.Basic(index) }))
            {
                tx.Write("c");
            }
        }

        Assert.StartsWith($"{Csi}{code}m", output.Text);
    }

    [Fact]
    public void Extended_colours_use_256_and_rgb_forms()
    {
        var (terminal, output) = Create();
        using (var tx = terminal.BeginWrite())
        {
            using (tx.PushStyle(new Style { Foreground = Color.Indexed(208), Background = Color.FromRgb(10, 20, 30), UnderlineColor = Color.Indexed(9) }))
            {
                tx.Write("c");
            }
        }

        Assert.StartsWith($"{Csi}38;5;208;48;2;10;20;30;58;5;9mc", output.Text);
        Assert.EndsWith($"{Csi}39;49;59m", output.Text);
    }
}
