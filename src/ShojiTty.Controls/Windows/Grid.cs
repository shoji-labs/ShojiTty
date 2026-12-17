using System.Globalization;
using System.Runtime.CompilerServices;
using ShojiTty.Terminal;

namespace ShojiTty.Controls;

/// <summary>How a <see cref="GridLength"/> is measured (WinUI's names).</summary>
public enum GridUnitType
{
    /// <summary>As much as the track's children want (XAML <c>Auto</c>).</summary>
    Auto,

    /// <summary>A fixed number of cells (XAML <c>22</c>; WinUI's pixels are cells here).</summary>
    Pixel,

    /// <summary>A share of what the other tracks leave, by weight (XAML <c>*</c>, <c>2*</c>).</summary>
    Star,
}

/// <summary>
/// The height of a grid's row or the width of its column, written as XAML
/// writes it: <c>Auto</c>, <c>22</c> (cells), <c>*</c> or <c>2*</c>.
/// </summary>
public readonly record struct GridLength(double Value, GridUnitType GridUnitType)
{
    /// <summary>A fixed number of cells.</summary>
    public GridLength(double cells)
        : this(cells, GridUnitType.Pixel)
    {
    }

    /// <summary>As much as the children want.</summary>
    public static GridLength Auto { get; } = new(1, GridUnitType.Auto);

    /// <summary>All that is left (<c>*</c>).</summary>
    public static GridLength Star { get; } = new(1, GridUnitType.Star);

    /// <summary>Whether it is <see cref="GridUnitType.Auto"/>.</summary>
    public bool IsAuto => GridUnitType == GridUnitType.Auto;

    /// <summary>Whether it is a fixed number of cells.</summary>
    public bool IsAbsolute => GridUnitType == GridUnitType.Pixel;

    /// <summary>Whether it is a share of the rest.</summary>
    public bool IsStar => GridUnitType == GridUnitType.Star;

    /// <summary>Reads XAML's form: <c>Auto</c>, <c>22</c>, <c>*</c>, <c>2*</c>, <c>0.5*</c> (case and spaces ignored).</summary>
    public static GridLength Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var value = text.Trim();
        if (value.Equals("Auto", StringComparison.OrdinalIgnoreCase))
        {
            return Auto;
        }

        if (value.EndsWith('*'))
        {
            var weight = value[..^1].Trim();
            return weight.Length == 0 ? Star : new GridLength(Number(weight), GridUnitType.Star);
        }

        return new GridLength(Number(value));

        double Number(string number) =>
            double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && parsed >= 0
                ? parsed
                : throw new FormatException($"'{text}' is not a grid length: Auto, a number of cells, or * with an optional weight (2*).");
    }

    /// <summary>XAML's form as a length: <c>"*"</c>, <c>"22"</c>, <c>"Auto"</c>.</summary>
    public static implicit operator GridLength(string text) => Parse(text);

    /// <summary>As XAML writes it.</summary>
    public override string ToString() => GridUnitType switch
    {
        GridUnitType.Auto => "Auto",
        GridUnitType.Star when Value == 1 => "*",
        GridUnitType.Star => Value.ToString(CultureInfo.InvariantCulture) + "*",
        _ => Value.ToString(CultureInfo.InvariantCulture),
    };
}

/// <summary>A row of a <see cref="Grid"/>.</summary>
public sealed class RowDefinition
{
    /// <summary>Its height; <c>*</c> by default, as in XAML.</summary>
    public GridLength Height { get; set; } = GridLength.Star;

    /// <summary>The fewest rows it is given.</summary>
    public int MinHeight { get; set; }
}

/// <summary>A column of a <see cref="Grid"/>.</summary>
public sealed class ColumnDefinition
{
    /// <summary>Its width; <c>*</c> by default, as in XAML.</summary>
    public GridLength Width { get; set; } = GridLength.Star;

    /// <summary>The fewest columns it is given.</summary>
    public int MinWidth { get; set; }
}

