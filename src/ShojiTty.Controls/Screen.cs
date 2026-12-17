using ShojiTty.Terminal;

namespace ShojiTty.Controls;

/// <summary>
/// The root of the element tree: owns logical focus and the input dispatcher,
/// and draws the whole tree into a <see cref="Surface"/>.
/// </summary>
public sealed class Screen : Element
{
    /// <summary>
    /// Creates a screen of the given size, owned by <paramref name="uiThread"/>.
    /// <paramref name="time"/> times double-clicks (tests pass a fake clock).
    /// </summary>
    public Screen(int height, int width, UiThread uiThread, TimeProvider? time = null)
    {
        UiThread = uiThread ?? throw new ArgumentNullException(nameof(uiThread));
        Bounds = new Rect(0, 0, height, width);
        Name = "Screen";
        Focus = new LogicalFocus(this);
        Dispatcher = new InputDispatcher(this, time ?? TimeProvider.System);
    }

    /// <summary>The thread that owns this element tree.</summary>
    public UiThread UiThread { get; }

    private Element? _content;

    /// <summary>
    /// The element that fills the screen (WinUI's <c>Window.Content</c>),
    /// under every other child: each layout gives it the screen's whole
    /// rectangle, so a host sets it once and never sizes it again on a resize.
    /// </summary>
    public Element? Content
    {
        get => _content;
        set
        {
            if (ReferenceEquals(value, _content))
            {
                return;
            }

            if (_content is { } previous && previous.Parent == this)
            {
                Remove(previous);
            }

            _content = value;
            if (value is not null)
            {
                Insert(0, value);
            }
        }
    }

    /// <inheritdoc/>
    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_content is { } content && content.Parent == this)
        {
            content.Bounds = new Rect(0, 0, finalSize.Height, finalSize.Width);
        }

        return base.ArrangeOverride(finalSize);
    }

    /// <summary>Logical focus: where keys go.</summary>
    public LogicalFocus Focus { get; }

    /// <summary>Routes key and mouse events to elements.</summary>
    public InputDispatcher Dispatcher { get; }

    /// <summary>Dispatches one input event; returns whether an element handled it.</summary>
    public bool Dispatch(InputEvent input)
    {
        UiThread.VerifyAccess();
        return Dispatcher.Dispatch(input);
    }

    /// <summary>The deepest visible element at a screen cell (topmost first), or null outside the screen.</summary>
    public Element? HitTest(int row, int column) => Dispatcher.HitTest(row, column);

    /// <summary>
    /// The text chosen with the mouse, shown inverted, or null: a left drag no
    /// element took chooses lines, with Ctrl or Alt held at the press a
    /// rectangle (as Windows Terminal does). It stays shown until the next
    /// press, key or wheel.
    /// </summary>
    public TextSelection? Selection { get; private set; }

    /// <summary>
    /// A selection was made: its text, as the last frame drew it, for the host
    /// to put on the clipboard (Controls never writes to the terminal).
    /// </summary>
    public event EventHandler<SelectionCopiedEventArgs>? SelectionCopied;

    // What the last frame drew: the selection's text is read from it.
    private Surface? _drawn;

    internal void Select(TextSelection? selection) => Selection = selection;

    internal void CopySelection()
    {
        if (Selection is { } selection && _drawn is { } drawn
            && drawn.TextOf(selection, Environment.NewLine) is var text && !string.IsNullOrWhiteSpace(text))
        {
            SelectionCopied?.Invoke(this, new SelectionCopiedEventArgs(text));
        }
    }

    /// <summary>
    /// Lays the tree out (WinUI's <c>UpdateLayout</c>): every element
    /// measured, then arranged, from the root down; nothing is drawn. What
    /// follows an element's rectangle (<see cref="Element.LayoutUpdated"/>)
    /// moves here, before the frame. <see cref="Render"/> calls it first.
    /// </summary>
    public void UpdateLayout()
    {
        UiThread.VerifyAccess();
        Measure(new Size(Bounds.Width, Bounds.Height));
        Arrange(Bounds);
    }

    /// <summary>Lays the tree out (<see cref="UpdateLayout"/>), then draws every visible element, bottom to top, each clipped to its visible bounds.</summary>
    public void Render(Surface surface)
    {
        ArgumentNullException.ThrowIfNull(surface);
        UiThread.VerifyAccess();
        UpdateLayout();
        if (HasOwnTheme)
        {
            surface.Canvas.Clear(Theme.Background); // what no element covers takes the theme's background
        }

        Draw(this, surface.Canvas);
        surface.JoinRules(); // borders drawn by different elements meet in junctions
        _drawn = surface;
        if (Selection is { } selection)
        {
            surface.Highlight(selection);
        }
    }

    private static void Draw(Element element, Canvas parent)
    {
        if (!element.IsShown)
        {
            return;
        }

        var canvas = element is Screen ? parent : parent.Sub(element.Bounds);
        element.Render(canvas);
        foreach (var child in element.ChildrenBottomToTop)
        {
            Draw(child, canvas);
        }
    }
}

