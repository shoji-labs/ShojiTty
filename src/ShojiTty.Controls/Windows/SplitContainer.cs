using ShojiTty.Terminal;

namespace ShojiTty.Controls;

/// <summary>How a <see cref="SplitContainer"/> places its children.</summary>
public enum SplitOrientation
{
    /// <summary>Side by side, with vertical borders between them.</summary>
    Columns,

    /// <summary>One above the other, with horizontal borders between them.</summary>
    Rows,
}

/// <summary>
/// Tiles its children (windows, or other split containers) side by side or
/// one above the other, with a one-cell border between neighbours that the
/// mouse can drag (CLAUDE.md, "Windows and the taskbar": windows cannot be
/// moved, only the borders between them resized). Hidden children (a
/// minimised window) give their space to the others.
/// </summary>
/// <remarks>
/// Stacked as rows, a <see cref="Window"/> needs no border above it: its
/// title bar is the border, and dragging it (anywhere but on its lights)
/// resizes the two neighbours. No row is spent on a line.
/// </remarks>
public sealed class SplitContainer : Element
{
    private readonly Dictionary<Element, int> _sizes = [];
    private readonly List<(int Position, Element Before, Element After, bool TitleBar)> _borders = [];
    private int _dragging = -1;

    /// <summary>A container tiling its children as <paramref name="orientation"/> says.</summary>
    public SplitContainer(SplitOrientation orientation)
    {
        Orientation = orientation;
        Mouse += OnMouse;
    }

    /// <summary>Columns or rows.</summary>
    public SplitOrientation Orientation { get; }

    /// <summary>The smallest a child can be made by dragging (rows or columns).</summary>
    public int MinimumSize { get; set; } = 3;

    /// <summary>The borders.</summary>
    public Style BorderStyle { get => _borderStyle ?? Theme.Border; set => _borderStyle = value; }

    private Style? _borderStyle;

    /// <summary>A border while it is dragged.</summary>
    public Style DragStyle { get => _dragStyle ?? Theme.Drag; set => _dragStyle = value; }

    private Style? _dragStyle;

    private readonly Dictionary<Element, string> _labels = [];

    /// <summary>
    /// A label on the border before <paramref name="child"/>, at its far end,
    /// joined into the line as ZTW joins its sort label (<c>──┤n├─</c>); null
    /// or empty takes it away. Rows only (a horizontal border).
    /// </summary>
    public void SetBorderLabel(Element child, string? label)
    {
        ArgumentNullException.ThrowIfNull(child);
        if (string.IsNullOrEmpty(label))
        {
            _labels.Remove(child);
        }
        else
        {
            _labels[child] = label;
        }
    }

    // The cells between a label's end and the border's end (ZTW: one rule cell after ├).
    private const int LabelMargin = 1;

    /// <summary>
    /// Adds a child with a preferred size (rows or columns); 0 means "what is
    /// left". When the space differs, the sized children keep their sizes and
    /// the unsized ones share the rest.
    /// </summary>
    public T Add<T>(T child, int size)
        where T : Element
    {
        Add(child);
        _sizes[child] = Math.Max(0, size);
        return child;
    }

    /// <summary>Adds a child at <paramref name="index"/> with a preferred size (see <see cref="Add{T}(T, int)"/>).</summary>
    public T Insert<T>(int index, T child, int size)
        where T : Element
    {
        Insert(index, child);
        _sizes[child] = Math.Max(0, size);
        return child;
    }

    /// <summary>The preferred size of <paramref name="child"/> (0: what is left).</summary>
    public int PreferredSize(Element child) => _sizes.GetValueOrDefault(child);

    /// <summary>The size the layout gives <paramref name="child"/> (rows or columns), as last arranged.</summary>
    public int SizeOf(Element child) =>
        Orientation == SplitOrientation.Columns ? child.Bounds.Width : child.Bounds.Height;

    /// <summary>Sets a child's preferred size (rows or columns); 0 means "what is left".</summary>
    public void Resize(Element child, int size)
    {
        ArgumentNullException.ThrowIfNull(child);
        _sizes[child] = Math.Max(0, size);
    }

