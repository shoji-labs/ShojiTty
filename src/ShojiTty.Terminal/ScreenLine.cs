using System.Text;
using Roslyn.Utilities;

namespace ShojiTty.Terminal;

/// <summary>
/// One cell of a <see cref="ScreenModel"/>'s grid. It holds no reference, so
/// the garbage collector never looks inside a row, however much history there
/// is, and printing allocates nothing.
/// </summary>
internal struct GridCell
{
    private const int Space = ' ';

    /// <summary>The character: a Unicode scalar value, or below 0 a grapheme cluster in the model's <see cref="GraphemeTable"/>.</summary>
    public int Code;

    public TextAttributes Attributes;

    /// <summary>
    /// Cells the character takes: 1, 2 for the left half of a wide character,
    /// 0 for its right half. An int, so that a cell has no padding and equal
    /// cells have equal bytes.
    /// </summary>
    public int Width;

    public readonly bool IsRightHalf => Width == 0;

    /// <summary>Blank and with no attributes: what a line holds past its end.</summary>
    public readonly bool IsDefaultBlank => Width == 1 && Code == Space && Attributes == TextAttributes.Defaults;

    /// <summary>Appends the character, when the cell holds a single one (<see cref="Code"/> is not below 0).</summary>
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    public readonly void AppendCharacter(StringBuilder text)
    {
        Span<char> utf16 = stackalloc char[2];
        var length = new Rune(Code).EncodeToUtf16(utf16);
        text.Append(utf16[..length]);
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    public static GridCell Blank(TextAttributes attributes) => new() { Code = Space, Attributes = attributes, Width = 1 };

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    public static GridCell Of(int code, int width, TextAttributes attributes) => new() { Code = code, Attributes = attributes, Width = width };

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    public static GridCell RightHalf(TextAttributes attributes) => new() { Attributes = attributes, Width = 0 };
}

/// <summary>
/// The text of a <see cref="ScreenModel"/>'s cells. A character is its own
/// code; a character with combining marks is kept here once and its cells
/// hold its number. Clusters are few, so the table only grows.
/// </summary>
internal sealed class GraphemeTable
{
    private static readonly string[] AsciiText = CreateAsciiText();

    private readonly List<string> _clusters = [];
    private readonly Dictionary<string, int> _codes = new(StringComparer.Ordinal);
    private readonly Dictionary<(int Code, int Mark), int> _combined = [];

    /// <summary>The code of the character <paramref name="code"/> with <paramref name="mark"/> added to it.</summary>
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    public int Combine(int code, Rune mark)
    {
        if (!_combined.TryGetValue((code, mark.Value), out var combined))
        {
            combined = AddCombined(code, mark);
        }

        return combined;
    }

    /// <summary>What the cell shows: " " when blank, "" for the right half of a wide character.</summary>
    public string Text(GridCell cell) => cell.IsRightHalf ? string.Empty : Text(cell.Code);

    private string Text(int code) => code switch
    {
        < 0 => _clusters[-code - 1],
        < 128 => AsciiText[code],
        _ => char.ConvertFromUtf32(code),
    };

    // A cluster met for the first time: its text is the one allocation.
    private int AddCombined(int code, Rune mark)
    {
        var cluster = Text(code) + mark.ToString();
        if (!_codes.TryGetValue(cluster, out var index))
        {
            index = _clusters.Count;
            _clusters.Add(cluster);
            _codes.Add(cluster, index);
        }

        var combined = -(index + 1);
        _combined.Add((code, mark.Value), combined);
        return combined;
    }

    /// <summary>Appends what the cell shows, without allocating for a single character.</summary>
    public void Append(StringBuilder text, GridCell cell)
    {
        if (cell.IsRightHalf)
        {
            return;
        }

        if (cell.Code < 0)
        {
            text.Append(_clusters[-cell.Code - 1]);
            return;
        }

        cell.AppendCharacter(text);
    }

    private static string[] CreateAsciiText()
    {
        var text = new string[128];
        for (var i = 0; i < text.Length; i++)
        {
            text[i] = ((char)i).ToString();
        }

        return text;
    }
}

/// <summary>
/// One row of a <see cref="ScreenModel"/>, on the screen or in its history.
/// A wide character is never left half on a row: every operation that would
/// cut one blanks both halves, as tmux's grid does.
/// </summary>
internal sealed class ScreenLine
{
    public ScreenLine(int columns, TextAttributes fill)
    {
        Cells = new GridCell[columns];
        Cells.AsSpan().Fill(GridCell.Blank(fill));
    }

    public GridCell[] Cells { get; private set; }

    /// <summary>Makes the row blank and <paramref name="columns"/> wide, reusing its cells when it can.</summary>
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    public void Clear(int columns, TextAttributes fill)
    {
        if (Cells.Length != columns)
        {
            NewCells(columns);
        }

        Cells.AsSpan().Fill(GridCell.Blank(fill));
        Wrapped = false;
    }

    /// <summary>The text goes on in the next row: it was wrapped there, not ended with a line feed.</summary>
    public bool Wrapped { get; set; }

    public int Columns => Cells.Length;

