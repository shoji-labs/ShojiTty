using System.Text;

namespace ShojiTty.Terminal.Tests;

/// <summary>The screen a multiplexer keeps for a program no terminal is showing.</summary>
public class ScreenModelTests
{
    private const string E = "\u001b";
    private const int NoHistory = 0;
    private const int SomeHistory = 100;

    // Two cells each.
    private const string WideA = "あ";
    private const string WideB = "い";

    private static ScreenModel Model(int rows, int columns, int history = SomeHistory) => new(rows, columns, history);

    private static void Write(ScreenModel model, string output) => model.Write(Encoding.UTF8.GetBytes(output));

    private static string CursorTo(int row, int column) => $"{E}[{row + 1};{column + 1}H";

    [Fact]
    public void Text_lands_where_the_cursor_is_and_moves_it()
    {
        const int rows = 3, columns = 10, row = 1, column = 2;
        const string text = "abc";
        var model = Model(rows, columns);

        Write(model, CursorTo(row, column) + text);

        Assert.Equal(new string(' ', column) + text, model.LineText(row));
        Assert.Equal((row, column + text.Length), model.Cursor);
    }

    [Fact]
    public void Text_past_the_last_column_wraps_and_the_row_is_marked_wrapped()
    {
        const int rows = 3, columns = 4;
        const string first = "abcd", rest = "ef";
        var model = Model(rows, columns);

        Write(model, first + rest);

        Assert.Equal(first, model.LineText(0));
        Assert.True(model.IsWrapped(0));
        Assert.Equal(rest, model.LineText(1));
        Assert.Equal((1, rest.Length), model.Cursor);
    }

    [Fact]
    public void A_full_row_waits_for_the_next_character_before_wrapping()
    {
        const int rows = 2, columns = 3;
        const string full = "abc";
        var model = Model(rows, columns);

        Write(model, full);

        Assert.Equal((0, columns - 1), model.Cursor);
        Assert.False(model.IsWrapped(0));
    }

    /// <summary>
    /// The input behind wmux #17: a narrower size cuts a wide character in
    /// half at the right edge, then the program writes over what is left.
    /// On the alternate screen nothing is rewrapped, so the cut stays.
    /// </summary>
    [Fact]
    public void Writing_over_a_wide_character_cut_by_a_resize_keeps_the_screen()
    {
        const int rows = 2;
        const int fullColumns = 4;
        const int cutColumns = fullColumns - 1; // the left half of WideB becomes the last cell
        const string over = "x";
        var model = Model(rows, fullColumns);
        Write(model, $"{E}[?1049h" + WideA + WideB);

        model.Resize(rows, cutColumns);
        Write(model, CursorTo(0, cutColumns - 1) + over);

        Assert.Equal(WideA + over, model.LineText(0));
    }

    [Fact]
    public void Writing_over_the_right_half_of_a_wide_character_blanks_its_left_half()
    {
        const int rows = 1, columns = 4;
        const int rightHalf = 1;
        const string over = "x";
        var model = Model(rows, columns);
        Write(model, WideA);

        Write(model, CursorTo(0, rightHalf) + over);

        Assert.Equal(" " + over, model.LineText(0));
        Assert.Equal(1, model.Cell(0, 0).Width);
    }

    [Fact]
    public void A_wide_character_that_does_not_fit_goes_whole_to_the_next_row()
    {
        const int rows = 2, columns = 3;
        const string narrow = "ab";
        var model = Model(rows, columns);

        Write(model, narrow + WideA);

        Assert.Equal(narrow, model.LineText(0));
        Assert.Equal(WideA, model.LineText(1));
        Assert.Equal(2, model.Cell(1, 0).Width);
        Assert.Equal(0, model.Cell(1, 1).Width);
    }

    [Fact]
    public void A_split_character_is_carried_over_to_the_next_write()
    {
        const int rows = 1, columns = 4;
        var model = Model(rows, columns);
        var bytes = Encoding.UTF8.GetBytes(WideA);
        const int cut = 1;

        model.Write(bytes.AsSpan(0, cut));
        model.Write(bytes.AsSpan(cut));

        Assert.Equal(WideA, model.LineText(0));
    }

    [Fact]
    public void Rows_scrolled_off_the_top_go_to_the_history_up_to_its_limit()
    {
        const int rows = 2, columns = 5, limit = 3, written = 8;
        var model = Model(rows, columns, limit);

        Write(model, string.Join("\r\n", Enumerable.Range(0, written)));

        Assert.Equal(limit, model.HistoryCount);
        var oldestKept = written - rows - limit;
        Assert.Equal(oldestKept.ToString(System.Globalization.CultureInfo.InvariantCulture), model.LineText(0));
        Assert.Equal((written - 1).ToString(System.Globalization.CultureInfo.InvariantCulture), model.LineText(limit + rows - 1));
    }

