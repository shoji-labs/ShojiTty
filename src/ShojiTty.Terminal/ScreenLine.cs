using System.Text;

namespace ShojiTty.Terminal;

/// <summary>One cell of a <see cref="ScreenModel"/>'s grid.</summary>
internal struct GridCell
{
    private static readonly string[] AsciiText = CreateAsciiText();

    /// <summary>The grapheme shown (a character plus any combining marks); " " when blank, "" for the right half of a wide character.</summary>
    public string Text;

    public TextAttributes Attributes;

    /// <summary>Cells the character takes: 1, 2 for the left half of a wide character, 0 for its right half.</summary>
    public byte Width;

    public readonly bool IsRightHalf => Width == 0;

    /// <summary>Blank and with no attributes: what a line holds past its end.</summary>
    public readonly bool IsDefaultBlank => Width == 1 && Text is " " && Attributes == TextAttributes.Defaults;

    public static GridCell Blank(TextAttributes attributes) => new() { Text = " ", Attributes = attributes, Width = 1 };

    public static GridCell Of(Rune character, int width, TextAttributes attributes) => new()
    {
        Text = character.IsAscii ? AsciiText[character.Value] : character.ToString(),
        Attributes = attributes,
        Width = (byte)width,
    };

    public static GridCell Ascii(byte character, TextAttributes attributes) => new() { Text = AsciiText[character], Attributes = attributes, Width = 1 };

    public static GridCell RightHalf(TextAttributes attributes) => new() { Text = string.Empty, Attributes = attributes, Width = 0 };

    // Printing ASCII allocates nothing.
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
        Array.Fill(Cells, GridCell.Blank(fill));
    }

    public GridCell[] Cells { get; private set; }

    /// <summary>Makes the row blank and <paramref name="columns"/> wide, reusing its cells when it can.</summary>
    public void Clear(int columns, TextAttributes fill)
    {
        if (Cells.Length != columns)
        {
            Cells = new GridCell[columns];
        }

        Array.Fill(Cells, GridCell.Blank(fill));
        Wrapped = false;
    }

    /// <summary>The text goes on in the next row: it was wrapped there, not ended with a line feed.</summary>
    public bool Wrapped { get; set; }

    public int Columns => Cells.Length;

    /// <summary>Cells up to the last one that is not a default blank.</summary>
    public int Length
    {
        get
        {
            var length = Cells.Length;
            while (length > 0 && Cells[length - 1].IsDefaultBlank)
            {
                length--;
            }

            return length;
        }
    }

    /// <summary>Nothing in it, and it does not go on in the next row.</summary>
    public bool IsBlank => !Wrapped && Length == 0;

    /// <summary>The row's text, without the spaces at its end.</summary>
    public string Text()
    {
        var text = new StringBuilder(Cells.Length);
        foreach (var cell in Cells)
        {
            if (!cell.IsRightHalf)
            {
                text.Append(cell.Text);
            }
        }

        return text.ToString().TrimEnd(' ');
    }

    /// <summary>Puts <paramref name="cell"/> at <paramref name="column"/>, and its right half after it when it is wide.</summary>
    public void Write(int column, GridCell cell)
    {
        SplitWideAt(column);
        SplitWideAt(column + cell.Width);
        Cells[column] = cell;
        if (cell.Width == 2)
        {
            Cells[column + 1] = GridCell.RightHalf(cell.Attributes);
        }
    }

    /// <summary>Blanks columns <paramref name="from"/> up to (not including) <paramref name="to"/>.</summary>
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
        Array.Fill(Cells, GridCell.Blank(fill), from, to - from);
    }

    /// <summary>Inserts <paramref name="count"/> blanks at <paramref name="column"/>; the cells pushed past the end are lost.</summary>
    public void Insert(int column, int count, TextAttributes fill)
    {
        count = Math.Min(count, Columns - column);
        if (count <= 0)
        {
            return;
        }

        SplitWideAt(column);
        SplitWideAt(Columns - count);
        Array.Copy(Cells, column, Cells, column + count, Columns - column - count);
        Array.Fill(Cells, GridCell.Blank(fill), column, count);
    }

    /// <summary>Deletes <paramref name="count"/> cells at <paramref name="column"/>; blanks come in at the end.</summary>
    public void Delete(int column, int count, TextAttributes fill)
    {
        count = Math.Min(count, Columns - column);
        if (count <= 0)
        {
            return;
        }

        SplitWideAt(column);
        SplitWideAt(column + count);
        Array.Copy(Cells, column + count, Cells, column, Columns - column - count);
        Array.Fill(Cells, GridCell.Blank(fill), Columns - count, count);
    }

    /// <summary>Makes the row <paramref name="columns"/> wide: cut at the right, or extended with blanks.</summary>
    public void Resize(int columns)
    {
        if (columns == Columns)
        {
            return;
        }

        var cells = new GridCell[columns];
        Array.Copy(Cells, cells, Math.Min(Columns, columns));
        if (columns > Columns)
        {
            Array.Fill(cells, GridCell.Blank(TextAttributes.Defaults), Columns, columns - Columns);
        }
        else if (cells[columns - 1].Width == 2)
        {
            cells[columns - 1] = GridCell.Blank(cells[columns - 1].Attributes);
        }

        Cells = cells;
    }

    // Columns `column - 1` and `column` must not be the halves of one wide
    // character, since something is about to change on one side only: blank both.
    private void SplitWideAt(int column)
    {
        if (column > 0 && column < Columns && Cells[column].IsRightHalf)
        {
            Cells[column - 1] = GridCell.Blank(Cells[column - 1].Attributes);
            Cells[column] = GridCell.Blank(Cells[column].Attributes);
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

    public void Clear()
    {
        Array.Clear(_rows);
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