    /// <summary>Cells up to the last one that is not a default blank.</summary>
    public int Length
    {
        [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
        get
        {
            var cells = Cells.AsSpan();
            var length = cells.Length;
            while (length > 0 && cells[length - 1].IsDefaultBlank)
            {
                length--;
            }

            return length;
        }
    }

    /// <summary>Nothing in it, and it does not go on in the next row.</summary>
    public bool IsBlank => !Wrapped && Length == 0;

    /// <summary>The row's text, without the spaces at its end.</summary>
    public string Text(GraphemeTable graphemes)
    {
        var text = new StringBuilder(Cells.Length);
        foreach (var cell in Cells)
        {
            graphemes.Append(text, cell);
        }

        return text.ToString().TrimEnd(' ');
    }

    /// <summary>Puts <paramref name="cell"/> at <paramref name="column"/>, and its right half after it when it is wide.</summary>
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    public void Write(int column, GridCell cell)
    {
        SplitWideAt(column);
        SplitWideAt(column + cell.Width);
        var cells = Cells.AsSpan();
        cells[column] = cell;
        if (cell.Width == 2)
        {
            cells[column + 1] = GridCell.RightHalf(cell.Attributes);
        }
    }

    /// <summary>Blanks columns <paramref name="from"/> up to (not including) <paramref name="to"/>.</summary>
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    public void Blank(int from, int to, TextAttributes fill)
    {
        from = Math.Clamp(from, 0, Columns);
        to = Math.Clamp(to, 0, Columns);
        if (from >= to)
        {
            return;
        }

        SplitWideAt(from);
        SplitWideAt(to);
        Cells.AsSpan(from, to - from).Fill(GridCell.Blank(fill));
    }

    /// <summary>Inserts <paramref name="count"/> blanks at <paramref name="column"/>; the cells pushed past the end are lost.</summary>
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    public void Insert(int column, int count, TextAttributes fill)
    {
        count = Math.Min(count, Columns - column);
        if (count <= 0)
        {
            return;
        }

        SplitWideAt(column);
        SplitWideAt(Columns - count);
        var cells = Cells.AsSpan(column);
        cells[..^count].CopyTo(cells[count..]);
        cells[..count].Fill(GridCell.Blank(fill));
    }

    /// <summary>Deletes <paramref name="count"/> cells at <paramref name="column"/>; blanks come in at the end.</summary>
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    public void Delete(int column, int count, TextAttributes fill)
    {
        count = Math.Min(count, Columns - column);
        if (count <= 0)
        {
            return;
        }

        SplitWideAt(column);
        SplitWideAt(column + count);
        var cells = Cells.AsSpan(column);
        cells[count..].CopyTo(cells);
        cells[^count..].Fill(GridCell.Blank(fill));
    }

    /// <summary>Makes the row <paramref name="columns"/> wide: cut at the right, or extended with blanks.</summary>
    public void Resize(int columns)
    {
        if (columns == Columns)
        {
            return;
        }

        var cells = new GridCell[columns];
        Cells.AsSpan(0, Math.Min(Columns, columns)).CopyTo(cells);
        if (columns > Columns)
        {
            cells.AsSpan(Columns).Fill(GridCell.Blank(TextAttributes.Defaults));
        }
        else if (cells[columns - 1].Width == 2)
        {
            cells[columns - 1] = GridCell.Blank(cells[columns - 1].Attributes);
        }

        Cells = cells;
    }

    // A row cleared to another width than it had: a resize left it behind.
    private void NewCells(int columns) => Cells = new GridCell[columns];

    // Columns `column - 1` and `column` must not be the halves of one wide
    // character, since something is about to change on one side only: blank both.
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void SplitWideAt(int column)
    {
        var cells = Cells.AsSpan();
        if (column > 0 && column < cells.Length && cells[column].IsRightHalf)
        {
            cells[column - 1] = GridCell.Blank(cells[column - 1].Attributes);
            cells[column] = GridCell.Blank(cells[column].Attributes);
        }
    }
}

/// <summary>A <see cref="ScreenModel"/>'s history: the most recent rows, up to a limit, oldest first.</summary>
internal sealed class LineRing(int capacity)
{
    // Grown as rows arrive, so a model that never scrolls costs nothing.
    private const int InitialLength = 64;

    private ScreenLine[] _rows = [];
    private int _start;

    public int Count { get; private set; }

    public int Capacity => capacity;

    public ScreenLine this[int index] => _rows[(_start + index) % _rows.Length];

    /// <summary>Keeps <paramref name="row"/>; returns the oldest row when it had to go to make room, for reuse.</summary>
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    public ScreenLine? Add(ScreenLine row)
    {
        if (capacity == 0)
        {
            return row;
        }

        if (Count == capacity)
        {
            var oldest = _rows[_start];
            _rows[_start] = row;
            _start = (_start + 1) % _rows.Length;
            return oldest;
        }

        if (Count == _rows.Length)
        {
            Grow();
        }

        _rows[(_start + Count) % _rows.Length] = row;
        Count++;
        return null;
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    public void Clear()
    {
        _rows.AsSpan().Clear();
        _start = 0;
        Count = 0;
    }

    private void Grow()
    {
        var rows = new ScreenLine[Math.Min(capacity, Math.Max(InitialLength, _rows.Length * 2))];
        for (var i = 0; i < Count; i++)
        {
            rows[i] = this[i];
        }

        _rows = rows;
        _start = 0;
    }
}
