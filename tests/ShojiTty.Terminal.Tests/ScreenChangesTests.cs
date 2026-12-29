using System.Runtime.CompilerServices;
using System.Text;

namespace ShojiTty.Terminal.Tests;

/// <summary>Bringing a terminal from one screen to another with only what changed.</summary>
public class ScreenChangesTests
{
    private const string E = "\u001b";
    private const int NoHistory = 0;

    // Two cells each.
    private const string WideA = "あ";
    private const string WideB = "い";

    private static ScreenModel Model(int rows, int columns) => new(rows, columns, NoHistory);

    private static void Write(ScreenModel model, string output) => model.Write(Encoding.UTF8.GetBytes(output));

    private static string CursorTo(int row, int column) => $"{E}[{row + 1};{column + 1}H";

    [Fact]
    public void A_cell_has_no_padding_so_its_bytes_can_be_compared()
    {
        Assert.False(RuntimeHelpers.IsReferenceOrContainsReferences<GridCell>());
        const int colours = 3, flags = 9; // of TextAttributes
        var attributes = (colours * Unsafe.SizeOf<Color>()) + (flags * sizeof(bool));
        Assert.Equal(attributes, Unsafe.SizeOf<TextAttributes>());
        Assert.Equal(sizeof(int) + attributes + sizeof(int), Unsafe.SizeOf<GridCell>());
        Assert.Equal(0, Unsafe.SizeOf<GridCell>() % sizeof(ulong));
    }

    [Fact]
    public void Nothing_changed_sends_nothing()
    {
        const int rows = 3, columns = 10;
        var program = Model(rows, columns);
        Write(program, $"{E}[31mred{E}[?2004h");
        var older = SnapshotOf(program);

        Assert.Equal(string.Empty, Changes(older, SnapshotOf(program)));
    }

    [Fact]
    public void A_typed_letter_sends_that_letter()
    {
        const int rows = 24, columns = 80;
        const string prompt = "PS> ", letter = "x";
        var program = Model(rows, columns);
        Write(program, prompt);
        var older = SnapshotOf(program);

        Write(program, letter);

        Assert.Equal(letter, Changes(older, SnapshotOf(program)));
    }

    [Fact]
    public void A_line_that_scrolls_the_screen_sends_little_more_than_itself()
    {
        const int rows = 24, columns = 80, controls = 40;
        const string line = "the only new line";
        var program = Model(rows, columns);
        Write(program, string.Join("\r\n", Enumerable.Range(0, rows).Select(i => $"line {i} {new string('x', columns / 2)}")));
        var older = SnapshotOf(program);
        var terminal = Showing(older);

        Write(program, "\r\n" + line);
        var update = Changes(older, SnapshotOf(program));

        Write(terminal, update);
        AssertSameScreen(program, terminal);
        Assert.InRange(update.Length, line.Length, line.Length + controls);
    }

    /// <summary>A pager between a header and a footer, scrolled forwards and backwards.</summary>
    [Theory]
    [InlineData("\n", 8)] // on the region's last row
    [InlineData($"{E}M", 1)] // reverse index, on its first
    public void A_part_of_the_screen_scrolls_and_the_rest_stays(string scroll, int scrollRow)
    {
        const int rows = 10, columns = 60, controls = 60;
        const string line = "new";
        var program = Model(rows, columns);
        for (var row = 0; row < rows; row++)
        {
            Write(program, CursorTo(row, 0) + $"row {row} " + new string('x', columns / 2));
        }

        Write(program, $"{E}[2;{rows - 1}r");
        var older = SnapshotOf(program);
        var terminal = Showing(older);

        Write(program, CursorTo(scrollRow, 0) + scroll + line);
        var update = Changes(older, SnapshotOf(program));

        Write(terminal, update);
        AssertSameScreen(program, terminal);
        Assert.InRange(update.Length, line.Length, line.Length + controls);
    }

    [Fact]
    public void A_snapshot_stays_as_it_was_when_the_screen_changes()
    {
        const int rows = 2, columns = 10;
        const string accented = "e\u0301", before = accented + "before", after = "after";
        var program = Model(rows, columns);
        Write(program, before);
        var expected = Model(rows, columns);
        Write(expected, before);

        var snapshot = SnapshotOf(program);
        Write(program, $"{E}[2J{E}[H{E}[?1h" + after);

        AssertSameScreen(expected, Showing(snapshot));
    }