/// <summary>Logical focus: exactly one focused element at a time (or none).</summary>
public sealed class LogicalFocus
{
    private readonly Screen _screen;

    internal LogicalFocus(Screen screen) => _screen = screen;

    /// <summary>The focused element, or null.</summary>
    public Element? Focused { get; private set; }

    /// <summary>Raised after focus moved (old, new).</summary>
    public event EventHandler<FocusChangedEventArgs>? FocusChanged;

    /// <summary>
    /// Focuses <paramref name="element"/>, which must be on this screen,
    /// focusable and visible. Returns false (focus unchanged) otherwise.
    /// </summary>
    public bool Focus(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        _screen.UiThread.VerifyAccess();
        if (!CanFocus(element))
        {
            return false;
        }

        Move(element);
        return true;
    }

    /// <summary>
    /// Focuses inside <paramref name="scope"/>: the element last focused
    /// there if it still can be, else its first focusable element (document
    /// order). Returns false when nothing in it can take focus.
    /// </summary>
    public bool FocusWithin(Element scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        _screen.UiThread.VerifyAccess();
        if (scope.LastFocused is { } last && last.IsDescendantOf(scope) && Focus(last))
        {
            return true;
        }

        var first = DocumentOrder(scope).FirstOrDefault(CanFocus);
        return first is not null && Focus(first);
    }

    /// <summary>Moves focus to the next focusable element in document order (wrapping).</summary>
    public bool FocusNext() => Step(+1);

    /// <summary>Moves focus to the previous focusable element in document order (wrapping).</summary>
    public bool FocusPrevious() => Step(-1);

    /// <summary>
    /// Moves focus for a navigation intent: Next/Previous in focus order;
    /// Up/Down/Left/Right to the focused element's explicit neighbour if it
    /// has one, else to the nearest focusable element that way on screen.
    /// With nothing focused, focuses the first element. Returns whether focus moved.
    /// </summary>
    public bool MoveFocus(NavigationAction action)
    {
        _screen.UiThread.VerifyAccess();
        switch (action)
        {
            case NavigationAction.Next:
                return Step(+1);
            case NavigationAction.Previous:
                return Step(-1);
            case NavigationAction.Accept or NavigationAction.Back:
                return false;
        }

        if (Focused is not { } from)
        {
            return Step(+1);
        }

        var next = from.Navigation.For(action) is { } explicitTarget
            ? (CanFocus(explicitTarget) ? explicitTarget : null)
            : DirectionalSearch.Find(from, FocusOrderList(), action);
        if (next is null)
        {
            return false;
        }

        Move(next);
        return true;
    }

    /// <summary>Every element that can currently take focus, in document order.</summary>
    public IReadOnlyList<Element> FocusOrder() => FocusOrderList();

    private List<Element> FocusOrderList() => DocumentOrder(_screen).Where(CanFocus).ToList();

    internal bool CanFocus(Element e) => e.IsFocusable && e.Screen == _screen && e.IsEffectivelyVisible;

