using ShojiTty.Terminal;

namespace ShojiTty.Controls;

/// <summary>
/// The whole screen as a desktop (CLAUDE.md, "Windows and the taskbar"):
/// a <see cref="TaskBar"/> (top by default, macOS style; or bottom-centre,
/// or bottom-right), tiled windows in a <see cref="SplitContainer"/>
/// (borders resizable, windows not movable), and an optional footer (ZTW's
/// command menu). It carries out the windows' title bar buttons: minimise
/// to the taskbar, full screen and back, and close (asked of the host).
/// </summary>
public sealed class Desktop : Element
{
    private readonly List<Window> _windows = [];
    private readonly Dictionary<Window, TaskBarEntry> _entries = [];
    private readonly Dictionary<Window, (Element Parent, int Index, int Size)> _fullScreen = [];

    /// <summary>A desktop tiling its windows in <paramref name="root"/> (a <see cref="Grid"/> or a <see cref="SplitContainer"/>).</summary>
    public Desktop(Element root)
    {
        Root = Add(root ?? throw new ArgumentNullException(nameof(root)));
        TaskBar = Add(new TaskBar());
        TaskBar.Activated += (_, e) =>
        {
            if (e.Entry.Tag is Window window)
            {
                Restore(window);
            }
        };
    }

    /// <summary>The tiled windows.</summary>
    public Element Root { get; }

    /// <summary>The taskbar.</summary>
    public TaskBar TaskBar { get; }

    /// <summary>Where the taskbar sits.</summary>
    public TaskBarPosition BarPosition
    {
        get => TaskBar.Position;
        set => TaskBar.Position = value;
    }

    /// <summary>Rows under the windows (and above a bottom taskbar): ZTW's command menu.</summary>
    public Element? Footer
    {
        get => _footer;
        set
        {
            if (_footer is not null && _footer != value && _footer.Parent == this)
            {
                Remove(_footer); // another footer takes its place (a prompt in place of the menu)
            }

            _footer = value;
            if (value is { Parent: null } && Screen is not null)
            {
                Add(value); // in the tree now, so it can take the focus before the next frame
            }
        }
    }

    private Element? _footer;

    /// <summary>How many rows <see cref="Footer"/> takes (plus one for the line above it).</summary>
    public int FooterRows { get; set; }

    /// <summary>The line between the windows and the footer (the borders' colour).</summary>
    public Style FooterRuleStyle { get => _footerRuleStyle ?? Theme.Border; set => _footerRuleStyle = value; }

    private Style? _footerRuleStyle;

    /// <summary>
    /// More taskbar entries after the windows' (jobs, logged drives), asked
    /// for each frame.
    /// </summary>
    public Func<IEnumerable<TaskBarEntry>>? MoreEntries { get; set; }

    /// <summary>
    /// The red light was clicked. The handler decides (stop a program, hide a
    /// window); unhandled, the window is minimised, as closing a window on
    /// macOS leaves its application in the Dock.
    /// </summary>
    public event EventHandler<WindowCommandEventArgs>? CloseRequested;

    /// <summary>
    /// A window came back from the taskbar or to the front (<see cref="Restore"/>);
    /// the sender is the window. A host that shows one window of a kind at a
    /// time (consoles) minimises the others here.
    /// </summary>
    public event EventHandler? Restored;

    /// <summary>The windows this desktop manages, in order.</summary>
    public IReadOnlyList<Window> Windows => _windows;

    /// <summary>Manages <paramref name="window"/> (already placed in <see cref="Root"/> or a split inside it).</summary>
    public Window Track(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (!_windows.Contains(window))
        {
            _windows.Add(window);
            _entries[window] = new TaskBarEntry(window.Title) { Tag = window };
            window.Command += OnCommand;
        }

        return window;
    }

    /// <summary>Stops managing <paramref name="window"/> (it is being closed); the host removes it from its split.</summary>
    public void Forget(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (_fullScreen.ContainsKey(window))
        {
            ToggleFullScreen(window);
        }

        window.Command -= OnCommand;
        _windows.Remove(window);
        _entries.Remove(window);
    }

    /// <summary>To the taskbar: hidden, its tile's space given to its neighbours.</summary>
    public void Minimise(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (_fullScreen.ContainsKey(window))
        {
            ToggleFullScreen(window);
        }

        var hadFocus = window.IsFocusWithin;
        window.IsMinimised = true;
        window.IsVisible = false;
        if (hadFocus)
        {
            FocusAnother(window);
        }
    }

    /// <summary>Back from the taskbar (or just to the front), focused.</summary>
    public void Restore(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        window.IsMinimised = false;
        window.IsVisible = true;
        Focus(window);
        Restored?.Invoke(window, EventArgs.Empty);
    }