    [Fact]
    public void A_scroll_region_below_the_top_keeps_no_history_and_leaves_the_rest()
    {
        const int rows = 4, columns = 5, regionTop = 1, regionBottom = 2;
        const string header = "head", footer = "foot";
        var model = Model(rows, columns);
        Write(model, CursorTo(0, 0) + header + CursorTo(rows - 1, 0) + footer);

        Write(model, $"{E}[{regionTop + 1};{regionBottom + 1}r" + CursorTo(regionBottom, 0) + "a\nb\nc");

        Assert.Equal(0, model.HistoryCount);
        Assert.Equal(header, model.LineText(0));
        Assert.Equal(footer, model.LineText(rows - 1));
    }

    [Fact]
    public void The_alternate_screen_keeps_no_history_and_gives_the_main_one_back()
    {
        const int rows = 2, columns = 5;
        const string main = "main";
        var model = Model(rows, columns);
        Write(model, main);

        Write(model, $"{E}[?1049h" + "a\r\nb\r\nc\r\nd");
        Assert.True(model.AlternateScreen);
        Assert.Equal(0, model.HistoryCount);

        Write(model, $"{E}[?1049l");
        Assert.False(model.AlternateScreen);
        Assert.Equal(main, model.LineText(0));
        Assert.Equal((0, main.Length), model.Cursor);
    }

    [Fact]
    public void A_narrower_screen_rewraps_a_line_and_a_wider_one_joins_it_again()
    {
        const int rows = 4, wide = 8, narrow = 4;
        const string line = "abcdef";
        var model = Model(rows, wide);
        Write(model, line);

        model.Resize(rows, narrow);
        Assert.Equal(line[..narrow], model.LineText(0));
        Assert.True(model.IsWrapped(0));
        Assert.Equal(line[narrow..], model.LineText(1));
        Assert.Equal((1, line.Length - narrow), model.Cursor);

        model.Resize(rows, wide);
        Assert.Equal(line, model.LineText(0));
        Assert.False(model.IsWrapped(0));
        Assert.Equal((0, line.Length), model.Cursor);
    }

    [Fact]
    public void A_shorter_screen_sends_rows_to_the_history_and_a_taller_one_brings_them_back()
    {
        const int tall = 4, low = 2, columns = 5;
        var lines = new[] { "a", "b", "c", "d" };
        var model = Model(tall, columns);
        Write(model, string.Join("\r\n", lines));

        model.Resize(low, columns);
        Assert.Equal(tall - low, model.HistoryCount);
        Assert.Equal(lines[^1], model.LineText(model.HistoryCount + low - 1));

        model.Resize(tall, columns);
        Assert.Equal(0, model.HistoryCount);
        Assert.Equal(string.Join('\n', lines), model.Text());
    }

    [Fact]
    public void Colours_and_attributes_are_kept_per_cell()
    {
        const int rows = 1, columns = 4;
        const int basicRed = 1, paletteEntry = 200;
        const byte red = 10, green = 20, blue = 30;
        var model = Model(rows, columns);

        Write(model, $"{E}[1;31ma{E}[38:5:{paletteEntry}mb{E}[0;48;2;{red};{green};{blue}mc");

        var a = model.Cell(0, 0);
        Assert.True(a.Bold);
        Assert.Equal(Color.Basic(basicRed), a.Foreground);
        Assert.Equal(Color.Indexed(paletteEntry), model.Cell(0, 1).Foreground);
        var c = model.Cell(0, 2);
        Assert.False(c.Bold);
        Assert.Equal(Color.FromRgb(red, green, blue), c.Background);
    }

    [Fact]
    public void Erasing_fills_with_the_current_background()
    {
        const int rows = 1, columns = 4, blueBackground = 44, blue = 4;
        var model = Model(rows, columns);

        Write(model, $"{E}[{blueBackground}m{E}[2K");

        Assert.Equal(Color.Basic(blue), model.Cell(0, columns - 1).Background);
    }

    [Fact]
    public void Inserting_and_deleting_characters_shift_the_rest_of_the_row()
    {
        const int rows = 1, columns = 6, at = 1, count = 2;
        const string text = "abcd";
        var model = Model(rows, columns);
        Write(model, text);

        Write(model, CursorTo(0, at) + $"{E}[{count}@");
        Assert.Equal("a  bcd", model.LineText(0));

        Write(model, $"{E}[{count}P");
        Assert.Equal(text, model.LineText(0));
    }