/// <summary>A grid's rows, writable as a list of XAML lengths: <c>"*,12"</c>.</summary>
public sealed class RowDefinitionCollection : List<RowDefinition>
{
    /// <summary>One row per length, comma separated: <c>"*, Auto, 12"</c>.</summary>
    public static RowDefinitionCollection Parse(string text)
    {
        var rows = new RowDefinitionCollection();
        rows.AddRange(Lengths(text).Select(length => new RowDefinition { Height = length }));
        return rows;
    }

    /// <summary>XAML's list form as rows.</summary>
    public static implicit operator RowDefinitionCollection(string text) => Parse(text);

    internal static IEnumerable<GridLength> Lengths(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(GridLength.Parse);
    }
}

/// <summary>A grid's columns, writable as a list of XAML lengths: <c>"*,22"</c>.</summary>
public sealed class ColumnDefinitionCollection : List<ColumnDefinition>
{
    /// <summary>One column per length, comma separated: <c>"*, Auto, 22"</c>.</summary>
    public static ColumnDefinitionCollection Parse(string text)
    {
        var columns = new ColumnDefinitionCollection();
        columns.AddRange(RowDefinitionCollection.Lengths(text).Select(length => new ColumnDefinition { Width = length }));
        return columns;
    }

    /// <summary>XAML's list form as columns.</summary>
    public static implicit operator ColumnDefinitionCollection(string text) => Parse(text);
}

/// <summary>
/// WinUI's <c>Grid</c> in a terminal (user, 2026-10-29: "use Grid like in
/// winui", "use Xaml rules like * char"): rows and columns sized
/// <c>Auto</c>, in cells or by <c>*</c> weights, and each child in the cell
/// <see cref="SetRow"/> and <see cref="SetColumn"/> give it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Children sharing a cell overlay</b>, as in WinUI, and the topmost
/// visible one (z-order, then document order) covers the others: they are
/// not drawn, not hit and cannot take the focus until it goes, and come
/// back laid out anew (a viewer over the Directory window and Info).
/// </para>
/// <para>
/// Where it is a terminal's, not WinUI's:
/// <list type="bullet">
/// <item>A track with no visible child takes no space, whatever its length,
/// as a hidden child of a <see cref="SplitContainer"/> gives its space away
/// (no console in view: the browser has the whole width).</item>
/// <item>Two tracks in use are divided by a one-cell border the mouse drags
/// (WinUI needs a GridSplitter). A row whose children are all windows uses
/// their title bars as that border, and spends no row on a line.</item>
/// <item>Without <see cref="ShowBorders"/>, the tracks touch: no line, nothing
/// to drag (a status line under the content, as tmux draws it).</item>
/// <item>When no track is <c>*</c>, the last one in use takes what is left,
/// so the screen has no hole.</item>
/// </list>
/// </para>
/// </remarks>
public sealed class Grid : Element
{
    private sealed class Placement
    {
        public int Row;
        public int Column;
    }

    private static readonly ConditionalWeakTable<Element, Placement> Placements = new();

    private readonly List<(bool Rows, int Position, int Before, int After, bool TitleBar)> _borders = [];
    private int[] _rowSizes = [];
    private int[] _columnSizes = [];
    private int _dragging = -1;

    /// <summary>An empty grid: one cell until rows or columns are defined.</summary>
    public Grid() => Mouse += OnMouse;

    /// <summary>The rows, top to bottom; none means one <c>*</c> row.</summary>
    public RowDefinitionCollection RowDefinitions { get; set; } = [];

    /// <summary>The columns, left to right; none means one <c>*</c> column.</summary>
    public ColumnDefinitionCollection ColumnDefinitions { get; set; } = [];

    /// <summary>
    /// Whether two tracks in use are divided by a one-cell border the mouse
    /// drags; true by default. Without, they touch and only the definitions
    /// size them.
    /// </summary>
    public bool ShowBorders { get; set; } = true;