    public static TheoryData<string, string> EveryPairOfScreens()
    {
        string[] screens =
        [
            string.Empty,
            "PS> ",
            $"{E}[31;1mred{E}[0m plain {E}[48;2;10;20;30mrgb",
            $"{WideA}{WideB} e\u0301 ─┤",
            $"{E}[?1049h{E}[?1h{E}={E}[?2004h{E}[?1004h{E}[?1003h{E}[?1006hmenu",
            $"{E}[?1000h{E}[?25l{E}[4 qworking",
            $"{E}[2;4r{E}[?6h{E}[4h{E}(0lqk\u000e",
            $"{E}[?7l{E})0{new string('y', 40)}",
            "one\r\ntwo\r\nthree\r\nfour\r\nfive\r\nsix\r\nseven",
        ];
        var pairs = new TheoryData<string, string>();
        foreach (var older in screens)
        {
            foreach (var newer in screens)
            {
                pairs.Add(older, newer);
            }
        }

        return pairs;
    }

    [Theory]
    [MemberData(nameof(EveryPairOfScreens))]
    public void With_nothing_to_compare_the_screen_is_drawn_over_anything(string shown, string output)
    {
        const int rows = 6, columns = 30;
        var program = Model(rows, columns);
        Write(program, output);
        var terminal = Model(rows, columns);
        Write(terminal, shown);

        Write(terminal, Changes(null, SnapshotOf(program)));

        AssertSameScreen(program, terminal);
    }

    /// <summary>One program goes from any screen to any other.</summary>
    [Theory]
    [MemberData(nameof(EveryPairOfScreens))]
    public void The_change_from_a_screen_to_another_gives_the_other(string first, string second)
    {
        const int rows = 6, columns = 30;
        var program = Model(rows, columns);
        Write(program, first);
        var older = SnapshotOf(program);
        var terminal = Showing(older);

        Write(program, second);
        Write(terminal, Changes(older, SnapshotOf(program)));

        AssertSameScreen(program, terminal);
    }

    [Fact]
    public void Another_size_draws_the_whole_screen()
    {
        const int rows = 4, columns = 20, fewerRows = 3, fewerColumns = 12;
        var program = Model(rows, columns);
        Write(program, $"{E}[32msome text\r\nand more");
        var older = SnapshotOf(program);
        var terminal = Showing(older);

        program.Resize(fewerRows, fewerColumns);
        terminal.Resize(fewerRows, fewerColumns);
        Write(terminal, Changes(older, SnapshotOf(program)));

        AssertSameScreen(program, terminal);
    }

    /// <summary>
    /// Whatever a program writes, a terminal that gets only the changes shows
    /// the same screen, also when it skipped some screens in between.
    /// </summary>
    [Fact]
    public void Random_output_followed_by_changes_alone_stays_the_same_screen()
    {
        const int seed = 29, rounds = 5000, rows = 8, columns = 14, mostPieces = 30, skipOneIn = 3, resizeOneIn = 200;
        string[] pieces =
        [
            WideA, WideB, "a", "b", " ", "─", "word ", "\u0301", "\r\n", "\r\n", "\n", "\b", "\t", $"{E}M", $"{E}[K", $"{E}[1K", $"{E}[2J", $"{E}[3@", $"{E}[2P", $"{E}[2X",
            $"{E}[L", $"{E}[M", $"{E}[2S", $"{E}[T", $"{E}[2;5r", $"{E}[r", $"{E}[?6h", $"{E}[?6l", $"{E}[?7l", $"{E}[?7h", $"{E}[4h", $"{E}[4l",
            $"{E}(0", $"{E}(B", $"{E})0", "\u000e", "\u000f", $"{E}[1;31m", $"{E}[7;44m", $"{E}[0m", $"{E}[?1049h", $"{E}[?1049l", $"{E}7", $"{E}8",
            $"{E}[?25l", $"{E}[?25h", $"{E}[5 q", $"{E}[?1h", $"{E}[?1l", $"{E}=", $"{E}>", $"{E}[?2004h", $"{E}[?1002h", $"{E}[?1002l", $"{E}[?1006h", $"{E}c",
        ];
        var random = new Random(seed);
        var program = Model(rows, columns);
        var older = SnapshotOf(program);
        var terminal = Showing(older);
        for (var round = 0; round < rounds; round++)
        {
            if (random.Next(resizeOneIn) == 0)
            {
                var (newRows, newColumns) = (random.Next(1, rows), random.Next(2, columns));
                program.Resize(newRows, newColumns);
                terminal.Resize(newRows, newColumns);
            }

            var output = new StringBuilder(CursorTo(random.Next(rows), random.Next(columns)));
            for (var i = random.Next(mostPieces); i > 0; i--)
            {
                output.Append(pieces[random.Next(pieces.Length)]);
            }

            Write(program, output.ToString());
            var newer = SnapshotOf(program);
            if (random.Next(skipOneIn) == 0 && (newer.Rows, newer.Columns) == (older.Rows, older.Columns))
            {
                continue;
            }

            Write(terminal, Changes(older, newer));
            AssertSameScreen(program, terminal);
            older = newer;
        }
    }

