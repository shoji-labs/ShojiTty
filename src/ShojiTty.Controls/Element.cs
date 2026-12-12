using ShojiTty.Terminal;

namespace ShojiTty.Controls;

/// <summary>
/// A node of the UI element tree: a rectangle (relative to its parent) that
/// draws itself (the View in MVC) and raises routed input events that
/// controllers handle.
/// </summary>
/// <remarks>
/// Elements never interpret input themselves: they raise
/// <see cref="PreviewKeyPressed"/> / <see cref="KeyPressed"/> and
/// <see cref="PreviewMouse"/> / <see cref="Mouse"/>, and controllers subscribe.
/// The <see cref="Screen"/> at the root dispatches (hit testing for the mouse,
/// logical focus for the keyboard).
/// </remarks>
public class Element
{
    private readonly List<Element> _children = [];
    private bool _isVisible = true;

    /// <summary>A name for diagnostics and tests.</summary>
    public string? Name { get; init; }

    /// <summary>Position and size in the parent's coordinates (set by its parent's <see cref="Arrange"/>, or by the host for a top-level element).</summary>
    public Rect Bounds { get; set; }

    /// <summary>What the last <see cref="Measure"/> found the element wants, at most what was offered (WinUI's <c>DesiredSize</c>).</summary>
    public Size DesiredSize { get; private set; }

    /// <summary>
    /// Raised after <see cref="Arrange"/> gave the element another rectangle
    /// (moved or resized), or its first one after it was hidden: what draws
    /// there outside the element tree (a terminal pane's program) follows it
    /// before the frame is rendered.
    /// </summary>
    public event EventHandler? LayoutUpdated;

    /// <summary>
    /// The first layout pass (WinUI's <c>Measure</c>): how much of
    /// <paramref name="availableSize"/> the element wants, kept in
    /// <see cref="DesiredSize"/>. A container measures its children here.
    /// </summary>
    public void Measure(Size availableSize)
    {
        var available = new Size(Math.Max(0, availableSize.Width), Math.Max(0, availableSize.Height));
        var wanted = MeasureOverride(available);
        DesiredSize = new Size(Math.Clamp(wanted.Width, 0, available.Width), Math.Clamp(wanted.Height, 0, available.Height));
    }

    /// <summary>
    /// The second layout pass (WinUI's <c>Arrange</c>): the element takes
    /// <paramref name="finalRect"/> (in its parent's coordinates) and places
    /// its children. Nothing is drawn; rendering follows the layout.
    /// </summary>
    public void Arrange(Rect finalRect)
    {
        Bounds = finalRect;
        ArrangeOverride(new Size(finalRect.Width, finalRect.Height));
        // Where it is on screen, not in its parent: a window moved from below
        // to beside the others leaves its content where it was in the window.
        var onScreen = ScreenBounds;
        if (onScreen != _arrangedOnScreen)
        {
            _arrangedOnScreen = onScreen;
            LayoutUpdated?.Invoke(this, EventArgs.Empty);
        }
    }

    private Rect _arrangedOnScreen;

    // What was drawn there while it was hidden (other windows, the command
    // menu) is gone only once it is drawn again: its next Arrange raises
    // LayoutUpdated, even in the same rectangle.
    internal static void ForgetArrangement(Element element)
    {
        element._arrangedOnScreen = default;
        foreach (var child in element._children)
        {
            ForgetArrangement(child);
        }
    }

    /// <summary>How much of <paramref name="availableSize"/> the element wants; by default all of it.</summary>
    protected virtual Size MeasureOverride(Size availableSize) => availableSize;

    /// <summary>
    /// Places the children in <paramref name="finalSize"/> (their rectangles
    /// are relative to this element) and returns the size used. By default
    /// each child keeps its rectangle and is laid out within it.
    /// </summary>
    protected virtual Size ArrangeOverride(Size finalSize)
    {
        foreach (var child in _children)
        {
            child.Measure(new Size(child.Bounds.Width, child.Bounds.Height));
            child.Arrange(child.Bounds);
        }

        return finalSize;
    }

    /// <summary>Higher draws on top and is hit first; ties go to the later child.</summary>
    public int ZIndex { get; set; }

    /// <summary>Can receive logical focus (keyboard input).</summary>
    public bool IsFocusable { get; set; }