    /// <summary>The whole screen, or back to its tile.</summary>
    public void ToggleFullScreen(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        var hadFocus = Screen?.Focus.Focused;
        if (_fullScreen.Remove(window, out var place))
        {
            Remove(window);
            if (place.Parent is SplitContainer split)
            {
                split.Insert(place.Index, window, place.Size);
            }
            else
            {
                place.Parent.Insert(place.Index, window); // a grid's cell is the window's own (Grid.SetRow, SetColumn)
            }

            window.IsFullScreen = false;
            window.ZIndex = 0;
        }
        else if (window.Parent is { } parent && parent != this)
        {
            var index = parent.Children.ToList().IndexOf(window);
            _fullScreen[window] = (parent, index, (parent as SplitContainer)?.PreferredSize(window) ?? 0);
            parent.Remove(window);
            Add(window);
            window.IsFullScreen = true;
            window.IsMinimised = false;
            window.IsVisible = true;
            window.ZIndex = int.MaxValue - 1; // above everything but menus
        }

        if (hadFocus is not null && hadFocus.IsDescendantOf(window) && Screen is { } screen)
        {
            screen.Focus.Focus(hadFocus); // moving the window lost it
        }
    }

    /// <summary>Activates <paramref name="window"/>: focus goes back to its client area (the element last focused there, else the first).</summary>
    public void Focus(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        Screen?.Focus.FocusWithin(window);
    }

    /// <inheritdoc/>
    protected override Size ArrangeOverride(Size finalSize)
    {
        var bottomBar = BarPosition != TaskBarPosition.Top;
        var top = bottomBar ? 0 : 1;
        // The footer takes the rows it wants (at most FooterRows), under a
        // line: the windows' bottom border (ZTW's └──┴──┘), where the borders
        // between the windows end.
        var footerRows = 0;
        if (Footer is { IsVisible: true } footer && FooterRows > 0)
        {
            if (footer.Parent is null)
            {
                Add(footer);
            }

            footer.Measure(new Size(finalSize.Width, FooterRows));
            footerRows = footer.DesiredSize.Height;
        }
        else if (Footer is { Parent: null } hidden)
        {
            Add(hidden);
        }

        var height = Math.Max(0, finalSize.Height - 1 - (footerRows > 0 ? footerRows + 1 : 0));
        var border = RightBorder ? 1 : 0;
        Arrange(TaskBar, new Rect(bottomBar ? finalSize.Height - 1 : 0, 0, 1, finalSize.Width));
        Arrange(Root, new Rect(top, 0, height, Math.Max(0, finalSize.Width - border)));
        _ruleRow = footerRows > 0 ? top + height : -1;
        _border = RightBorder ? (top, height + (footerRows > 0 ? 1 : 0)) : null;
        if (Footer is not null)
        {
            Footer.Arrange(new Rect(top + height + 1, 0, footerRows, finalSize.Width));
        }

        foreach (var window in _fullScreen.Keys)
        {
            Arrange(window, new Rect(0, 0, finalSize.Height, finalSize.Width));
        }

        return finalSize;

        static void Arrange(Element child, Rect rect)
        {
            child.Measure(new Size(rect.Width, rect.Height));
            child.Arrange(rect);
        }
    }

    private int _ruleRow = -1; // the line above the footer, or -1
    private (int Top, int Height)? _border; // the right border's rows, or null

    /// <summary>
    /// A line down the right edge, as ZTW frames its screen (user, 2026-10-26:
    /// the rightmost window had no border, its text ran to the edge). It meets
    /// the footer's line in a corner.
    /// </summary>
    public bool RightBorder { get; set; }

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        var last = canvas.Width - 1;
        var bordered = _border is not null && canvas.Width > 0;
        if (_ruleRow >= 0)
        {
            canvas.HorizontalRule(_ruleRow, 0, bordered ? last : canvas.Width, FooterRuleStyle);
        }

        if (_border is { } border && bordered)
        {
            var corner = _ruleRow >= 0;
            canvas.VerticalRule(border.Top, last, border.Height - (corner ? 1 : 0), FooterRuleStyle);
            if (corner)
            {
                canvas.Junction(_ruleRow, last, LineArms.Up | LineArms.Left, FooterRuleStyle); // ┘
            }
        }

        TaskBar.Entries.Clear();
        foreach (var window in _windows)
        {
            var entry = _entries[window];
            entry.Title = window.TaskTitle ?? window.Title;
            entry.IsMinimised = window.IsMinimised;
            entry.State = window.State;
            entry.Percent = window.Percent;
            entry.IsFinished = window.IsFinished;
            TaskBar.Entries.Add(entry);
        }

        foreach (var more in MoreEntries?.Invoke() ?? [])
        {
            TaskBar.Entries.Add(more);
        }
    }

    private void OnCommand(object? sender, WindowCommandEventArgs e)
    {
        var window = (Window)sender!;
        switch (e.Command)
        {
            case WindowCommand.Minimise:
                Minimise(window);
                break;
            case WindowCommand.FullScreen:
                ToggleFullScreen(window);
                break;
            case WindowCommand.Close when CloseRequested is { } handler:
                handler(window, e);
                break;
            case WindowCommand.Close:
                Minimise(window);
                break;
        }
    }

    private void FocusAnother(Window except)
    {
        var next = _windows.FirstOrDefault(w => w != except && w.IsVisible && !w.IsMinimised && FirstFocusable(w) is not null);
        if (next is not null)
        {
            Focus(next);
        }
    }

    private static Element? FirstFocusable(Element element)
    {
        if (element.IsFocusable && element.IsVisible)
        {
            return element;
        }

        foreach (var child in element.Children)
        {
            if (child.IsVisible && FirstFocusable(child) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