    /// <summary>The smallest a track can be made by dragging its border.</summary>
    public int MinimumSize { get; set; } = 3;

    /// <summary>The borders.</summary>
    public Style BorderStyle { get => _borderStyle ?? Theme.Border; set => _borderStyle = value; }

    private Style? _borderStyle;

    /// <summary>A border while it is dragged.</summary>
    public Style DragStyle { get => _dragStyle ?? Theme.Drag; set => _dragStyle = value; }

    private Style? _dragStyle;

    /// <summary>The row <paramref name="element"/> goes in (XAML's <c>Grid.Row</c>); kept while it is out of the grid.</summary>
    public static void SetRow(Element element, int row) => PlacementOf(element).Row = Math.Max(0, row);

    /// <summary>The row <paramref name="element"/> goes in.</summary>
    public static int GetRow(Element element) => PlacementOf(element).Row;

    /// <summary>The column <paramref name="element"/> goes in (XAML's <c>Grid.Column</c>); kept while it is out of the grid.</summary>
    public static void SetColumn(Element element, int column) => PlacementOf(element).Column = Math.Max(0, column);

    /// <summary>The column <paramref name="element"/> goes in.</summary>
    public static int GetColumn(Element element) => PlacementOf(element).Column;

    private static Placement PlacementOf(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return Placements.GetOrCreateValue(element);
    }

    /// <summary>Adds <paramref name="child"/> in the cell at <paramref name="row"/>, <paramref name="column"/>.</summary>
    public T Add<T>(T child, int row, int column)
        where T : Element
    {
        SetRow(child, row);
        SetColumn(child, column);
        return Add(child);
    }

    /// <summary>The rows the layout gave each row, as last arranged (0 for one not in use).</summary>
    public IReadOnlyList<int> RowSizes => _rowSizes;

    /// <summary>The columns the layout gave each column, as last arranged (0 for one not in use).</summary>
    public IReadOnlyList<int> ColumnSizes => _columnSizes;

    /// <summary>Whether <paramref name="child"/> is covered by another visible child in its cell.</summary>
    public bool IsCovered(Element child) => Covers(child);

    internal override bool Covers(Element child)
    {
        if (!child.IsVisible || child.Parent != this)
        {
            return false;
        }

        var cell = CellOf(child);
        return ChildrenBottomToTop.SkipWhile(c => c != child).Skip(1).Any(c => c.IsVisible && CellOf(c) == cell);
    }

    private (int Row, int Column) CellOf(Element child) =>
        (Math.Min(GetRow(child), RowCount - 1), Math.Min(GetColumn(child), ColumnCount - 1));

    private int RowCount => Math.Max(1, RowDefinitions.Count);

    private int ColumnCount => Math.Max(1, ColumnDefinitions.Count);

    /// <inheritdoc/>
    protected override Size ArrangeOverride(Size finalSize)
    {
        _borders.Clear();
        var visible = Children.Where(c => c.IsVisible).ToList();
        var shown = visible.Where(c => !Covers(c)).ToList();
        var rows = Enumerable.Range(0, RowCount)
            .Select(i => (Length: i < RowDefinitions.Count ? RowDefinitions[i].Height : GridLength.Star, Minimum: i < RowDefinitions.Count ? RowDefinitions[i].MinHeight : 0))
            .ToArray();
        var columns = Enumerable.Range(0, ColumnCount)
            .Select(i => (Length: i < ColumnDefinitions.Count ? ColumnDefinitions[i].Width : GridLength.Star, Minimum: i < ColumnDefinitions.Count ? ColumnDefinitions[i].MinWidth : 0))
            .ToArray();

        // Columns first: an Auto row measures its children at their columns' widths.
        (_columnSizes, var columnStarts) = Tracks(false, columns, finalSize.Width, finalSize.Height, shown, null);
        (_rowSizes, var rowStarts) = Tracks(true, rows, finalSize.Height, finalSize.Width, shown, _columnSizes);

        foreach (var child in visible)
        {
            if (!shown.Contains(child))
            {
                ForgetArrangement(child); // uncovered later, it is laid out anew (its pane redraws)
                continue;
            }

            var (row, column) = CellOf(child);
            var rect = new Rect(rowStarts[row], columnStarts[column], _rowSizes[row], _columnSizes[column]);
            child.Measure(new Size(rect.Width, rect.Height));
            child.Arrange(rect);
        }

        return finalSize;
    }

