using System.Runtime.InteropServices;
using System.Text;
using Roslyn.Utilities;

namespace ShojiTty.Terminal;

/// <summary>
/// Writes the escape sequences that bring a terminal from one screen to
/// another. Keep one per terminal: it reuses its buffers, so that once they
/// have grown to what the screen needs, it allocates nothing. Not thread-safe.
/// </summary>
public sealed class ScreenChanges
{
    // Unchanged cells up to this many are printed again: moving over them takes as many characters.
    private const int ShortGap = 4;

    // Characters it takes to scroll part of a screen (a region set and reset, two moves): it must save more.
    private const int ScrollCost = 24;

    private const int UnknownRow = -1;

    private readonly StringBuilder _sb = new();
    private readonly Encoder _utf8 = Encoding.UTF8.GetEncoder();
    private byte[] _bytes = [];

    // What the terminal shows, followed as sequences are written. Only valid during a call.
    private GridCell[] _shown = [];
    private int _cursorRow;
    private int _cursorColumn;
    private TextAttributes _pen;
    private PrintingModes _printing;

    // For finding a scroll: each row's hash now and before, and its length.
    private ulong[] _now = [];
    private ulong[] _before = [];
    private int[] _lengths = [];

    /// <summary>
    /// The escape sequences (UTF-8) that turn a terminal showing
    /// <paramref name="older"/> into one showing <paramref name="newer"/>,
    /// with its cursor and modes: only what changed, and nothing when nothing
    /// did. They draw the whole screen, over whatever the terminal shows, when
    /// <paramref name="older"/> is null, has another size, comes from another
    /// model, or was on the other of the main and alternate screens. Valid
    /// until the next call.
    /// </summary>
    /// <remarks>
    /// The terminal has <paramref name="newer"/>'s size, and got to
    /// <paramref name="older"/> through this method. One that shows output as
    /// it arrives may show the screen half drawn: send it inside a
    /// synchronized update.
    /// </remarks>
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    public ReadOnlyMemory<byte> Between(ScreenSnapshot? older, ScreenSnapshot newer)
    {
        _sb.Clear();
        EnsureSize(newer);
        if (older is not null && newer.IsComparable(older))
        {
            DrawChanges(older, newer);
        }
        else
        {
            DrawAll(newer);
        }

        return Encoded();
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void DrawChanges(ScreenSnapshot older, ScreenSnapshot newer)
    {
        var was = older.Modes;
        (_pen, _printing) = (was.Attributes, was.Printing);

        // On the last column the terminal may be waiting to wrap: not a place to print from.
        (_cursorRow, _cursorColumn) = (was.CursorColumn < newer.Columns - 1 ? was.CursorRow : UnknownRow, was.CursorColumn);

        if (!Same(older.Cells, newer.Cells))
        {
            older.Cells.CopyTo(_shown);
            ResetPrinting(newer.Rows);
            Scroll(newer);
            DrawRows(newer);
        }

        SetPrintingAndCursor(newer);
        SetInputModes(was, newer.Modes);
    }

    // The terminal may show anything, in any mode.
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void DrawAll(ScreenSnapshot newer)
    {
        Vt.CursorVisible(_sb, false);
        Vt.AlternateScreen(_sb, newer.Modes.AlternateScreen);
        PrintingModes.Reset(_sb);
        _printing = PrintingModes.PowerOn(newer.Rows);
        Vt.SgrResetAll(_sb);
        _pen = TextAttributes.Defaults;
        Vt.EraseScreen(_sb);
        _cursorRow = UnknownRow;
        _shown.AsSpan().Fill(GridCell.Blank(TextAttributes.Defaults));
        DrawRows(newer);

        SetPrintingAndCursor(newer);
        _sb.Append("\u001b[0 q\u001b[?1l\u001b>\u001b[?2004l\u001b[?1004l\u001b[?1000l\u001b[?1002l\u001b[?1003l\u001b[?1006l");
        SetInputModes(default, newer.Modes);
    }

    // --- cells -----------------------------------------------------------

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void DrawRows(ScreenSnapshot newer)
    {
        for (var row = 0; row < newer.Rows; row++)
        {
            DrawRow(newer, row, _shown.AsSpan(row * newer.Columns, newer.Columns));
        }
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void DrawRow(ScreenSnapshot newer, int row, ReadOnlySpan<GridCell> shown)
    {
        var cells = newer.Row(row);
        if (Same(cells, shown))
        {
            return;
        }

        var length = LengthOf(cells);
        for (var column = 0; column < length; column++)
        {
            if (Same(cells[column], shown[column]))
            {
                continue;
            }

            // A wide character is printed from its left half.
            var from = cells[column].IsRightHalf ? column - 1 : column;
            var to = EndOfChange(cells[..length], shown, column + 1);
            Print(newer, row, from, to);
            column = to - 1;
        }

        if (LengthOf(shown) > length)
        {
            MoveTo(row, length);
            SetPen(TextAttributes.Defaults);
            Vt.EraseToEndOfLine(_sb);
        }
    }

    // Where the changed cells before `end`, and those a short gap further on, stop.
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private static int EndOfChange(ReadOnlySpan<GridCell> cells, ReadOnlySpan<GridCell> shown, int end)
    {
        for (var column = end; column < cells.Length && column <= end + ShortGap; column++)
        {
            if (!Same(cells[column], shown[column]))
            {
                end = column + 1;
            }
        }

        return end < cells.Length && cells[end].IsRightHalf ? end + 1 : end;
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void Print(ScreenSnapshot newer, int row, int from, int to)
    {
        MoveTo(row, from);
        var isAscii = true;
        foreach (ref readonly var cell in newer.Row(row)[from..to])
        {
            if (!cell.IsRightHalf)
            {
                SetPen(cell.Attributes);
                newer.AppendText(_sb, cell);
                isAscii &= cell.Code is >= ' ' and <= '~';
            }
        }

        // Terminals disagree on the width of some characters, and wait to wrap after the last column.
        (_cursorRow, _cursorColumn) = (isAscii && to < newer.Columns ? row : UnknownRow, to);
    }

    // --- scrolling -------------------------------------------------------

    // When rows moved up or down together, moves them on the terminal too.
    // What is not right after that is drawn.
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void Scroll(ScreenSnapshot newer)
    {
        if (!HasSeveralChangedRows(newer))
        {
            return; // most often a character typed, for which nothing moves
        }

        var (top, bottom, up) = FindScroll(newer);
        if (up == 0)
        {
            return;
        }

        var isWhole = top == 0 && bottom == newer.Rows - 1;
        SetPen(TextAttributes.Defaults); // the rows that come in take its background
        if (!isWhole)
        {
            Vt.ScrollRegion(_sb, top, bottom);
            _cursorRow = UnknownRow;
        }

        // A line feed on the last row, or a reverse one on the first, scrolls one row.
        MoveTo(up > 0 ? bottom : top, 0);
        for (var i = 0; i < Math.Abs(up); i++)
        {
            _sb.Append(up > 0 ? "\n" : "\u001bM");
        }

        if (!isWhole)
        {
            Vt.ScrollRegion(_sb, null, null);
            _cursorRow = UnknownRow;
        }

        var region = _shown.AsSpan((top * newer.Columns)..((bottom + 1) * newer.Columns));
        var moved = Math.Abs(up) * newer.Columns;
        var blank = GridCell.Blank(TextAttributes.Defaults);
        if (up > 0)
        {
            region[moved..].CopyTo(region);
            region[^moved..].Fill(blank);
        }
        else
        {
            region[..^moved].CopyTo(region[moved..]);
            region[..moved].Fill(blank);
        }
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private bool HasSeveralChangedRows(ScreenSnapshot newer)
    {
        var changed = 0;
        for (var row = 0; row < newer.Rows && changed < 2; row++)
        {
            changed += Same(newer.Row(row), _shown.AsSpan(row * newer.Columns, newer.Columns)) ? 0 : 1;
        }

        return changed > 1;
    }

    // The scroll that saves most: a run of rows that are on the terminal
    // already, `Up` rows further down (or up, when negative). Up 0: none.
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private (int Top, int Bottom, int Up) FindScroll(ScreenSnapshot newer)
    {
        var rows = newer.Rows;
        for (var row = 0; row < rows; row++)
        {
            _now[row] = HashOf(newer.Row(row));
            _before[row] = HashOf(_shown.AsSpan(row * newer.Columns, newer.Columns));
            _lengths[row] = LengthOf(newer.Row(row));
        }

        var best = (Top: 0, Bottom: 0, Up: 0);
        var mostSaved = ScrollCost;
        for (var up = 1 - rows; up < rows; up++)
        {
            if (up == 0)
            {
                continue;
            }

            var saved = -Math.Abs(up);
            var first = Math.Max(0, -up);
            for (var row = first; row < Math.Min(rows, rows - up); row++)
            {
                if (_now[row] != _before[row + up])
                {
                    (saved, first) = (-Math.Abs(up), row + 1);
                    continue;
                }

                saved += _now[row] == _before[row] ? 0 : _lengths[row];
                if (saved > mostSaved)
                {
                    mostSaved = saved;
                    best = up > 0 ? (first, row + up, up) : (first + up, row, up);
                }
            }
        }

        return best;
    }

    // --- modes -----------------------------------------------------------

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void ResetPrinting(int rows)
    {
        var powerOn = PrintingModes.PowerOn(rows);
        if (_printing != powerOn)
        {
            PrintingModes.Reset(_sb);
            (_printing, _cursorRow) = (powerOn, UnknownRow);
        }
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void SetPrintingAndCursor(ScreenSnapshot newer)
    {
        var modes = newer.Modes;
        if (_printing != modes.Printing)
        {
            ResetPrinting(newer.Rows);
            modes.Printing.Set(_sb, newer.Rows);
            (_printing, _cursorRow) = (modes.Printing, UnknownRow);
        }

        SetPen(modes.Attributes);
        MoveTo(modes.CursorRow, modes.CursorColumn);
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void SetInputModes(in TerminalModes was, in TerminalModes modes)
    {
        if (modes.CursorShape != was.CursorShape)
        {
            _sb.Append("\u001b[").Append(modes.CursorShape).Append(" q");
        }

        if (modes.CursorVisible != was.CursorVisible)
        {
            Vt.CursorVisible(_sb, modes.CursorVisible);
        }

        SetMode("1", was.ApplicationCursorKeys, modes.ApplicationCursorKeys);
        if (modes.ApplicationKeypad != was.ApplicationKeypad)
        {
            _sb.Append(modes.ApplicationKeypad ? "\u001b=" : "\u001b>");
        }

        SetMode("2004", was.BracketedPaste, modes.BracketedPaste);
        SetMode("1004", was.WantsFocus, modes.WantsFocus);
        if (modes.Mouse != was.Mouse)
        {
            if (was.Mouse is { } old)
            {
                SetMode(ScreenModel.MouseMode(old), true, false);
            }

            if (modes.Mouse is { } tracking)
            {
                SetMode(ScreenModel.MouseMode(tracking), false, true);
            }
        }

        SetMode("1006", was.SgrMouse, modes.SgrMouse);
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void SetMode(string mode, bool was, bool on)
    {
        if (was != on)
        {
            _sb.Append("\u001b[?").Append(mode).Append(on ? 'h' : 'l');
        }
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void SetPen(TextAttributes attributes)
    {
        Vt.SgrDiff(_sb, _pen, attributes);
        _pen = attributes;
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void MoveTo(int row, int column)
    {
        if (_cursorRow != row || _cursorColumn != column)
        {
            // In origin mode rows count from the scroll region's top.
            Vt.MoveTo(_sb, _printing.Origin ? row - _printing.Top : row, column);
            (_cursorRow, _cursorColumn) = (row, column);
        }
    }

    // --- comparing -------------------------------------------------------

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private static bool Same(in GridCell a, in GridCell b) => a.Code == b.Code && a.Width == b.Width && a.Attributes == b.Attributes;

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private static bool Same(ReadOnlySpan<GridCell> a, ReadOnlySpan<GridCell> b) =>
        MemoryMarshal.AsBytes(a).SequenceEqual(MemoryMarshal.AsBytes(b)); // a cell has no padding

    // Two rows with one hash may differ: the scroll is then a poor one, and drawing puts it right.
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private static ulong HashOf(ReadOnlySpan<GridCell> cells)
    {
        // A polynomial over the cells' four words each. The factors are odd
        // and otherwise arbitrary (xxHash64's primes).
        const ulong first = 11400714785074694791, second = 14029467366897019727, third = 1609587929392839161, fourth = 9650029242287828579, next = 2870177450012600261;
        var words = MemoryMarshal.Cast<GridCell, ulong>(cells);
        ulong hash = 0;
        for (; words.Length >= 4; words = words[4..])
        {
            hash = (hash * next) + (words[0] * first) + (words[1] * second) + (words[2] * third) + (words[3] * fourth);
        }

        return hash ^ (hash >> 32);
    }

    // Cells up to the last one that is not a default blank.
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private static int LengthOf(ReadOnlySpan<GridCell> cells)
    {
        var length = cells.Length;
        while (length > 0 && cells[length - 1].IsDefaultBlank)
        {
            length--;
        }

        return length;
    }

    // --- buffers ---------------------------------------------------------

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private ReadOnlyMemory<byte> Encoded()
    {
        var most = Encoding.UTF8.GetMaxByteCount(_sb.Length);
        if (_bytes.Length < most)
        {
            GrowBytes(most);
        }

        // The encoder keeps the half of a character that a chunk may end with for the next one.
        var length = 0;
        foreach (var chunk in _sb.GetChunks())
        {
            length += _utf8.GetBytes(chunk.Span, _bytes.AsSpan(length), flush: false);
        }

        length += _utf8.GetBytes([], _bytes.AsSpan(length), flush: true);
        return _bytes.AsMemory(0, length);
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void EnsureSize(ScreenSnapshot newer)
    {
        if (_shown.Length != newer.Cells.Length || _now.Length != newer.Rows)
        {
            Resize(newer.Cells.Length, newer.Rows);
        }
    }

    private void Resize(int cells, int rows)
    {
        _shown = new GridCell[cells];
        (_now, _before, _lengths) = (new ulong[rows], new ulong[rows], new int[rows]);
    }

    private void GrowBytes(int length) => _bytes = new byte[Math.Max(length, _bytes.Length * 2)];
}

/// <summary>The modes that change where printed text lands or what it shows.</summary>
internal readonly record struct PrintingModes(int Top, int Bottom, bool Origin, bool AutoWrap, bool Insert, char G0, char G1, bool Shifted)
{
    /// <summary>A terminal's own at power-on: text lands at the cursor, as it is.</summary>
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    public static PrintingModes PowerOn(int rows) => new(0, rows - 1, Origin: false, AutoWrap: true, Insert: false, 'B', 'B', Shifted: false);

    /// <summary>Back to <see cref="PowerOn"/>, whatever was set. Moves the cursor.</summary>
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    public static void Reset(StringBuilder sb) => sb.Append("\u001b[r\u001b[?6l\u001b[?7h\u001b[4l\u001b(B\u001b)B\u000f");

    /// <summary>Sets these modes on a terminal that has <see cref="PowerOn"/>'s. May move the cursor.</summary>
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    public void Set(StringBuilder sb, int rows)
    {
        if (Top != 0 || Bottom != rows - 1)
        {
            Vt.ScrollRegion(sb, Top, Bottom);
        }

        if (Origin)
        {
            sb.Append("\u001b[?6h");
        }

        if (!AutoWrap)
        {
            Vt.AutoWrap(sb, false);
        }

        if (Insert)
        {
            sb.Append("\u001b[4h");
        }

        if (G0 != 'B')
        {
            sb.Append("\u001b(").Append(G0);
        }

        if (G1 != 'B')
        {
            sb.Append("\u001b)").Append(G1);
        }

        if (Shifted)
        {
            sb.Append('\u000e');
        }
    }
}
