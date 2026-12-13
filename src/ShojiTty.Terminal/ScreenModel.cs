using System.Runtime.InteropServices;
using System.Text;
using Roslyn.Utilities;

namespace ShojiTty.Terminal;

/// <summary>
/// A terminal's screen, kept from a program's output: every cell with its
/// attributes, the history that scrolled off the top, the cursor and the
/// modes. What a terminal multiplexer keeps for a session no terminal is
/// showing, so it can be captured, or drawn again on a terminal that attaches.
/// </summary>
/// <remarks>
/// <para>
/// The behaviour follows tmux's (<c>input.c</c>, <c>screen-write.c</c>,
/// <c>grid.c</c>): a wide character is never left half drawn, rows scrolled
/// off a screen whose scroll region starts at its top go to the history,
/// clearing the whole main screen moves what it held into the history first,
/// and a change of width rewraps the wrapped lines of the main screen and its
/// history, so growing taller brings rows back from the history.
/// </para>
/// <para>
/// It only keeps what the output says: queries are not answered, and left
/// and right margins (DECSLRM), which tmux does not support either, are
/// ignored. Not thread-safe.
/// </para>
/// </remarks>
public sealed partial class ScreenModel
{
    /// <summary>
    /// Why the write path is [PerformanceSensitive]: an allocation there lets
    /// the garbage collector stall the echo of a key. The analyzer makes any
    /// allocation in a marked method a build error.
    /// </summary>
    internal const string KeystrokeLatency = "https://github.com/shoji-labs/ShojiTty/pull/29";

    // Tab stops are every 8 columns until a program sets its own.
    private const int TabWidth = 8;

    private readonly VtSequenceReader _reader;
    private readonly GraphemeTable _graphemes = new();
    private readonly LineRing _history;
    private List<ScreenLine> _lines;
    private List<ScreenLine>? _mainLines; // the main screen while the alternate one is shown
    private List<ScreenLine>? _alternateLines; // the alternate screen's rows while the main one is shown, for reuse
    private byte[] _titleUtf8 = [];
    private int _titleLength;
    private bool[] _tabStops;
    private int _row;
    private int _column;
    private bool _pendingWrap; // the last column was written: the next character goes on the next row
    private int _top;
    private int _bottom;
    private TextAttributes _attributes;
    private bool _originMode;
    private bool _autoWrap = true;
    private bool _insertMode;
    private char _g0 = 'B';
    private char _g1 = 'B';
    private bool _shifted; // SO: G1 is in use
    private SavedCursor? _savedMain;
    private SavedCursor? _savedAlternate;
    private Rune? _lastPrinted;
    private bool _sgrMouse;