    /// <summary>Called when an element subtree is removed or hidden: focus must not stay inside it.</summary>
    internal void OnSubtreeUnavailable(Element root)
    {
        if (Focused is { } f && (f == root || f.IsDescendantOf(root)))
        {
            // The next focusable element after the subtree, else before it, else none.
            var order = DocumentOrder(_screen).ToList();
            var index = order.IndexOf(f);
            var next = order.Skip(index + 1).Concat(order.Take(index))
                .FirstOrDefault(e => e != root && !e.IsDescendantOf(root) && CanFocus(e));
            Move(next);
        }
    }

    private bool Step(int direction)
    {
        _screen.UiThread.VerifyAccess();
        var order = FocusOrderList();
        if (order.Count == 0)
        {
            return false;
        }

        var index = Focused is null ? -1 : order.IndexOf(Focused);
        var next = index < 0
            ? (direction > 0 ? order[0] : order[^1])
            : order[(index + direction + order.Count) % order.Count];
        Move(next);
        return true;
    }

    private void Move(Element? next)
    {
        var previous = Focused;
        if (previous == next)
        {
            return;
        }

        Focused = next;
        for (var scope = next?.Parent; scope is not null; scope = scope.Parent)
        {
            if (scope.IsFocusScope)
            {
                scope.LastFocused = next;
            }
        }

        previous?.RaiseLostFocus();
        next?.RaiseGotFocus();
        FocusChanged?.Invoke(this, new FocusChangedEventArgs(previous, next));
    }

    internal static IEnumerable<Element> DocumentOrder(Element root)
    {
        yield return root;
        foreach (var child in root.Children)
        {
            foreach (var e in DocumentOrder(child))
            {
                yield return e;
            }
        }
    }
}

/// <summary>Text chosen with the mouse, to copy.</summary>
public sealed class SelectionCopiedEventArgs(string text) : EventArgs
{
    /// <summary>The text, rows joined by the platform's line break.</summary>
    public string Text { get; } = text;
}

/// <summary>Focus moved from <see cref="Previous"/> to <see cref="Current"/>.</summary>
public sealed class FocusChangedEventArgs(Element? previous, Element? current) : EventArgs
{
    /// <summary>The element that had focus.</summary>
    public Element? Previous { get; } = previous;

    /// <summary>The element that has focus now.</summary>
    public Element? Current { get; } = current;
}

/// <summary>
/// Routes input: keys to the focused element; buttons and moves to the
/// element under the pointer (or the one that captured it); the wheel to the
/// element under the pointer. Every event has a tunnelling preview pass and a
/// bubbling pass that stops when handled. Clicks (with a click count, so
/// double-clicks) are built here from presses and releases.
/// </summary>
public sealed class InputDispatcher
{
    private readonly Screen _screen;
    private readonly TimeProvider _time;
    private MouseButton _capturedButton;
    private long _pressedAt;
    private LastClick? _lastClick;
    private CellPosition? _selectFrom;
    private bool _selectBlock;
    private bool _selecting;

    internal InputDispatcher(Screen screen, TimeProvider time)
    {
        _screen = screen;
        _time = time;
    }

    /// <summary>The element that captured the mouse (between a press and its release), or null.</summary>
    public Element? Captured { get; private set; }