    [Fact]
    public void Line_drawing_characters_are_kept_as_what_they_show()
    {
        const int rows = 1, columns = 4;
        var model = Model(rows, columns);

        Write(model, $"{E}(0lqk{E}(B");

        Assert.Equal("┌─┐", model.LineText(0));
    }

    [Fact]
    public void Clearing_the_main_screen_keeps_what_it_held_in_the_history()
    {
        const int rows = 3, columns = 5;
        const string kept = "kept";
        var model = Model(rows, columns);
        Write(model, kept);

        Write(model, $"{E}[2J");

        Assert.Equal(1, model.HistoryCount);
        Assert.Equal(kept, model.LineText(0));
        Assert.Equal(string.Empty, model.Text());
    }

    [Fact]
    public void Modes_and_the_title_are_followed()
    {
        const int rows = 1, columns = 4;
        const string title = "build";
        var model = Model(rows, columns);

        Write(model, $"{E}[?1h{E}[?2004h{E}[?1002h{E}[?25l{E}]2;{title}\a");

        Assert.True(model.ApplicationCursorKeys);
        Assert.True(model.BracketedPaste);
        Assert.Equal(MouseTracking.Drag, model.Mouse);
        Assert.False(model.CursorVisible);
        Assert.Equal(title, model.Title);
    }

