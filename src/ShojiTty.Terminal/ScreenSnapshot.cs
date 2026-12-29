using System.Text;
using Roslyn.Utilities;

namespace ShojiTty.Terminal;

/// <summary>
/// A <see cref="ScreenModel"/>'s screen at one moment: its cells, cursor and
/// modes, filled by <see cref="ScreenModel.CopyTo"/>. It does not change when
/// the model does, and may be read on another thread. Filling the same
/// snapshot again allocates nothing while the screen keeps its size.
/// </summary>
public sealed class ScreenSnapshot
{
    // The text of the cells that hold more than one character, by their code.
    private readonly Dictionary<int, string> _clusters = [];
    private GridCell[] _cells = [];
    private GraphemeTable? _graphemes; // whose codes the cells hold; only compared, never read

    /// <summary>The screen's height; 0 before it is filled.</summary>
    public int Rows { get; private set; }

    /// <summary>The screen's width; 0 before it is filled.</summary>
    public int Columns { get; private set; }

    internal TerminalModes Modes { get; private set; }

    internal ReadOnlySpan<GridCell> Cells
    {
        [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
        get => _cells;
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    internal void Fill(ReadOnlySpan<ScreenLine> lines, int columns, GraphemeTable graphemes, in TerminalModes modes)
    {
        (Rows, Columns, _graphemes, Modes) = (lines.Length, columns, graphemes, modes);
        if (_cells.Length != Rows * columns)
        {
            Resize();
        }

        for (var row = 0; row < lines.Length; row++)
        {
            lines[row].Cells.AsSpan().CopyTo(_cells.AsSpan(row * columns));
        }

        _clusters.Clear();
        foreach (ref readonly var cell in _cells.AsSpan())
        {
            if (cell.Code < 0)
            {
                _clusters.TryAdd(cell.Code, graphemes.Text(cell));
            }
        }
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    internal ReadOnlySpan<GridCell> Row(int row) => _cells.AsSpan(row * Columns, Columns);

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    internal void AppendText(StringBuilder text, GridCell cell)
    {
        if (cell.Code < 0)
        {
            text.Append(_clusters[cell.Code]);
        }
        else if (!cell.IsRightHalf)
        {
            cell.AppendCharacter(text);
        }
    }

    /// <summary>Whether only the difference from <paramref name="older"/> can be drawn: the same program's screen, main or alternate, at the same size.</summary>
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    internal bool IsComparable(ScreenSnapshot older) =>
        ReferenceEquals(older._graphemes, _graphemes)
        && older.Rows == Rows
        && older.Columns == Columns
        && older.Modes.AlternateScreen == Modes.AlternateScreen;

    private void Resize() => _cells = new GridCell[Rows * Columns];
}

/// <summary>What a program has set up on its terminal, besides the cells.</summary>
internal readonly record struct TerminalModes
{
    public bool AlternateScreen { get; init; }

    public PrintingModes Printing { get; init; }

    public TextAttributes Attributes { get; init; }

    public int CursorRow { get; init; }

    public int CursorColumn { get; init; }

    public bool CursorVisible { get; init; }

    public int CursorShape { get; init; }

    public bool ApplicationCursorKeys { get; init; }

    public bool ApplicationKeypad { get; init; }

    public bool BracketedPaste { get; init; }

    public bool WantsFocus { get; init; }

    public MouseTracking? Mouse { get; init; }

    public bool SgrMouse { get; init; }
}