    /// <summary>
    /// The longest time between the presses of two clicks that still counts
    /// them as a double-click (they must also be on the same cell, element and button).
    /// </summary>
    public TimeSpan DoubleClickTime { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Dispatches one event; returns whether an element handled it.</summary>
    public bool Dispatch(InputEvent input)
    {
        if (input is KeyInput or NavigationInput or MouseInput { Action: MouseAction.WheelUp or MouseAction.WheelDown })
        {
            _screen.Select(null); // what was chosen goes, as in a terminal, once anything else happens
        }

        return input switch
        {
            KeyInput key => DispatchKey(key) || DispatchCommand(key) || (NavigationFor(key) is { } action && DispatchNavigation(action, key)),
            NavigationInput navigation => DispatchNavigation(navigation.Action, navigation),
            MouseInput { Action: MouseAction.WheelUp or MouseAction.WheelDown } wheel => DispatchWheel(wheel),
            MouseInput mouse => DispatchButton(mouse),
            _ => false,
        };
    }

    /// <summary>The deepest visible element containing a screen cell, topmost first; null outside the screen.</summary>
    public Element? HitTest(int row, int column)
    {
        return _screen.Bounds.Contains(row, column) ? Hit(_screen, row, column) : null;

        static Element? Hit(Element element, int row, int column)
        {
            if (!element.IsShown || !element.VisibleBounds.Contains(row, column))
            {
                return null;
            }

            foreach (var child in element.ChildrenBottomToTop.Reverse())
            {
                if (Hit(child, row, column) is { } hit)
                {
                    return hit;
                }
            }

            return element;
        }
    }

    internal void OnSubtreeUnavailable(Element root)
    {
        if (Captured is { } c && (c == root || c.IsDescendantOf(root)))
        {
            Captured = null;
        }

        if (_lastClick is { } l && (l.Element == root || l.Element.IsDescendantOf(root)))
        {
            _lastClick = null;
        }
    }

    private bool DispatchKey(KeyInput key)
    {
        var target = _screen.Focus.Focused ?? _screen;
        return Route(target, new KeyEventArgs(key, target), static (e, a) => e.RaisePreviewKey(a), static (e, a) => e.RaiseKey(a));
    }

    /// <summary>
    /// A key no element handled runs a command (<see cref="RoutedCommand"/>):
    /// from the focused element to the root, the first binding whose command
    /// takes the key and can run. Before navigation, so a command may take an
    /// arrow with a modifier; a plain arrow, Tab, Enter or Esc is navigation
    /// unless a binding asks for it.
    /// </summary>
    private bool DispatchCommand(KeyInput key)
    {
        for (var element = _screen.Focus.Focused ?? _screen; element is not null; element = element.Parent)
        {
            foreach (var binding in element.CommandBindings)
            {
                if (binding.Command.Takes(key) && binding.CanExecute())
                {
                    binding.Execute();
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Routes a navigation intent to the focused element; if nobody handles
    /// it, the default action moves focus (which counts as handled when it moved).
    /// </summary>
    private bool DispatchNavigation(NavigationAction action, InputEvent origin)
    {
        var target = _screen.Focus.Focused ?? _screen;
        var args = new NavigateEventArgs(action, origin, target);
        return Route(target, args, static (e, a) => e.RaisePreviewNavigate(a), static (e, a) => e.RaiseNavigate(a))
            || _screen.Focus.MoveFocus(action);
    }

    /// <summary>The keys that also mean navigation when no element handled them as keys.</summary>
    private static NavigationAction? NavigationFor(KeyInput key) => (key.Key, key.Modifiers) switch
    {
        (KeyCode.Up, KeyModifiers.None) => NavigationAction.Up,
        (KeyCode.Down, KeyModifiers.None) => NavigationAction.Down,
        (KeyCode.Left, KeyModifiers.None) => NavigationAction.Left,
        (KeyCode.Right, KeyModifiers.None) => NavigationAction.Right,
        (KeyCode.Tab, KeyModifiers.None) => NavigationAction.Next,
        (KeyCode.Tab, KeyModifiers.Shift) => NavigationAction.Previous,
        (KeyCode.Enter, KeyModifiers.None) => NavigationAction.Accept,
        (KeyCode.Escape, KeyModifiers.None) => NavigationAction.Back,
        _ => null,
    };

    private bool DispatchWheel(MouseInput wheel)
    {
        // The element under the pointer, even while another holds the capture.
        var target = HitTest(wheel.Row, wheel.Column) ?? _screen;
        var delta = wheel.Action == MouseAction.WheelUp ? 1 : -1;
        var args = new WheelEventArgs(delta, wheel.Row, wheel.Column, wheel.Modifiers, target);
        return Route(target, args, static (e, a) => e.RaisePreviewWheel(a), static (e, a) => e.RaiseWheel(a));
    }

    private bool DispatchButton(MouseInput mouse)
    {
        var hit = HitTest(mouse.Row, mouse.Column);
        var target = mouse.Action is MouseAction.Move or MouseAction.Release && Captured is not null
            ? Captured
            : hit ?? _screen;

        if (mouse.Action == MouseAction.Press)
        {
            // A new press always starts over (a release the terminal never sent cannot wedge the capture).
            Captured = target;
            _capturedButton = mouse.Button;
            _pressedAt = _time.GetTimestamp();
            _selectFrom = null;
            _selecting = false;
            _screen.Select(null);
            FocusFrom(target);
        }

        var handled = Route(target, new MouseEventArgs(mouse, target), static (e, a) => e.RaisePreviewMouse(a), static (e, a) => e.RaiseMouse(a));

        switch (mouse.Action)
        {
            case MouseAction.Press when !handled && mouse.Button == MouseButton.Left:
                // A drag from here no element takes chooses text: lines, or with Ctrl or Alt a rectangle.
                _selectFrom = new CellPosition(mouse.Row, mouse.Column);
                _selectBlock = (mouse.Modifiers & (KeyModifiers.Control | KeyModifiers.Alt)) != 0;
                break;
            case MouseAction.Move when !handled && _selectFrom is { } from && Captured is not null
                && (_selecting || mouse.Row != from.Row || mouse.Column != from.Column):
                _selecting = true;
                var to = new CellPosition(Math.Clamp(mouse.Row, 0, _screen.Bounds.Height - 1), Math.Clamp(mouse.Column, 0, _screen.Bounds.Width - 1));
                _screen.Select(new TextSelection(from, to, _selectBlock));
                handled = true;
                break;
        }

        if (mouse.Action == MouseAction.Release && Captured is { } pressed && mouse.Button == _capturedButton)
        {
            Captured = null;
            if (_selecting)
            {
                // A selection, not a click: copied, as Windows Terminal copies on select.
                _selecting = false;
                _selectFrom = null;
                _screen.CopySelection();
                return true;
            }

            _selectFrom = null;
            // A click: released over the element that was pressed, and the release itself not handled.
            if (!handled && hit is not null && (hit == pressed || hit.IsDescendantOf(pressed)))
            {
                handled = RaiseClick(pressed, mouse);
            }
        }

        return handled;
    }

    private bool RaiseClick(Element target, MouseInput release)
    {
        var count = _lastClick is { } last
            && last.Element == target
            && last.Button == release.Button
            && last.Row == release.Row
            && last.Column == release.Column
            && _time.GetElapsedTime(last.PressedAt, _pressedAt) <= DoubleClickTime
                ? last.Count + 1
                : 1;
        _lastClick = new LastClick(target, release.Button, release.Row, release.Column, _pressedAt, count);

        var args = new ClickEventArgs(release.Button, count, release.Row, release.Column, release.Modifiers, target);
        return Route(target, args, static (e, a) => e.RaisePreviewClick(a), static (e, a) => e.RaiseClick(a));
    }

    /// <summary>
    /// A press focuses the nearest focusable element at or above the target;
    /// reaching a focus scope (a window) first, focus goes inside it.
    /// </summary>
    private void FocusFrom(Element target)
    {
        for (Element? e = target; e is not null; e = e.Parent)
        {
            if (_screen.Focus.CanFocus(e))
            {
                _screen.Focus.Focus(e);
                return;
            }

            if (e.IsFocusScope && _screen.Focus.FocusWithin(e))
            {
                return;
            }
        }
    }

    /// <summary>Preview root → target, then bubble target → root, stopping when handled.</summary>
    private static bool Route<T>(Element target, T args, Action<Element, T> preview, Action<Element, T> bubble)
        where T : RoutedEventArgs
    {
        var path = new List<Element>();
        for (Element? e = target; e is not null; e = e.Parent)
        {
            path.Add(e);
        }

        for (var i = path.Count - 1; i >= 0; i--)
        {
            preview(path[i], args);
            if (args.Handled)
            {
                return true;
            }
        }

        foreach (var element in path)
        {
            bubble(element, args);
            if (args.Handled)
            {
                return true;
            }
        }

        return false;
    }

    private sealed record LastClick(Element Element, MouseButton Button, int Row, int Column, long PressedAt, int Count);
}