    /// <summary>
    /// A focus scope (a window): it remembers the element last focused inside
    /// it (<see cref="LastFocused"/>), and a press on any part of it that
    /// cannot take focus itself (a title bar, a frame, a panel) gives focus
    /// back to that element, else to its first focusable one, as clicking a
    /// window's title bar activates its client area in WinUI.
    /// </summary>
    public bool IsFocusScope { get; set; }

    /// <summary>For a focus scope, the element last focused inside it.</summary>
    public Element? LastFocused { get; internal set; }

    /// <summary>Hidden elements are not drawn, not hit, and cannot hold focus.</summary>
    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            Screen?.UiThread.VerifyAccess();
            if (_isVisible == value)
            {
                return;
            }

            _isVisible = value;
            if (!value)
            {
                Screen?.Focus.OnSubtreeUnavailable(this);
                ForgetArrangement(this); // shown again in the same place, it is laid out anew (a minimised window restored)
            }
        }
    }

    /// <summary>
    /// Visible, and not covered by a sibling in its parent's layout (a
    /// <see cref="Grid"/> cell shows its topmost child): what is drawn and hit.
    /// </summary>
    internal bool IsShown => _isVisible && Parent?.Covers(this) != true;

    /// <summary>Whether <paramref name="child"/> is covered by another child (none is, but in a <see cref="Grid"/>).</summary>
    internal virtual bool Covers(Element child) => false;

    /// <summary>The parent, or null for the root or a detached element.</summary>
    public Element? Parent { get; private set; }

    private Theme? _theme;

    /// <summary>The colours it draws with: its own, else its parent's, else <see cref="Theme.Ansi"/>.</summary>
    public Theme Theme
    {
        get => _theme ?? Parent?.Theme ?? Theme.Ansi;
        set => _theme = value;
    }

    /// <summary>Whether a theme was given to this element itself (not inherited).</summary>
    public bool HasOwnTheme => _theme is not null;

    /// <summary>Children in document order.</summary>
    public IReadOnlyList<Element> Children => _children;

    /// <summary>The screen this element is attached to, if any.</summary>
    public Screen? Screen => this as Screen ?? Parent?.Screen;

    /// <summary>
    /// The commands this element runs (<see cref="RoutedCommand"/>): a key the
    /// focused element or one of its ancestors did not handle runs the first
    /// binding, nearest the focus, whose command takes it and can run.
    /// </summary>
    public IList<CommandBinding> CommandBindings { get; } = new List<CommandBinding>();

    /// <summary>
    /// The bindings within reach from this element: its own, then each
    /// ancestor's, nearest first, one per command (the nearest), those that
    /// can run now. The command menu and F1's list are made from them.
    /// </summary>
    public IReadOnlyList<CommandBinding> ReachableCommands()
    {
        var reachable = new List<CommandBinding>();
        var seen = new HashSet<RoutedCommand>();
        for (var element = this; element is not null; element = element.Parent)
        {
            foreach (var binding in element.CommandBindings)
            {
                if (seen.Add(binding.Command) && binding.CanExecute())
                {
                    reachable.Add(binding);
                }
            }
        }

        return reachable;
    }

    /// <summary>Whether this element has logical focus.</summary>
    public bool IsFocused => Screen?.Focus.Focused == this;

    /// <summary>Whether this element or a descendant has logical focus.</summary>
    public bool IsFocusWithin => Screen?.Focus.Focused is { } f && (f == this || f.IsDescendantOf(this));

    /// <summary>Raised before <see cref="KeyPressed"/>, from the root down to the focused element.</summary>
    public event EventHandler<KeyEventArgs>? PreviewKeyPressed;

    /// <summary>Raised from the focused element up to the root until handled.</summary>
    public event EventHandler<KeyEventArgs>? KeyPressed;

    /// <summary>Raised before <see cref="Mouse"/>, from the root down to the hit element.</summary>
    public event EventHandler<MouseEventArgs>? PreviewMouse;

    /// <summary>Raw press, release and move: from the hit (or capturing) element up to the root until handled.</summary>
    public event EventHandler<MouseEventArgs>? Mouse;

    /// <summary>Raised before <see cref="Click"/>, from the root down to the clicked element.</summary>
    public event EventHandler<ClickEventArgs>? PreviewClick;

    /// <summary>A click (any button; <see cref="ClickEventArgs.ClickCount"/> 2 is a double-click), bubbling up.</summary>
    public event EventHandler<ClickEventArgs>? Click;

    /// <summary>Raised before <see cref="Wheel"/>, from the root down to the element under the pointer.</summary>
    public event EventHandler<WheelEventArgs>? PreviewWheel;

    /// <summary>The wheel turned over this element (or a descendant), bubbling up until handled.</summary>
    public event EventHandler<WheelEventArgs>? Wheel;

    /// <summary>Raised before <see cref="Navigate"/>, from the root down to the focused element.</summary>
    public event EventHandler<NavigateEventArgs>? PreviewNavigate;

    /// <summary>
    /// A navigation intent (an unhandled arrow, Tab, Enter or Esc (Back) key, or a
    /// gamepad), bubbling up from the focused element. A list handles Up/Down
    /// to move its cursor; if nobody handles it, focus moves (Up/Down/Left/
    /// Right geometrically, Next/Previous in focus order).
    /// </summary>
    public event EventHandler<NavigateEventArgs>? Navigate;

    /// <summary>Explicit directional neighbours, overriding the automatic choice.</summary>
    public DirectionalTargets Navigation { get; } = new();

    /// <summary>This element received logical focus.</summary>
    public event EventHandler? GotFocus;

    /// <summary>This element lost logical focus.</summary>
    public event EventHandler? LostFocus;

    /// <summary>Adds a child at the end of the document order.</summary>
    public T Add<T>(T child) where T : Element => Insert(_children.Count, child);

    /// <summary>Adds a child at <paramref name="index"/> in the document order.</summary>
    public T Insert<T>(int index, T child) where T : Element
    {
        ArgumentNullException.ThrowIfNull(child);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        Screen?.UiThread.VerifyAccess();
        if (child.Parent is not null)
        {
            throw new InvalidOperationException($"'{child}' already has a parent.");
        }

        if (child is Screen)
        {
            throw new InvalidOperationException("A Screen is always the root.");
        }

        _children.Insert(Math.Min(index, _children.Count), child);
        child.Parent = this;
        return child;
    }

    /// <summary>Removes a child; focus moves on if it was inside it.</summary>
    public void Remove(Element child)
    {
        ArgumentNullException.ThrowIfNull(child);
        Screen?.UiThread.VerifyAccess();
        if (!_children.Contains(child))
        {
            return;
        }

        var screen = Screen;
        screen?.Focus.OnSubtreeUnavailable(child);
        screen?.Dispatcher.OnSubtreeUnavailable(child);
        _children.Remove(child);
        child.Parent = null;
    }

    /// <summary>Whether this element is inside <paramref name="ancestor"/>.</summary>
    public bool IsDescendantOf(Element ancestor)
    {
        for (var e = Parent; e is not null; e = e.Parent)
        {
            if (e == ancestor)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Visible here and in every ancestor, and none of them covered (<see cref="Grid"/>).</summary>
    public bool IsEffectivelyVisible
    {
        get
        {
            for (Element? e = this; e is not null; e = e.Parent)
            {
                if (!e.IsShown)
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>This element's rectangle in screen coordinates, before clipping.</summary>
    public Rect ScreenBounds
    {
        get
        {
            var (row, col) = (Bounds.Row, Bounds.Column);
            for (var e = Parent; e is not null; e = e.Parent)
            {
                row += e.Bounds.Row;
                col += e.Bounds.Column;
            }

            return new Rect(row, col, Bounds.Height, Bounds.Width);
        }
    }

    /// <summary>The visible part of this element on screen: its rectangle clipped by every ancestor.</summary>
    public Rect VisibleBounds
    {
        get
        {
            var visible = ScreenBounds;
            for (var e = Parent; e is not null; e = e.Parent)
            {
                visible = visible.Intersect(e.ScreenBounds);
            }

            return visible;
        }
    }

    /// <summary>Children in drawing order: z-order ascending, then document order.</summary>
    internal IEnumerable<Element> ChildrenBottomToTop =>
        _children.Select((c, i) => (c, i)).OrderBy(x => x.c.ZIndex).ThenBy(x => x.i).Select(x => x.c);

    /// <summary>
    /// The View: draws this element into <paramref name="canvas"/>, which is
    /// already clipped and translated to its bounds. Children draw after it.
    /// </summary>
    public virtual void Render(Canvas canvas)
    {
    }

    /// <inheritdoc/>
    public override string ToString() => Name ?? GetType().Name;

    internal void RaisePreviewKey(KeyEventArgs e) => PreviewKeyPressed?.Invoke(this, e);

    internal void RaiseKey(KeyEventArgs e) => KeyPressed?.Invoke(this, e);

    internal void RaisePreviewMouse(MouseEventArgs e) => PreviewMouse?.Invoke(this, e);

    internal void RaiseMouse(MouseEventArgs e) => Mouse?.Invoke(this, e);

    internal void RaisePreviewClick(ClickEventArgs e) => PreviewClick?.Invoke(this, e);

    internal void RaiseClick(ClickEventArgs e) => Click?.Invoke(this, e);

    internal void RaisePreviewWheel(WheelEventArgs e) => PreviewWheel?.Invoke(this, e);

    internal void RaiseWheel(WheelEventArgs e) => Wheel?.Invoke(this, e);

    internal void RaisePreviewNavigate(NavigateEventArgs e) => PreviewNavigate?.Invoke(this, e);

    internal void RaiseNavigate(NavigateEventArgs e) => Navigate?.Invoke(this, e);

    internal void RaiseGotFocus() => GotFocus?.Invoke(this, EventArgs.Empty);

    internal void RaiseLostFocus() => LostFocus?.Invoke(this, EventArgs.Empty);
}

/// <summary>An event routed through the element tree: a preview pass root → target, then a bubble pass back up.</summary>
public abstract class RoutedEventArgs(Element target) : EventArgs
{
    /// <summary>The element the event is routed to.</summary>
    public Element Target { get; } = target;

    /// <summary>Set by a handler to stop the routing.</summary>
    public bool Handled { get; set; }
}

/// <summary>A routed key event.</summary>
public sealed class KeyEventArgs(KeyInput key, Element target) : RoutedEventArgs(target)
{
    /// <summary>The key.</summary>
    public KeyInput Key { get; } = key;
}

/// <summary>A routed event that happened at a screen cell.</summary>
public abstract class PointerEventArgs(int row, int column, KeyModifiers modifiers, Element target) : RoutedEventArgs(target)
{
    /// <summary>The pointer's row, in screen coordinates.</summary>
    public int Row { get; } = row;

    /// <summary>The pointer's column, in screen coordinates.</summary>
    public int Column { get; } = column;

    /// <summary>Modifier keys held.</summary>
    public KeyModifiers Modifiers { get; } = modifiers;

    /// <summary>The pointer position relative to <paramref name="element"/> (e.g. the sender).</summary>
    public CellPosition PositionIn(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var origin = element.ScreenBounds;
        return new CellPosition(Row - origin.Row, Column - origin.Column);
    }
}

/// <summary>A raw button press, release or pointer move.</summary>
public sealed class MouseEventArgs(MouseInput mouse, Element target)
    : PointerEventArgs(mouse.Row, mouse.Column, mouse.Modifiers, target)
{
    /// <summary>The event as the terminal reported it.</summary>
    public MouseInput Input { get; } = mouse;

    /// <summary>Press, release or move.</summary>
    public MouseAction Action => Input.Action;

    /// <summary>The button; <see cref="MouseButton.None"/> for motion without a button.</summary>
    public MouseButton Button => Input.Button;
}

/// <summary>
/// A click: a press and a release of the same button on the same element.
/// Each click of a double-click raises its own event (count 1, then 2).
/// </summary>
public sealed class ClickEventArgs(MouseButton button, int clickCount, int row, int column, KeyModifiers modifiers, Element target)
    : PointerEventArgs(row, column, modifiers, target)
{
    /// <summary>Left, middle or right.</summary>
    public MouseButton Button { get; } = button;

    /// <summary>1 for a single click, 2 for a double-click, 3 for a triple-click...</summary>
    public int ClickCount { get; } = clickCount;

    /// <summary>The second click of a double-click.</summary>
    public bool IsDoubleClick => ClickCount == 2;
}

/// <summary>A wheel notch, routed to the element under the pointer.</summary>
public sealed class WheelEventArgs(int delta, int row, int column, KeyModifiers modifiers, Element target)
    : PointerEventArgs(row, column, modifiers, target)
{
    /// <summary>Notches turned: positive away from the user (scroll up), negative towards (scroll down).</summary>
    public int Delta { get; } = delta;
}