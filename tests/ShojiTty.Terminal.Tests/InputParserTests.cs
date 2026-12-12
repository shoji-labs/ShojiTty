namespace ShojiTty.Terminal.Tests;

/// <summary>The input parser: keys, mouse reports, and terminal answers kept apart.</summary>
public class InputParserTests
{
    private const string E = "\u001b";

    private static List<object> Parse(string input, bool flush = false)
    {
        var parser = new VtInputParser();
        var result = input.SelectMany(parser.Feed).ToList();
        if (flush)
        {
            result.AddRange(parser.Flush());
        }

        return result;
    }

    private static KeyInput Key(KeyCode key, KeyModifiers mods = KeyModifiers.None) => new(key, '\0', mods);

    [Fact]
    public void Plain_characters_and_control_keys()
    {
        Assert.Equal(
            [new KeyInput(KeyCode.Character, 'a'), Key(KeyCode.Enter), Key(KeyCode.Tab), Key(KeyCode.Backspace),
             new KeyInput(KeyCode.Character, 'c', KeyModifiers.Control)],
            Parse("a\r\t\u007f\u0003"));
    }

    [Theory]
    [InlineData("[A", KeyCode.Up)]
    [InlineData("[B", KeyCode.Down)]
    [InlineData("[C", KeyCode.Right)]
    [InlineData("[D", KeyCode.Left)]
    [InlineData("[H", KeyCode.Home)]
    [InlineData("[F", KeyCode.End)]
    [InlineData("[2~", KeyCode.Insert)]
    [InlineData("[3~", KeyCode.Delete)]
    [InlineData("[5~", KeyCode.PageUp)]
    [InlineData("[6~", KeyCode.PageDown)]
    [InlineData("OP", KeyCode.F1)]
    [InlineData("OR", KeyCode.F3)]
    [InlineData("[15~", KeyCode.F5)]
    [InlineData("[24~", KeyCode.F12)]
    public void Navigation_and_function_keys(string sequence, KeyCode key) =>
        Assert.Equal([Key(key)], Parse(E + sequence));

    [Fact]
    public void Modified_keys_decode_the_xterm_parameter()
    {
        Assert.Equal([Key(KeyCode.Up, KeyModifiers.Control)], Parse($"{E}[1;5A"));
        Assert.Equal([Key(KeyCode.F10, KeyModifiers.Alt)], Parse($"{E}[21;3~"));
        Assert.Equal([Key(KeyCode.Tab, KeyModifiers.Shift)], Parse($"{E}[Z"));
        Assert.Equal([new KeyInput(KeyCode.Character, 'x', KeyModifiers.Alt)], Parse($"{E}x"));
    }

    [Fact]
    public void A_lone_escape_is_held_until_flushed()
    {
        Assert.Empty(Parse(E));
        Assert.Equal([Key(KeyCode.Escape)], Parse(E, flush: true));
    }

    [Theory]
    [InlineData("[<64;10;5M", MouseAction.WheelUp, MouseButton.None, 4, 9)]
    [InlineData("[<65;10;5M", MouseAction.WheelDown, MouseButton.None, 4, 9)]
    [InlineData("[<0;1;1M", MouseAction.Press, MouseButton.Left, 0, 0)]
    [InlineData("[<2;3;4m", MouseAction.Release, MouseButton.Right, 3, 2)]
    [InlineData("[<32;3;4M", MouseAction.Move, MouseButton.Left, 3, 2)]
    [InlineData("[<35;3;4M", MouseAction.Move, MouseButton.None, 3, 2)]
    public void Sgr_mouse_reports(string sequence, MouseAction action, MouseButton button, int row, int column) =>
        Assert.Equal([new MouseInput(action, button, row, column)], Parse(E + sequence));

    [Fact]
    public void Mouse_modifiers()
    {
        // 64 wheel + 16 ctrl
        Assert.Equal([new MouseInput(MouseAction.WheelUp, MouseButton.None, 0, 0, KeyModifiers.Control)], Parse($"{E}[<80;1;1M"));
    }

    [Fact]
    public void Answers_are_not_keys()
    {
        var items = Parse($"{E}[?1049;1$y{E}P1$r3;24r{E}\\{E}[?62;4c{E}P>|WindowsTerminal{E}\\");
        Assert.Equal(
            [
                new CsiReply('?', "1049;1", "$", 'y'),
                new DcsReply("1$r3;24r"),
                new CsiReply('?', "62;4", "", 'c'),
                new DcsReply(">|WindowsTerminal"),
            ],
            items);
    }

    [Fact]
    public void Answers_mixed_with_typing_are_separated()
    {
        var items = Parse($"ab{E}[?25;2$ycd");
        Assert.Equal(
            [new KeyInput(KeyCode.Character, 'a'), new KeyInput(KeyCode.Character, 'b'), new CsiReply('?', "25;2", "$", 'y'),
             new KeyInput(KeyCode.Character, 'c'), new KeyInput(KeyCode.Character, 'd')],
            items);
    }

    [Fact]
    public void Cursor_reports_are_left_to_the_dispatcher()
    {
        // CSI r;c R is also modified F3: the parser cannot tell, so it does not decide.
        Assert.Equal([new CsiReply(null, "5;12", "", 'R')], Parse($"{E}[5;12R"));
    }

    [Theory]
    [InlineData(ConsoleKey.UpArrow, ConsoleModifiers.None, KeyCode.Up, KeyModifiers.None)]
    [InlineData(ConsoleKey.F10, ConsoleModifiers.Alt, KeyCode.F10, KeyModifiers.Alt)]
    [InlineData(ConsoleKey.PageDown, ConsoleModifiers.Control, KeyCode.PageDown, KeyModifiers.Control)]
    [InlineData(ConsoleKey.F3, ConsoleModifiers.None, KeyCode.F3, KeyModifiers.None)]
    public void Console_keys_round_trip_through_their_VT_encoding(ConsoleKey key, ConsoleModifiers mods, KeyCode expected, KeyModifiers expectedMods)
    {
        var info = new ConsoleKeyInfo('\0', key, mods.HasFlag(ConsoleModifiers.Shift), mods.HasFlag(ConsoleModifiers.Alt), mods.HasFlag(ConsoleModifiers.Control));
        Assert.Equal([Key(expected, expectedMods)], Parse(VtKeyEncoder.Encode(info)));
    }
}