    /// <summary>
    /// Typing, scrolling, colours, wide and accented text, a full-screen
    /// program: once the buffers have grown, following a program allocates
    /// nothing. A garbage collection would stall the echo of the next key.
    /// </summary>
    [Fact]
    public void Following_a_program_allocates_nothing()
    {
        const int rows = 24, columns = 80, rounds = 500;
        byte[][] outputs =
        [
            .. new[]
            {
                "x",
                $"\r\n{E}[32mPS{E}[0m> {WideA}{WideB} e\u0301 ─ {E}[38;2;1;2;3mrgb{E}[48;5;200mindexed{E}[58;5;9;4munder{E}[0m",
                $"{E}[2J{E}[H{E}[1;2;3;7mcleared{E}[22m",
                $"{E}[?1049h{E}[?1h{E}[?1002h{E}[?1006h{E}[2;20r{E}[?6h{E}(0lqk{E}(Bmenu",
                $"{E}[20;1H\n\nscrolled",
                $"{E}[?6l{E}[r{E}[?1002l{E}[?1006l{E}[?1l{E}[?1049l",
            }.Select(Encoding.UTF8.GetBytes),
        ];
        var program = Model(rows, columns);
        var changes = new ScreenChanges();
        var (older, newer) = (new ScreenSnapshot(), new ScreenSnapshot());
        long sent = 0;
        Follow(rounds);

        var before = GC.GetAllocatedBytesForCurrentThread();
        Follow(rounds);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, sent);

        void Follow(int times)
        {
            for (var i = 0; i < times; i++)
            {
                foreach (var output in outputs)
                {
                    program.Write(output);
                    program.CopyTo(newer);
                    sent += changes.Between(older, newer).Length;
                    (older, newer) = (newer, older);
                }
            }
        }
    }

    private readonly ScreenChanges _changes = new();

    private string Changes(ScreenSnapshot? older, ScreenSnapshot newer) => Encoding.UTF8.GetString(_changes.Between(older, newer).Span);

    private static ScreenSnapshot SnapshotOf(ScreenModel model)
    {
        var snapshot = new ScreenSnapshot();
        model.CopyTo(snapshot);
        return snapshot;
    }

    // A terminal that shows the snapshot, drawn from nothing.
    private ScreenModel Showing(ScreenSnapshot snapshot)
    {
        var terminal = Model(snapshot.Rows, snapshot.Columns);
        Write(terminal, Changes(null, snapshot));
        return terminal;
    }

    private static void AssertSameScreen(ScreenModel expected, ScreenModel actual)
    {
        Assert.Equal((expected.Rows, expected.Columns), (actual.Rows, actual.Columns));
        for (var row = 0; row < expected.Rows; row++)
        {
            for (var column = 0; column < expected.Columns; column++)
            {
                Assert.Equal(expected.Cell(expected.HistoryCount + row, column), actual.Cell(actual.HistoryCount + row, column));
            }
        }

        Assert.Equal(SnapshotOf(expected).Modes, SnapshotOf(actual).Modes);
    }
}