    /// <summary>What <see cref="ScreenModel.Formatted"/> draws, read by another model, is the same screen.</summary>
    [Fact]
    public void The_formatted_screen_draws_the_same_screen()
    {
        const int rows = 4, columns = 10;
        var original = Model(rows, columns, NoHistory);
        Write(original, $"{E}[1;32mgreen{E}[0m plain\r\n{WideA}{WideB} {E}[7mrev{E}[0m\r\n{E}(0lqqk{E}(B" + CursorTo(2, 3));

        var copy = Model(rows, columns, NoHistory);
        Write(copy, original.Formatted());

        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                Assert.Equal(original.Cell(row, column), copy.Cell(row, column));
            }
        }

        Assert.Equal(original.Cursor, copy.Cursor);
    }

    /// <summary>
    /// A busy screen with its history full takes keystroke echoes, prompt
    /// redraws, wide text and scrolling without allocating: a garbage
    /// collection would stall the echo of the next key.
    /// </summary>
    [Fact]
    public void Writing_to_a_busy_screen_allocates_nothing()
    {
        const int rows = 10, columns = 40, history = 20, rounds = 1000;
        var model = Model(rows, columns, history);
        var busy = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat($"busy {WideA}{WideB} ─│\r\n", rows + history + 1)));
        var typing = Encoding.UTF8.GetBytes($"{E}[?25l{E}[2K\r{E}[32mPS{E}[0m> git {WideA} ─{E}[38;2;1;2;3mx{E}[0m\r\n{E}[?25h{E}[1;2r{E}M{E}[r{E}[3@{E}[2P{E}[L{E}[M{E}[3 q");
        model.Write(busy);
        model.Write(typing);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < rounds; i++)
        {
            model.Write(typing);
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
    }

    /// <summary>
    /// What a prompt and a full-screen program send over and over: the same
    /// title, a saved and restored cursor, the alternate screen, an accented
    /// letter, a clear. Once the model has seen each, it allocates nothing.
    /// </summary>
    [Fact]
    public void A_prompt_and_a_full_screen_program_allocate_nothing_once_seen()
    {
        const int rows = 10, columns = 40, history = 20, rounds = 1000;
        const string title = "pwsh: ~/src", accented = "é";
        var model = Model(rows, columns, history);
        var busy = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("busy\r\n", rows + history + 1)));
        var prompt = Encoding.UTF8.GetBytes($"{E}]0;{title}\a{E}7{E}[1;1Hcaf{accented}{E}8{E}[?1049h{E}[2Jvim{E}[?1049l{E}[2Jok\r\n");
        model.Write(busy);
        model.Write(prompt);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < rounds; i++)
        {
            model.Write(prompt);
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.Equal(title, model.Title);
    }

    /// <summary>
    /// Whatever arrives, at whatever size: the model never throws, and no row
    /// is left holding half of a wide character.
    /// </summary>
    [Fact]
    public void Random_output_and_resizes_leave_a_consistent_screen()
    {
        const int seed = 17, rounds = 2000, largest = 12, chunk = 64;
        string[] pieces = [WideA, WideB, "a", "─", "\r\n", "\n", "\b", "\t", "́", $"{E}[K", $"{E}[2J", $"{E}[3@", $"{E}[2P",
            $"{E}[L", $"{E}[M", $"{E}[2;3r", $"{E}[r", $"{E}M", $"{E}[?1049h", $"{E}[?1049l", $"{E}[?7l", $"{E}[?7h", $"{E}[5b", $"{E}[1;31m", $"{E}["];
        var random = new Random(seed);
        var model = Model(largest / 2, largest, SomeHistory);
        for (var round = 0; round < rounds; round++)
        {
            if (random.Next(chunk) == 0)
            {
                model.Resize(random.Next(1, largest), random.Next(1, largest));
            }

            var text = new StringBuilder();
            text.Append(CursorTo(random.Next(largest), random.Next(largest)));
            for (var i = random.Next(chunk); i > 0; i--)
            {
                text.Append(pieces[random.Next(pieces.Length)]);
            }

            Write(model, text.ToString());
            AssertConsistent(model);
        }
    }

    private static void AssertConsistent(ScreenModel model)
    {
        for (var line = 0; line < model.HistoryCount + model.Rows; line++)
        {
            for (var column = 0; column < model.Columns; column++)
            {
                var cell = model.Cell(line, column);
                if (cell.Width == 2)
                {
                    Assert.True(column + 1 < model.Columns, $"line {line}: a wide character in the last column");
                    Assert.Equal(0, model.Cell(line, column + 1).Width);
                }
                else if (cell.Width == 0)
                {
                    Assert.True(column > 0 && model.Cell(line, column - 1).Width == 2, $"line {line}, column {column}: a right half with no left half");
                }
            }
        }

        var (row, cursorColumn) = model.Cursor;
        Assert.InRange(row, 0, model.Rows - 1);
        Assert.InRange(cursorColumn, 0, model.Columns - 1);
    }

    [Fact]
    public void Scrolled_back_the_screen_drawn_is_the_rows_that_many_above_with_the_position_at_the_top_right()
    {
        const int rows = 3, columns = 20, written = 6, rowsBack = 2;
        const string position = "[2/3]";
        var model = Model(rows, columns);
        var lines = Enumerable.Range(0, written).Select(i => $"line-{i}").ToArray();
        Write(model, string.Join("\r\n", lines));
        var historyRows = written - rows;
        Assert.Equal(historyRows, model.HistoryCount);

        var copy = Model(rows, columns, NoHistory);
        Write(copy, model.FormattedBack(rowsBack, label: position));

        var firstShown = historyRows - rowsBack;
        Assert.Equal(lines[firstShown], copy.LineText(0)[..lines[firstShown].Length]);
        Assert.EndsWith(position, copy.LineText(0), StringComparison.Ordinal);
        Assert.Equal(lines[firstShown + 1], copy.LineText(1));
        Assert.Equal(lines[firstShown + 2], copy.LineText(2));
        Assert.False(copy.CursorVisible);
    }

    [Fact]
    public void Scrolling_back_goes_no_further_than_the_history()
    {
        const int rows = 2, columns = 10, written = 4, tooFar = 50;
        var model = Model(rows, columns);
        var lines = Enumerable.Range(0, written).Select(i => $"row{i}").ToArray();
        Write(model, string.Join("\r\n", lines));

        var copy = Model(rows, columns, NoHistory);
        Write(copy, model.FormattedBack(tooFar));

        Assert.Equal(lines[0], copy.LineText(0));
    }

    [Fact]
    public void A_selection_is_drawn_inverted_and_its_text_is_what_it_covers()
    {
        const int rows = 2, columns = 12, from = 2, to = 5;
        const string top = "first line", bottom = "second line";
        var model = Model(rows, columns);
        Write(model, top + "\r\n" + bottom);
        var selection = new TextSelection(new CellPosition(0, from), new CellPosition(1, to), IsBlock: false);

        var copy = Model(rows, columns, NoHistory);
        Write(copy, model.FormattedBack(0, selection));

        Assert.Equal(top, copy.LineText(0));
        Assert.False(copy.Cell(0, from - 1).Inverse);
        Assert.True(copy.Cell(0, from).Inverse);
        Assert.True(copy.Cell(1, to).Inverse);
        Assert.False(copy.Cell(1, to + 1).Inverse);
        Assert.Equal(top[from..] + "\r\n" + bottom[..(to + 1)], model.TextOf(0, selection, "\r\n"));
    }
}