    /// <summary>An empty screen of <paramref name="rows"/> × <paramref name="columns"/> that keeps up to <paramref name="historyLimit"/> rows of history.</summary>
    public ScreenModel(int rows, int columns, int historyLimit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(columns, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(historyLimit);
        (Rows, Columns) = (rows, columns);
        _reader = new VtSequenceReader(this);
        _history = new LineRing(historyLimit);
        _lines = BlankScreen(rows, columns);
        _tabStops = DefaultTabStops(columns);
        _bottom = rows - 1;
    }

    /// <summary>The screen's height.</summary>
    public int Rows { get; private set; }

    /// <summary>The screen's width.</summary>
    public int Columns { get; private set; }

    /// <summary>How many rows of history are kept at most.</summary>
    public int HistoryLimit => _history.Capacity;

    /// <summary>Rows of history: lines 0 up to this are history, oldest first, and the screen follows.</summary>
    public int HistoryCount => _history.Count;

    /// <summary>The cursor (0-based). On the last column after it was written, the next character goes on the next row.</summary>
    public (int Row, int Column) Cursor => (_row, _column);

    /// <summary>Whether the program shows its cursor (DECTCEM).</summary>
    public bool CursorVisible { get; private set; } = true;

    /// <summary>The program's cursor shape (DECSCUSR parameter; 0 = the terminal's default).</summary>
    public int CursorShape { get; private set; }

    /// <summary>Whether the program is on the alternate screen, which has no history.</summary>
    public bool AlternateScreen { get; private set; }

    /// <summary>Cursor keys in application mode (DECCKM).</summary>
    public bool ApplicationCursorKeys { get; private set; }

    /// <summary>The keypad in application mode (DECKPAM).</summary>
    public bool ApplicationKeypad { get; private set; }

    /// <summary>Whether the program asked for bracketed paste (mode 2004).</summary>
    public bool BracketedPaste { get; private set; }

    /// <summary>Whether the program asked for focus reports (mode 1004).</summary>
    public bool WantsFocus { get; private set; }

    /// <summary>The mouse events the program asked for, or <see langword="null"/>.</summary>
    public MouseTracking? Mouse { get; private set; }

    /// <summary>The program's window title (OSC 0 and 2).</summary>
    public string? Title { get; private set; }

    /// <summary>How many times the program rang the bell.</summary>
    public int Bells { get; private set; }

    /// <summary>Reads the program's output into the model. A sequence or a character cut by the end of <paramref name="output"/> is carried over to the next call.</summary>
    [PerformanceSensitive(KeystrokeLatency)]
    public void Write(ReadOnlySpan<byte> output) => _reader.Read(output);

    /// <summary>The text of line <paramref name="line"/> (history first, then the screen), without the spaces at its end.</summary>
    public string LineText(int line) => LineAt(line).Text(_graphemes);

    /// <summary>Whether line <paramref name="line"/> goes on in the next one: it was wrapped, not ended.</summary>
    public bool IsWrapped(int line) => LineAt(line).Wrapped;

    /// <summary>The cell at <paramref name="column"/> of line <paramref name="line"/> (history first, then the screen).</summary>
    public ScreenCell Cell(int line, int column)
    {
        var row = LineAt(line);
        ArgumentOutOfRangeException.ThrowIfNegative(column);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(column, row.Columns);
        return new ScreenCell(row.Cells[column], _graphemes.Text(row.Cells[column]));
    }

    /// <summary>The screen as text, a line per row as <c>tmux capture-pane</c> gives it, without the empty rows at its end.</summary>
    public string Text()
    {
        var rows = _lines.Select(l => l.Text(_graphemes)).ToList();
        var count = rows.Count;
        while (count > 0 && rows[count - 1].Length == 0)
        {
            count--;
        }

        return string.Join('\n', rows.Take(count));
    }

    /// <summary>Forgets the history.</summary>
    public void ClearHistory() => _history.Clear();

    /// <summary>
    /// Gives the screen a new size, as a terminal does when its window
    /// changes. The main screen and its history are rewrapped at the new
    /// width; the alternate screen is cut or extended. The scroll region
    /// becomes the whole screen.
    /// </summary>
    public void Resize(int rows, int columns)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(columns, 1);
        if (rows == Rows && columns == Columns)
        {
            return;
        }

        if (AlternateScreen)
        {
            // The main screen's cursor is the one 1049 saved, when it did.
            var saved = _savedMain ?? SavedCursor.PowerOn;
            var (row, column, pending) = (saved.Row, saved.Column, saved.PendingWrap);
            _mainLines = Reflow(_mainLines!, ref row, ref column, ref pending, rows, columns);
            if (_savedMain is not null)
            {
                _savedMain = saved with { Row = row, Column = column, PendingWrap = pending };
            }

            ResizeAlternate(rows, columns);
        }
        else
        {
            _lines = Reflow(_lines, ref _row, ref _column, ref _pendingWrap, rows, columns);
        }

        (Rows, Columns) = (rows, columns);
        (_top, _bottom) = (0, rows - 1);
        _tabStops = DefaultTabStops(columns);
    }

