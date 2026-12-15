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

/// <summary>A border between two children of a <see cref="SplitContainer"/>, as its template draws it.</summary>
/// <param name="Orientation">The container's: <see cref="SplitOrientation.Columns"/> gives a vertical line.</param>
/// <param name="Position">The line's column (or row) in the container.</param>
/// <param name="Before">The child before the line.</param>
/// <param name="After">The child after it.</param>
/// <param name="IsDragged">Whether the mouse is dragging it now.</param>
public readonly record struct SplitBorder(SplitOrientation Orientation, int Position, Element Before, Element After, bool IsDragged);

/// <summary>
/// How the borders of a <see cref="SplitContainer"/> look. The container
/// places and drags them; a host with a look of its own (tmux's green line
/// beside the active pane) derives from this and sets
/// <see cref="SplitContainer.BorderTemplate"/>.
/// </summary>
public class SplitBorderTemplate
{
    /// <summary>The look when none is set: a rule in the container's border style, or its drag style while dragged.</summary>
    public static SplitBorderTemplate Default { get; } = new();

    /// <summary>
    /// Draws <paramref name="border"/> on the container's
    /// <paramref name="canvas"/>. Lines drawn as rules join the lines of
    /// other elements in junctions.
    /// </summary>
    public virtual void Render(Canvas canvas, SplitContainer container, SplitBorder border)
    {
        ArgumentNullException.ThrowIfNull(container);
        var style = border.IsDragged ? container.DragStyle : container.BorderStyle;
        if (border.Orientation == SplitOrientation.Columns)
        {
            canvas.VerticalRule(0, border.Position, canvas.Height, style);
        }
        else
        {
            canvas.HorizontalRule(border.Position, 0, canvas.Width, style);
        }
    }
}

/// <summary>
/// Borders that light up beside one element, as tmux draws the line beside
/// the active pane: the cells of a border next to <see cref="Active"/>, its
/// corners included, are drawn in <see cref="ActiveStyle"/>; the rest, and a
/// border being dragged, as <see cref="SplitBorderTemplate.Default"/> draws
/// them. The element can be anywhere under the container, in a nested split
/// too, so one template serves every container of a tree.
/// </summary>
public class ActiveBorderTemplate : SplitBorderTemplate
{
    // Each cell of a border is a rule of its own, so that only the part beside
    // the active element changes style and all of it still joins.
    private const int OneCell = 1;

    /// <summary>The element whose borders light up; null: the element with the focus.</summary>
    public Element? Active { get; set; }

    /// <summary>The cells beside it; null: the theme's <see cref="Theme.ActiveBorder"/>.</summary>
    public Style? ActiveStyle { get; set; }

    /// <inheritdoc/>
    public override void Render(Canvas canvas, SplitContainer container, SplitBorder border)
    {
        ArgumentNullException.ThrowIfNull(container);
        var active = Active ?? container.Screen?.Focus.Focused;
        if (border.IsDragged || active is null || !active.IsDescendantOf(container))
        {
            base.Render(canvas, container, border);
            return;
        }

        var lit = ActiveStyle ?? container.Theme.ActiveBorder;
        var sideBySide = border.Orientation == SplitOrientation.Columns;
        var length = sideBySide ? canvas.Height : canvas.Width;
        for (var along = 0; along < length; along++)
        {
            var style = Lights(container, border, along, active) ? lit : container.BorderStyle;
            if (sideBySide)
            {
                canvas.VerticalRule(along, border.Position, OneCell, style);
            }
            else
            {
                canvas.HorizontalRule(border.Position, along, OneCell, style);
            }
        }
    }

    /// <summary>
    /// Whether the cell <paramref name="along"/> the border is beside
    /// <paramref name="active"/>: on the line next to one of its edges, between
    /// its corners. A host with a rule of its own (tmux lights half the line
    /// between two panes) overrides this.
    /// </summary>
    protected virtual bool Lights(SplitContainer container, SplitBorder border, int along, Element active)
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(active);
        var origin = container.ScreenBounds;
        var at = active.ScreenBounds;
        if (border.Orientation == SplitOrientation.Columns)
        {
            var (row, column) = (origin.Row + along, origin.Column + border.Position);
            return (column == at.Column - 1 || column == at.Column + at.Width) && row >= at.Row - 1 && row <= at.Row + at.Height;
        }

        var (lineRow, lineColumn) = (origin.Row + border.Position, origin.Column + along);
        return (lineRow == at.Row - 1 || lineRow == at.Row + at.Height) && lineColumn >= at.Column - 1 && lineColumn <= at.Column + at.Width;
    }
}

/// <summary>The mouse moved a border of a <see cref="SplitContainer"/>: the two children beside it have new sizes.</summary>
public sealed class SplitBorderMovedEventArgs(Element before, int beforeSize, Element after, int afterSize) : EventArgs
{
    /// <summary>The child before the border.</summary>
    public Element Before { get; } = before;

    /// <summary>Its new size (rows or columns).</summary>
    public int BeforeSize { get; } = beforeSize;

    /// <summary>The child after the border.</summary>
    public Element After { get; } = after;

    /// <summary>Its new size (rows or columns).</summary>
    public int AfterSize { get; } = afterSize;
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

    /// <summary>How the borders look.</summary>
    public SplitBorderTemplate BorderTemplate { get; set; } = SplitBorderTemplate.Default;

    /// <summary>
    /// The mouse moved a border. A host that keeps the sizes elsewhere (a
    /// server's layout) learns them here.
    /// </summary>
    public event EventHandler<SplitBorderMovedEventArgs>? BorderMoved;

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

            var dragged = i == _dragging;
            var position = _borders[i].Position;
            BorderTemplate.Render(canvas, this, new SplitBorder(Orientation, position, _borders[i].Before, _borders[i].After, dragged));
            if (Orientation == SplitOrientation.Rows && _labels.TryGetValue(_borders[i].After, out var label))
            {
                var text = "┤" + label + "├";
                var at = canvas.Width - LabelMargin - TextCells.Width(text);
                if (at > 0)
                {
                    canvas.Write(position, at, text, dragged ? DragStyle : BorderStyle);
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
        BorderMoved?.Invoke(this, new SplitBorderMovedEventArgs(before, beforeSize + delta, after, afterSize - delta));
    }
}