    // The sizes of the rows (or columns) and where each starts, borders
    // between the tracks in use recorded for Render and dragging.
    private (int[] Sizes, int[] Starts) Tracks(bool rows, (GridLength Length, int Minimum)[] tracks, int total, int across, List<Element> shown, int[]? acrossSizes)
    {
        int Track(Element child) => rows ? CellOf(child).Row : CellOf(child).Column;
        var used = tracks.Select((_, i) => shown.Any(c => Track(c) == i)).ToArray();
        var active = Enumerable.Range(0, tracks.Length).Where(i => used[i]).ToList();
        var sizes = new int[tracks.Length];
        var starts = new int[tracks.Length];
        if (active.Count == 0)
        {
            return (sizes, starts);
        }

        // A row of windows below another: their title bars are the border.
        var titleBars = active.Skip(1).Select(i => rows && shown.Where(c => Track(c) == i).All(c => c is Window)).ToList();
        var space = ShowBorders ? Math.Max(0, total - titleBars.Count(t => !t)) : total;

        var stars = active.Where(i => tracks[i].Length.IsStar).ToList();
        foreach (var i in active.Where(i => !tracks[i].Length.IsStar))
        {
            sizes[i] = Math.Max(tracks[i].Minimum, tracks[i].Length.IsAuto ? Wanted(i) : (int)Math.Round(tracks[i].Length.Value));
        }

        // A smaller screen: the fixed tracks give way, in proportion, so the * ones keep their minimum.
        var reserve = stars.Sum(i => Math.Max(tracks[i].Minimum, MinimumSize));
        var wanted = sizes.Sum();
        if (wanted > 0 && space - wanted < reserve && stars.Count > 0)
        {
            var room = Math.Max(0, space - reserve);
            foreach (var i in active.Where(i => !tracks[i].Length.IsStar))
            {
                sizes[i] = Math.Max(1, (int)((long)sizes[i] * room / wanted));
            }
        }
        else if (wanted > space)
        {
            var scaled = 0;
            foreach (var i in active)
            {
                sizes[i] = i == active[^1] ? space - scaled : (int)((long)sizes[i] * space / wanted);
                scaled += sizes[i];
            }
        }

        var left = Math.Max(0, space - sizes.Sum());
        if (stars.Count == 0)
        {
            sizes[active[^1]] += left; // no hole at the end
        }
        else
        {
            // Each * its share by weight; rounding errors go to the last.
            var weights = stars.Sum(i => tracks[i].Length.Value);
            var given = 0;
            var weight = 0.0;
            foreach (var i in stars)
            {
                weight += tracks[i].Length.Value;
                var upTo = i == stars[^1] ? left : weights > 0 ? (int)(left * weight / weights) : left * (stars.IndexOf(i) + 1) / stars.Count;
                sizes[i] = upTo - given;
                given = upTo;
            }
        }

        var position = 0;
        for (var k = 0; k < active.Count; k++)
        {
            var i = active[k];
            sizes[i] = Math.Max(0, Math.Min(sizes[i], total - position));
            starts[i] = position;
            position += sizes[i];
            if (ShowBorders && k < active.Count - 1)
            {
                var titleBar = titleBars[k];
                _borders.Add((rows, position, i, active[k + 1], titleBar));
                if (!titleBar)
                {
                    position++;
                }
            }
        }

        return (sizes, starts);

        // An Auto track: the most its children want along the axis.
        int Wanted(int track)
        {
            var most = 0;
            foreach (var child in shown.Where(c => Track(c) == track))
            {
                var crossing = acrossSizes is null ? across : acrossSizes[CellOf(child).Column];
                child.Measure(rows ? new Size(crossing, total) : new Size(total, crossing));
                most = Math.Max(most, rows ? child.DesiredSize.Height : child.DesiredSize.Width);
            }

            return most;
        }
    }

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        for (var i = 0; i < _borders.Count; i++)
        {
            var (rows, position, _, _, titleBar) = _borders[i];
            if (titleBar)
            {
                continue; // the windows draw their title bars there
            }

            var style = i == _dragging ? DragStyle : BorderStyle;
            if (rows)
            {
                canvas.HorizontalRule(position, 0, canvas.Width, style);
            }
            else
            {
                canvas.VerticalRule(0, position, canvas.Height, style);
            }
        }
    }

    // A press on a border takes the mouse (the dispatcher captures it until
    // release); moves resize the two tracks on either side.
    private void OnMouse(object? sender, MouseEventArgs e)
    {
        var at = e.PositionIn(this);
        switch (e.Action)
        {
            case MouseAction.Press when e.Button == MouseButton.Left:
                // A title bar's lights stay buttons; the rest of it is the border.
                _dragging = _borders.FindIndex(b => (b.Rows ? at.Row : at.Column) == b.Position && !(b.TitleBar && LightAt(at)));
                e.Handled = _dragging >= 0;
                break;
            case MouseAction.Move when _dragging >= 0:
                Drag(_borders[_dragging].Rows ? at.Row : at.Column);
                e.Handled = true;
                break;
            case MouseAction.Release when _dragging >= 0:
                _dragging = -1;
                e.Handled = true;
                break;
        }
    }

    private bool LightAt(CellPosition at) =>
        Children.Any(c => c is Window window && c.IsVisible && !Covers(c) && c.Bounds.Row == at.Row
            && c.Bounds.Contains(at.Row, at.Column) && window.ButtonAt(at.Column - c.Bounds.Column) is not null);

    private void Drag(int to)
    {
        var (rows, position, before, after, titleBar) = _borders[_dragging];
        var sizes = rows ? _rowSizes : _columnSizes;
        var (beforeSize, afterSize) = (sizes[before], sizes[after]);
        // A title bar belongs to the window below: it keeps its rows, its content shrinks.
        var afterMinimum = titleBar ? MinimumSize + 1 : MinimumSize;
        var delta = Math.Clamp(to - position, MinimumSize - beforeSize, afterSize - afterMinimum);
        if (delta == 0)
        {
            return;
        }

        // A * track keeps taking the rest unless both are *: then the weights
        // become the new sizes. A fixed or Auto track becomes its new size.
        var bothStars = Length(rows, before).IsStar && Length(rows, after).IsStar;
        Resize(rows, before, beforeSize + delta, bothStars);
        Resize(rows, after, afterSize - delta, bothStars);
    }

    private GridLength Length(bool rows, int track) =>
        rows ? (track < RowDefinitions.Count ? RowDefinitions[track].Height : GridLength.Star)
             : (track < ColumnDefinitions.Count ? ColumnDefinitions[track].Width : GridLength.Star);

    private void Resize(bool rows, int track, int size, bool asWeight)
    {
        var length = Length(rows, track);
        if (length.IsStar && !asWeight)
        {
            return;
        }

        var resized = asWeight ? new GridLength(size, GridUnitType.Star) : new GridLength(size);
        if (rows)
        {
            while (RowDefinitions.Count <= track)
            {
                RowDefinitions.Add(new RowDefinition());
            }

            RowDefinitions[track].Height = resized;
        }
        else
        {
            while (ColumnDefinitions.Count <= track)
            {
                ColumnDefinitions.Add(new ColumnDefinition());
            }

            ColumnDefinitions[track].Width = resized;
        }
    }
}