    private ScreenLine LineAt(int line)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(line);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(line, _history.Count + Rows);
        return line < _history.Count ? _history[line] : _lines[line - _history.Count];
    }

    private static List<ScreenLine> BlankScreen(int rows, int columns)
    {
        var lines = new List<ScreenLine>(rows);
        for (var i = 0; i < rows; i++)
        {
            lines.Add(new ScreenLine(columns, TextAttributes.Defaults));
        }

        return lines;
    }

    private static bool[] DefaultTabStops(int columns)
    {
        var stops = new bool[columns];
        SetDefaultTabStops(stops);
        return stops;
    }

    [PerformanceSensitive(KeystrokeLatency)]
    private static void SetDefaultTabStops(Span<bool> stops)
    {
        stops.Clear();
        for (var column = TabWidth; column < stops.Length; column += TabWidth)
        {
            stops[column] = true;
        }
    }

    // What erasing leaves: blanks in the current background (back colour erase, as tmux and xterm do).
    [PerformanceSensitive(KeystrokeLatency)]
    private TextAttributes EraseAttributes() => TextAttributes.Defaults with { Background = _attributes.Background };

    private ScreenLine CurrentLine
    {
        [PerformanceSensitive(KeystrokeLatency)]
        get => _lines[_row];
    }

    // The rows, as a span over the list that holds them.
    private Span<ScreenLine> LineSpan
    {
        [PerformanceSensitive(KeystrokeLatency)]
        get => CollectionsMarshal.AsSpan(_lines);
    }

    // --- printing --------------------------------------------------------

    [PerformanceSensitive(KeystrokeLatency)]
    private void Print(Rune character)
    {
        _lastPrinted = character;
        var width = character.Value is >= 0x20 and < 0x7F ? 1 : CellWidth.Of(character);
        if (width == 0)
        {
            Combine(character);
            return;
        }

        if (width > Columns)
        {
            return; // a wide character on a screen one column wide: there is nowhere to put it
        }

        if (_pendingWrap)
        {
            WrapLine();
        }

        if (_column + width > Columns)
        {
            if (_autoWrap)
            {
                WrapLine(); // a wide character does not fit in the last column: it goes whole on the next row
            }
            else
            {
                _column = Columns - width;
            }
        }

        if (_insertMode)
        {
            CurrentLine.Insert(_column, width, TextAttributes.Defaults);
        }

        CurrentLine.Write(_column, GridCell.Of(character.Value, width, _attributes));
        _column += width;
        if (_column >= Columns)
        {
            _column = Columns - 1;
            _pendingWrap = _autoWrap;
        }
    }

    // What Print does for each of these characters, without the cases a
    // narrow character over a narrow one cannot meet.
    [PerformanceSensitive(KeystrokeLatency)]
    private void PrintAscii(ReadOnlySpan<byte> text)
    {
        _lastPrinted = new Rune(text[^1]);
        var attributes = _attributes;
        while (!text.IsEmpty)
        {
            if (_pendingWrap)
            {
                WrapLine();
            }

            // As much as fits on the row; with auto wrap off, a character at a time on the last column.
            var run = text[..Math.Min(text.Length, Columns - _column)];
            var line = CurrentLine;
            var cells = line.Cells.AsSpan(_column, run.Length);
            for (var i = 0; i < run.Length; i++)
            {
                var cell = GridCell.Of(run[i], 1, attributes);
                if (cells[i].Width == 1)
                {
                    cells[i] = cell;
                }
                else
                {
                    line.Write(_column + i, cell); // over half of a wide character
                }
            }

            text = text[run.Length..];
            _column += run.Length;
            if (_column >= Columns)
            {
                _column = Columns - 1;
                _pendingWrap = _autoWrap;
            }
        }
    }

    // A combining mark joins the character before the cursor.
    [PerformanceSensitive(KeystrokeLatency)]
    private void Combine(Rune mark)
    {
        var column = _pendingWrap ? _column : _column - 1;
        if (column < 0)
        {
            return;
        }

        var cells = CurrentLine.Cells.AsSpan();
        if (cells[column].IsRightHalf)
        {
            column--;
        }

        cells[column].Code = _graphemes.Combine(cells[column].Code, mark);
    }

    [PerformanceSensitive(KeystrokeLatency)]
    private void WrapLine()
    {
        CurrentLine.Wrapped = true;
        _column = 0;
        LineFeed();
    }

    [PerformanceSensitive(KeystrokeLatency)]
    private void Repeat(int count)
    {
        if (_lastPrinted is not { } character)
        {
            return;
        }

        // More than a screenful repeats nothing new.
        count = Math.Min(count, Rows * Columns);
        for (var i = 0; i < count; i++)
        {
            Print(character);
        }
    }

    // --- cursor ----------------------------------------------------------

    [PerformanceSensitive(KeystrokeLatency)]
    private void LineFeed()
    {
        _pendingWrap = false;
        if (_row == _bottom)
        {
            ScrollUp(1);
        }
        else if (_row < Rows - 1)
        {
            _row++;
        }
    }

    [PerformanceSensitive(KeystrokeLatency)]
    private void ReverseIndex()
    {
        _pendingWrap = false;
        if (_row == _top)
        {
            ScrollDown(1);
        }
        else if (_row > 0)
        {
            _row--;
        }
    }

    [PerformanceSensitive(KeystrokeLatency)]
    private void CarriageReturn() => (_column, _pendingWrap) = (0, false);

    [PerformanceSensitive(KeystrokeLatency)]
    private void Backspace() => (_column, _pendingWrap) = (Math.Max(0, _column - 1), false);

    [PerformanceSensitive(KeystrokeLatency)]
    private void Tab(int count)
    {
        for (var i = 0; i < count && _column < Columns - 1; i++)
        {
            do
            {
                _column++;
            }
            while (_column < Columns - 1 && !_tabStops[_column]);
        }

        _pendingWrap = false;
    }

    [PerformanceSensitive(KeystrokeLatency)]
    private void BackTab(int count)
    {
        for (var i = 0; i < count && _column > 0; i++)
        {
            do
            {
                _column--;
            }
            while (_column > 0 && !_tabStops[_column]);
        }

        _pendingWrap = false;
    }

    [PerformanceSensitive(KeystrokeLatency)]
    private void ClearTabs(int mode)
    {
        if (mode == 0)
        {
            _tabStops[_column] = false;
        }
        else if (mode == 3)
        {
            Array.Clear(_tabStops);
        }
    }

    // The cursor stays inside the scroll region when it starts there.
    [PerformanceSensitive(KeystrokeLatency)]
    private void CursorUp(int count)
    {
        var limit = _row >= _top ? _top : 0;
        (_row, _pendingWrap) = (Math.Max(limit, _row - count), false);
    }

    [PerformanceSensitive(KeystrokeLatency)]
    private void CursorDown(int count)
    {
        var limit = _row <= _bottom ? _bottom : Rows - 1;
        (_row, _pendingWrap) = (Math.Min(limit, _row + count), false);
    }

    [PerformanceSensitive(KeystrokeLatency)]
    private void SetColumn(int column) => (_column, _pendingWrap) = (Math.Clamp(column, 0, Columns - 1), false);

    // In origin mode rows count from the scroll region's top, and the cursor stays inside it.
    [PerformanceSensitive(KeystrokeLatency)]
    private void SetRow(int row)
    {
        _row = _originMode ? Math.Clamp(_top + row, _top, _bottom) : Math.Clamp(row, 0, Rows - 1);
        _pendingWrap = false;
    }

    [PerformanceSensitive(KeystrokeLatency)]
    private void SetPosition(int row, int column)
    {
        SetRow(row);
        SetColumn(column);
    }

    [PerformanceSensitive(KeystrokeLatency)]
    private void SetScrollRegion(int top, int bottom)
    {
        var first = top <= 0 ? 0 : top - 1;
        var last = bottom <= 0 ? Rows - 1 : Math.Min(bottom, Rows) - 1;
        if (first >= last)
        {
            return;
        }

        (_top, _bottom) = (first, last);
        SetPosition(0, 0);
    }

    [PerformanceSensitive(KeystrokeLatency)]
    private SavedCursor SaveState() => new()
    {
        Row = _row,
        Column = _column,
        PendingWrap = _pendingWrap,
        Attributes = _attributes,
        OriginMode = _originMode,
        G0 = _g0,
        G1 = _g1,
        Shifted = _shifted,
    };

    [PerformanceSensitive(KeystrokeLatency)]
    private void SaveCursor()
    {
        if (AlternateScreen)
        {
            _savedAlternate = SaveState();
        }
        else
        {
            _savedMain = SaveState();
        }
    }

    // Nothing saved restores the power-on state: home, no attributes.
    [PerformanceSensitive(KeystrokeLatency)]
    private void RestoreCursor(SavedCursor? saved)
    {
        var state = saved ?? SavedCursor.PowerOn;
        _row = Math.Clamp(state.Row, 0, Rows - 1);
        _column = Math.Clamp(state.Column, 0, Columns - 1);
        _pendingWrap = state.PendingWrap && _column == Columns - 1;
        (_attributes, _originMode, _g0, _g1, _shifted) = (state.Attributes, state.OriginMode, state.G0, state.G1, state.Shifted);
    }

    [PerformanceSensitive(KeystrokeLatency)]
    private void RestoreCursor() => RestoreCursor(AlternateScreen ? _savedAlternate : _savedMain);

    // --- scrolling -------------------------------------------------------

    // Rows scrolled off a region that starts at the top of the main screen go
    // to the history.
    [PerformanceSensitive(KeystrokeLatency)]
    private void ScrollUp(int count)
    {
        count = Math.Min(count, _bottom - _top + 1);
        var keep = _top == 0 && !AlternateScreen;
        var region = LineSpan[_top..(_bottom + 1)];
        for (var i = 0; i < count; i++)
        {
            var gone = region[0];
            region[1..].CopyTo(region);

            // The row that leaves, the screen's or the history's oldest, is the new blank one.
            region[^1] = Cleared(keep ? _history.Add(gone) : gone);
        }
    }

    [PerformanceSensitive(KeystrokeLatency)]
    private void ScrollDown(int count) => ShiftDown(_top, count);

    [PerformanceSensitive(KeystrokeLatency)]
    private void InsertLines(int count)
    {
        if (_row < _top || _row > _bottom)
        {
            return;
        }

        ShiftDown(_row, count);
        CarriageReturn();
    }

    [PerformanceSensitive(KeystrokeLatency)]
    private void DeleteLines(int count)
    {
        if (_row < _top || _row > _bottom)
        {
            return;
        }

        count = Math.Min(count, _bottom - _row + 1);
        var region = LineSpan[_row..(_bottom + 1)];
        for (var i = 0; i < count; i++)
        {
            var gone = region[0];
            region[1..].CopyTo(region);
            region[^1] = Cleared(gone);
        }

        CarriageReturn();
    }

    // Rows `from` to the region's bottom move down `count`; those pushed off come back blank at `from`.
    [PerformanceSensitive(KeystrokeLatency)]
    private void ShiftDown(int from, int count)
    {
        count = Math.Min(count, _bottom - from + 1);
        var region = LineSpan[from..(_bottom + 1)];
        for (var i = 0; i < count; i++)
        {
            var gone = region[^1];
            region[..^1].CopyTo(region[1..]);
            region[0] = Cleared(gone);
        }
    }

    // --- erasing ---------------------------------------------------------

    [PerformanceSensitive(KeystrokeLatency)]
    private void EraseLine(int mode)
    {
        var line = CurrentLine;
        switch (mode)
        {
            case 0:
                line.Blank(_column, Columns, EraseAttributes());
                line.Wrapped = false;
                break;
            case 1:
                line.Blank(0, _column + 1, EraseAttributes());
                break;
            case 2:
                line.Clear(Columns, EraseAttributes());
                break;
        }
    }

    [PerformanceSensitive(KeystrokeLatency)]
    private void EraseDisplay(int mode)
    {
        switch (mode)
        {
            case 0:
                EraseLine(0);
                ReplaceRows(_row + 1, Rows);
                break;
            case 1:
                ReplaceRows(0, _row);
                EraseLine(1);
                break;
            case 2:
                if (!AlternateScreen)
                {
                    KeepScreenInHistory();
                }

                ReplaceRows(0, Rows);
                break;
            case 3:
                _history.Clear();
                break;
        }
    }

    // What a clear of the whole main screen erases goes to the history first,
    // down to its last non-blank row, as tmux does (its scroll-on-clear).
    [PerformanceSensitive(KeystrokeLatency)]
    private void KeepScreenInHistory()
    {
        var lines = LineSpan;
        var last = lines.Length - 1;
        while (last >= 0 && lines[last].IsBlank)
        {
            last--;
        }

        foreach (ref var line in lines[..(last + 1)])
        {
            line = Cleared(_history.Add(line));
        }
    }

    [PerformanceSensitive(KeystrokeLatency)]
    private void ReplaceRows(int from, int to)
    {
        foreach (var line in LineSpan[from..to])
        {
            line.Clear(Columns, EraseAttributes());
        }
    }

    // A row to use as a new blank one: `reused` cleared, or a new row when there is none.
    [PerformanceSensitive(KeystrokeLatency)]
    private ScreenLine Cleared(ScreenLine? reused)
    {
        if (reused is null)
        {
            return NewLine();
        }

        reused.Clear(Columns, EraseAttributes());
        return reused;
    }

    // The history is still growing to its limit and keeps the row that left:
    // the one allocation scrolling makes.
    private ScreenLine NewLine() => new(Columns, EraseAttributes());

    [PerformanceSensitive(KeystrokeLatency)]
    private void EraseCells(int count) => CurrentLine.Blank(_column, _column + count, EraseAttributes());

    [PerformanceSensitive(KeystrokeLatency)]
    private void InsertCells(int count)
    {
        CurrentLine.Insert(_column, count, EraseAttributes());
        _pendingWrap = false;
    }

    [PerformanceSensitive(KeystrokeLatency)]
    private void DeleteCells(int count)
    {
        CurrentLine.Delete(_column, count, EraseAttributes());
        _pendingWrap = false;
    }

    // --- screens ---------------------------------------------------------

    // The alternate screen starts blank every time, as tmux's does.
    [PerformanceSensitive(KeystrokeLatency)]
    private void UseAlternateScreen(bool on, bool keepCursor)
    {
        if (on == AlternateScreen)
        {
            return;
        }

        if (on)
        {
            if (keepCursor)
            {
                _savedMain = SaveState();
            }

            _mainLines = _lines;
            _lines = BlankAlternateScreen();
            AlternateScreen = true;
        }
        else
        {
            _alternateLines = _lines;
            _lines = _mainLines!;
            _mainLines = null;
            AlternateScreen = false;
            if (keepCursor)
            {
                RestoreCursor(_savedMain);
            }
        }
    }

    // The rows the alternate screen had last time, cleared; new ones the first time, or after a resize.
    [PerformanceSensitive(KeystrokeLatency)]
    private List<ScreenLine> BlankAlternateScreen()
    {
        if (_alternateLines is not { } lines || lines.Count != Rows)
        {
            return BlankScreen(Rows, Columns);
        }

        _alternateLines = null;
        foreach (var line in CollectionsMarshal.AsSpan(lines))
        {
            line.Clear(Columns, TextAttributes.Defaults);
        }

        return lines;
    }

    // RIS: everything but the history and the title back to how it started.
    [PerformanceSensitive(KeystrokeLatency)]
    private void HardReset()
    {
        if (AlternateScreen)
        {
            UseAlternateScreen(false, keepCursor: false);
        }

        foreach (var line in LineSpan)
        {
            line.Clear(Columns, TextAttributes.Defaults);
        }

        SetDefaultTabStops(_tabStops);
        (_row, _column, _pendingWrap, _top, _bottom) = (0, 0, false, 0, Rows - 1);
        (_attributes, _originMode, _autoWrap, _insertMode) = (TextAttributes.Defaults, false, true, false);
        (_g0, _g1, _shifted, _savedMain, _savedAlternate, _lastPrinted) = ('B', 'B', false, null, null, null);
        (CursorVisible, CursorShape, ApplicationCursorKeys, ApplicationKeypad, BracketedPaste, WantsFocus, Mouse, _sgrMouse) =
            (true, 0, false, false, false, false, null, false);
    }

    // DECALN: the screen full of E, to line a terminal up.
    [PerformanceSensitive(KeystrokeLatency)]
    private void AlignmentTest()
    {
        var letter = GridCell.Of('E', 1, TextAttributes.Defaults);
        foreach (var line in LineSpan)
        {
            line.Cells.AsSpan().Fill(letter);
            line.Wrapped = false;
        }

        (_top, _bottom) = (0, Rows - 1);
        SetPosition(0, 0);
    }

    // --- resizing --------------------------------------------------------

    // The alternate screen is not rewrapped: its program draws it again. Rows
    // go from the bottom while they are blank and below the cursor, then from
    // the top.
    private void ResizeAlternate(int rows, int columns)
    {
        foreach (var line in _lines)
        {
            line.Resize(columns);
            line.Wrapped = false;
        }

        while (_lines.Count > rows)
        {
            if (_row < _lines.Count - 1 && _lines[^1].IsBlank)
            {
                _lines.RemoveAt(_lines.Count - 1);
            }
            else
            {
                _lines.RemoveAt(0);
                _row = Math.Max(0, _row - 1);
            }
        }

        while (_lines.Count < rows)
        {
            _lines.Add(new ScreenLine(columns, TextAttributes.Defaults));
        }

        _column = Math.Min(_column, columns - 1);
        _pendingWrap = false;
    }

    // The main screen and the history as one list of lines, joined where they
    // were wrapped and wrapped again at `columns`. The new screen is the last
    // `rows` of them, so the cursor's row stays in it, padded with blank rows
    // when there are fewer; what is above goes back to the history.
    private List<ScreenLine> Reflow(List<ScreenLine> screen, ref int row, ref int column, ref bool pendingWrap, int rows, int columns)
    {
        var physical = new List<ScreenLine>(_history.Count + screen.Count);
        for (var i = 0; i < _history.Count; i++)
        {
            physical.Add(_history[i]);
        }

        // The blank rows below the cursor hold nothing to keep.
        var last = screen.Count - 1;
        while (last > row && screen[last].IsBlank)
        {
            last--;
        }

        physical.AddRange(screen.Take(last + 1));

        var cursorLine = _history.Count + row;
        var rewrapped = new List<ScreenLine>(physical.Count);
        var logical = new List<GridCell>();
        var cursorCell = -1;
        var cursor = new CursorPlace();
        for (var i = 0; i < physical.Count; i++)
        {
            var line = physical[i];
            if (i == cursorLine)
            {
                cursorCell = logical.Count + column + (pendingWrap ? 1 : 0);
            }

            logical.AddRange(line.Cells.AsSpan(0, Kept(physical, i)));
            if (!line.Wrapped || i == physical.Count - 1)
            {
                Rewrap(logical, columns, rewrapped, cursorCell, ref cursor);
                logical.Clear();
                cursorCell = -1;
            }
        }

        var first = Math.Min(Math.Max(0, rewrapped.Count - rows), cursor.Line);
        _history.Clear();
        for (var i = Math.Max(0, first - _history.Capacity); i < first; i++)
        {
            _history.Add(rewrapped[i]);
        }

        var lines = rewrapped.GetRange(first, Math.Min(rows, rewrapped.Count - first));
        while (lines.Count < rows)
        {
            lines.Add(new ScreenLine(columns, TextAttributes.Defaults));
        }

        (row, column, pendingWrap) = (cursor.Line - first, cursor.Column, cursor.PendingWrap);
        return lines;
    }

    // The cells of physical line `index` that belong to its logical line: up
    // to its end when it was wrapped, without the blank its program left when
    // a wide character did not fit and went to the next row.
    private static int Kept(List<ScreenLine> physical, int index)
    {
        var line = physical[index];
        if (!line.Wrapped)
        {
            return line.Length;
        }

        var next = index + 1 < physical.Count ? physical[index + 1] : null;
        var padded = next is not null && next.Cells[0].Width == 2 && line.Cells[^1].IsDefaultBlank;
        return padded ? line.Columns - 1 : line.Columns;
    }

    private static void Rewrap(List<GridCell> logical, int columns, List<ScreenLine> lines, int cursorCell, ref CursorPlace cursor)
    {
        var line = new ScreenLine(columns, TextAttributes.Defaults);
        var column = 0;
        var leadColumn = 0;
        for (var i = 0; i < logical.Count; i++)
        {
            var cell = logical[i];
            if (cell.IsRightHalf)
            {
                // Written with its left half; the cursor on it is beside that.
                if (i == cursorCell)
                {
                    cursor = new CursorPlace(lines.Count, Math.Min(leadColumn + 1, columns - 1), false);
                }

                continue;
            }

            if (cell.Width > columns)
            {
                cell = GridCell.Blank(cell.Attributes); // wide, on a screen one column wide
            }

            if (column + cell.Width > columns)
            {
                line.Wrapped = true;
                lines.Add(line);
                line = new ScreenLine(columns, TextAttributes.Defaults);
                column = 0;
            }

            if (i == cursorCell)
            {
                cursor = new CursorPlace(lines.Count, column, false);
            }

            line.Write(column, cell);
            leadColumn = column;
            column += cell.Width;
        }

        if (cursorCell >= logical.Count)
        {
            // Past the text: as far past it as it was.
            var past = column + (cursorCell - logical.Count);
            if (past < columns)
            {
                cursor = new CursorPlace(lines.Count, past, false);
            }
            else if (past == columns)
            {
                cursor = new CursorPlace(lines.Count, columns - 1, true);
            }
            else
            {
                lines.Add(line);
                for (var down = (past / columns) - 1; down > 0; down--)
                {
                    lines.Add(new ScreenLine(columns, TextAttributes.Defaults));
                }

                line = new ScreenLine(columns, TextAttributes.Defaults);
                cursor = new CursorPlace(lines.Count, past % columns, false);
            }
        }

        lines.Add(line);
    }

    private readonly record struct CursorPlace(int Line, int Column, bool PendingWrap);

    /// <summary>What DECSC keeps, and DECRC brings back.</summary>
    private readonly record struct SavedCursor
    {
        /// <summary>What a restore with nothing saved gives: home, no attributes, ASCII in both sets.</summary>
        public static SavedCursor PowerOn => new() { G0 = 'B', G1 = 'B' };

        public int Row { get; init; }

        public int Column { get; init; }

        public bool PendingWrap { get; init; }

        public TextAttributes Attributes { get; init; }

        public bool OriginMode { get; init; }

        public char G0 { get; init; }

        public char G1 { get; init; }

        public bool Shifted { get; init; }
    }
}