    /// <inheritdoc/>
    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (child, rect) in Place(finalSize.Height, finalSize.Width))
        {
            child.Measure(new Size(rect.Width, rect.Height));
            child.Arrange(rect);
        }

        return finalSize;
    }

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        for (var i = 0; i < _borders.Count; i++)
        {
            if (_borders[i].TitleBar)
            {
                continue; // the window draws its title bar there
            }

            var style = i == _dragging ? DragStyle : BorderStyle;
            var position = _borders[i].Position;
            if (Orientation == SplitOrientation.Columns)
            {
                canvas.VerticalRule(0, position, canvas.Height, style);
            }
            else
            {
                canvas.HorizontalRule(position, 0, canvas.Width, style);
                if (_labels.TryGetValue(_borders[i].After, out var label))
                {
                    var text = "┤" + label + "├";
                    var at = canvas.Width - LabelMargin - TextCells.Width(text);
                    if (at > 0)
                    {
                        canvas.Write(position, at, text, style);
                    }
                }
            }
        }
    }

    // Where each visible child goes along the axis, a border between each two
    // (kept for Render and for dragging).
    private List<(Element Child, Rect Rect)> Place(int height, int width)
    {
        var visible = Children.Where(c => c.IsVisible).ToList();
        var placed = new List<(Element, Rect)>();
        _borders.Clear();
        if (visible.Count == 0)
        {
            return placed;
        }

        var total = Orientation == SplitOrientation.Columns ? width : height;
        var titleBars = Enumerable.Range(1, visible.Count - 1).Select(i => IsTitleBar(visible[i])).ToArray();
        var space = Math.Max(0, total - titleBars.Count(t => !t));
        var fixedSizes = visible.Select(c => _sizes.GetValueOrDefault(c)).ToArray();
        var flexible = fixedSizes.Count(s => s == 0);
        var wanted = fixedSizes.Sum();
        var sizes = new int[visible.Count];
        if (flexible == 0)
        {
            // All sized: scale them to the space, the last one taking the remainder.
            var scaled = 0;
            for (var i = 0; i < sizes.Length; i++)
            {
                sizes[i] = i == sizes.Length - 1 ? space - scaled : Math.Max(1, (int)((long)fixedSizes[i] * space / Math.Max(1, wanted)));
                scaled += sizes[i];
            }
        }
        else
        {
            // A smaller window: the sized children give way, in proportion, so
            // the others keep their minimum (their sizes come back when it grows).
            var reserve = MinimumSize * flexible;
            if (wanted > 0 && space - wanted < reserve)
            {
                var room = Math.Max(0, space - reserve);
                fixedSizes = fixedSizes.Select(s => s == 0 ? 0 : Math.Max(1, (int)((long)s * room / wanted))).ToArray();
                wanted = fixedSizes.Sum();
            }

            var left = Math.Max(0, space - wanted);
            var share = left / flexible;
            var extra = left - (share * flexible);
            for (var i = 0; i < sizes.Length; i++)
            {
                sizes[i] = fixedSizes[i] > 0 ? Math.Min(fixedSizes[i], space) : share + (extra-- > 0 ? 1 : 0);
            }
        }

        var position = 0;
        for (var i = 0; i < visible.Count; i++)
        {
            var size = Math.Max(0, Math.Min(sizes[i], total - position));
            placed.Add((visible[i], Orientation == SplitOrientation.Columns
                ? new Rect(0, position, height, size)
                : new Rect(position, 0, size, width)));
            position += size;
            if (i < visible.Count - 1)
            {
                var titleBar = titleBars[i];
                _borders.Add((position, visible[i], visible[i + 1], titleBar));
                if (!titleBar)
                {
                    position++;
                }
            }
        }

        return placed;
    }

    // A press on a border takes the mouse (the dispatcher captures it until
    // release); moves resize the two windows on either side.
    private void OnMouse(object? sender, MouseEventArgs e)
    {
        var at = e.PositionIn(this);
        var along = Orientation == SplitOrientation.Columns ? at.Column : at.Row;
        switch (e.Action)
        {
            case MouseAction.Press when e.Button == MouseButton.Left:
                // A title bar's lights stay buttons; the rest of it is the border.
                _dragging = _borders.FindIndex(b => b.Position == along && !(b.TitleBar && b.After is Window window && window.ButtonAt(at.Column - b.After.Bounds.Column) is not null));
                e.Handled = _dragging >= 0;
                break;
            case MouseAction.Move when _dragging >= 0:
                Drag(along);
                e.Handled = true;
                break;
            case MouseAction.Release when _dragging >= 0:
                _dragging = -1;
                e.Handled = true;
                break;
        }
    }

    // A window stacked below another uses its title bar as the border.
    private bool IsTitleBar(Element after) => Orientation == SplitOrientation.Rows && after is Window;

    private void Drag(int to)
    {
        var (position, before, after, titleBar) = _borders[_dragging];
        var beforeSize = SizeOf(before);
        var afterSize = SizeOf(after);
        // A title bar belongs to the window below: it keeps its rows, its content shrinks.
        var afterMinimum = titleBar ? MinimumSize + 1 : MinimumSize;
        var delta = Math.Clamp(to - position, MinimumSize - beforeSize, afterSize - afterMinimum);
        if (delta == 0)
        {
            return;
        }

        // Both neighbours become explicitly sized, so the drag holds when the
        // container is laid out again; the other windows keep theirs (when
        // every window is sized, the layout scales them to the space).
        _sizes[before] = beforeSize + delta;
        _sizes[after] = afterSize - delta;
    }
}
