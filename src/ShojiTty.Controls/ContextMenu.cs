using ShojiTty.Terminal;

namespace ShojiTty.Controls;

/// <summary>One entry of a <see cref="ContextMenu"/>.</summary>
/// <param name="Label">The text shown; empty for a separator.</param>
/// <param name="Invoke">What choosing it does.</param>
public sealed record MenuItem(string Label, Action? Invoke = null)
{
    /// <summary>The key hint shown at the right (e.g. <c>*</c>, <c>c</c>), and the key that picks the item while the menu is open.</summary>
    public char? Key { get; init; }

    /// <summary>Whether it can be chosen (shown dimmed otherwise).</summary>
    public bool IsEnabled { get; init; } = true;

    /// <summary>
    /// A state light before the label, in this colour (a job's state: running,
    /// failed red, warnings, done green), or none.
    /// </summary>
    public Color? Light { get; init; }

    /// <summary>Text at the right of the item (a job's state: "running", "failed"); the host may fill it in once read, the menu open (set on the UI thread).</summary>
    public string? Detail { get; set; }

    /// <summary>A job's progress (0 to 100) at the right of the item, as a <see cref="ProgressBar"/>, instead of a <see cref="Detail"/>; or null.</summary>
    public int? Progress { get; init; }

    /// <summary>
    /// The entries this one stands for (the keys of a group of commands),
    /// shown under it, indented, when it is expanded: choosing it, or Right,
    /// expands it; choosing it again, or Left, folds it. Null for none.
    /// </summary>
    public IReadOnlyList<MenuItem>? Children { get; init; }

    /// <summary>Whether it has entries to expand.</summary>
    public bool HasChildren => Children is { Count: > 0 };

    /// <summary>Whether this is a separator line.</summary>
    public bool IsSeparator => Label.Length == 0;

    /// <summary>A separator line.</summary>
    public static MenuItem Separator { get; } = new(string.Empty);
}

/// <summary>A context menu's colours, by role.</summary>
public sealed record ContextMenuColors
{
    /// <summary>The frame and the items.</summary>
    public Style Normal { get; init; } = Style.Colors(Color.BrightWhite, Color.Black);

    /// <summary>The selected item.</summary>
    public Style Selected { get; init; } = Style.Colors(Color.Black, Color.BrightCyan);

    /// <summary>Items that cannot be chosen.</summary>
    public Style Disabled { get; init; } = Style.Colors(Color.BrightBlack, Color.Black);

    /// <summary>The key marked in a label (<c>&amp;Copy</c>, <c>{F1} Help</c>), when the menu's labels mark keys.</summary>
    public Style Key { get; init; } = Style.Colors(Color.BrightYellow, Color.Black);

    /// <summary>The dark scheme (the selection is the tree's highlight bar).</summary>
    public static ContextMenuColors Default { get; } = new();

    /// <summary>A theme's menus.</summary>
    public static ContextMenuColors From(Theme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        return new() { Normal = theme.Menu, Selected = theme.Bar, Disabled = theme.MenuDisabled, Key = theme.Menu with { Foreground = theme.Value.Foreground } };
    }
}

/// <summary>
/// A popup menu (right click, or Shift+F10): drawn above everything, with
/// the keyboard focus while open. Up/Down (arrows or gamepad) select, Enter
/// (Accept) or an item's key chooses, Esc (Back) closes, a click chooses, and
/// a click or wheel anywhere else closes it. Focus returns to where it was.
/// An entry with <see cref="MenuItem.Children"/> expands in place, on demand.
/// </summary>
public sealed class ContextMenu : Element
{
    // How far an expanded entry's own entries are indented.
    private const int ChildIndent = 2;

    // The marker after an entry that expands, and the room it takes.
    private const string Folded = "▸";
    private const string Unfolded = "▾";
    private const int MarkerRoom = 2;

    private readonly IReadOnlyList<MenuItem> _entries;
    private readonly HashSet<MenuItem> _expanded = new(ReferenceEqualityComparer.Instance);
    private readonly List<(MenuItem Item, int Depth)> _rows = [];
    private Screen? _shownOn;

    /// <summary>A menu of <paramref name="items"/>, the first enabled one selected.</summary>
    public ContextMenu(IReadOnlyList<MenuItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        _entries = items;
        ListRows();
        IsFocusable = true;
        ZIndex = int.MaxValue;
        Selected = Step(-1, +1);
        Navigate += OnNavigate;
        KeyPressed += OnKey;
        Click += OnClick;
    }

    /// <summary>The entries shown: the menu's, each expanded one followed by its own.</summary>
    public IReadOnlyList<MenuItem> Items => _rows.Select(row => row.Item).ToList();

    /// <summary>The selected entry's index, or -1 when none can be chosen.</summary>
    public int Selected { get; private set; }

    /// <summary>Colours by role.</summary>
    public ContextMenuColors Colors { get => _colors ?? ContextMenuColors.From(Theme); set => _colors = value; }

    private ContextMenuColors? _colors;

    /// <summary>
    /// Whether labels mark their keys as a command menu's do (VTree's):
    /// <c>&amp;Copy</c> shows Copy, its C in the key colour, and is chosen by
    /// c; <c>{F1} Help</c> shows the longer key in the key colour. Off, a
    /// label is shown as written.
    /// </summary>
    public bool LabelsMarkKeys { get; init; }

    /// <summary>Whether it is on a screen.</summary>
    public bool IsOpen => _shownOn is not null;

    /// <summary>Raised after it closed, chosen or not.</summary>
    public event EventHandler? Closed;

    /// <summary>Raised when the selection moved (a preview of what the item would do, such as a theme's colours).</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>
    /// Width and height including the frame. The width is that of every
    /// entry expanded, so it stays as entries expand and fold.
    /// </summary>
    public (int Height, int Width) Measure()
    {
        var all = Every(_entries, 0).ToList();
        var label = all.Count == 0 ? 0 : all.Max(row => TextCells.Width(Shown(row.Item)) + (row.Depth * ChildIndent));
        var key = all.Any(row => row.Item.Key is not null) ? 2 : 0;
        var light = all.Any(row => row.Item.Light is not null) ? 2 : 0;
        var marker = all.Any(row => row.Item.HasChildren) ? MarkerRoom : 0;
        var detail = all.Count == 0 ? 0 : all.Max(row => row.Item.Progress is not null ? ProgressBar.Width + 2 : row.Item.Detail is { } d ? TextCells.Width(d) + 2 : 0);
        return (_rows.Count + 2, light + label + detail + key + marker + 4);
    }

    /// <summary>Whether the entry shown at <paramref name="index"/> is expanded.</summary>
    public bool IsExpanded(int index) => index >= 0 && index < _rows.Count && _expanded.Contains(_rows[index].Item);

    /// <summary>Shows or hides the entries of the one shown at <paramref name="index"/>; the menu grows or shrinks to fit them.</summary>
    public void Expand(int index, bool expanded)
    {
        if (index < 0 || index >= _rows.Count || !_rows[index].Item.HasChildren || IsExpanded(index) == expanded)
        {
            return;
        }

        var item = _rows[index].Item;
        if (expanded)
        {
            _expanded.Add(item);
        }
        else
        {
            _expanded.Remove(item);
        }

        ListRows();
        Selected = _rows.FindIndex(row => ReferenceEquals(row.Item, item));
        if (_shownOn is { } screen)
        {
            Place(screen, Bounds.Row, Bounds.Column);
        }
    }

    // Every entry and, under it, its own, however deep.
    private static IEnumerable<(MenuItem Item, int Depth)> Every(IReadOnlyList<MenuItem> entries, int depth)
    {
        foreach (var entry in entries)
        {
            yield return (entry, depth);
            if (entry.Children is { } children)
            {
                foreach (var child in Every(children, depth + 1))
                {
                    yield return child;
                }
            }
        }
    }

    // The rows shown: each entry, and under an expanded one its own.
    private void ListRows()
    {
        _rows.Clear();
        Add(_entries, 0);

        void Add(IReadOnlyList<MenuItem> entries, int depth)
        {
            foreach (var entry in entries)
            {
                _rows.Add((entry, depth));
                if (entry.Children is { } children && _expanded.Contains(entry))
                {
                    Add(children, depth + 1);
                }
            }
        }
    }

    // Its corner at (row, column), moved up or left to fit the screen.
    private void Place(Screen screen, int row, int column)
    {
        var (height, width) = Measure();
        var area = screen.Bounds;
        var top = row + height <= area.Height ? row : Math.Max(0, row - height + 1);
        var left = column + width <= area.Width ? column : Math.Max(0, area.Width - width);
        Bounds = new Rect(top, left, Math.Min(height, area.Height), Math.Min(width, area.Width));
    }

    /// <summary>
    /// Opens on <paramref name="screen"/> with its corner at (<paramref name="row"/>,
    /// <paramref name="column"/>), moved up or left to fit, and takes the focus.
    /// </summary>
    public void Show(Screen screen, int row, int column)
    {
        ArgumentNullException.ThrowIfNull(screen);
        Place(screen, row, column);
        ReturnFocus = screen.Focus.Focused;
        _shownOn = screen;
        screen.Add(this);
        screen.PreviewMouse += OnScreenMouse;
        screen.PreviewWheel += OnScreenWheel;
        screen.Focus.Focus(this);
    }

    /// <summary>
    /// Where the focus goes when the menu closes: what had it when the menu
    /// opened, unless the app moved it meanwhile (the element it would have
    /// focused, had the menu not held the focus).
    /// </summary>
    public Element? ReturnFocus { get; set; }

    /// <summary>Closes without choosing; focus returns to <see cref="ReturnFocus"/>.</summary>
    public void Close()
    {
        if (_shownOn is not { } screen)
        {
            return;
        }

        _shownOn = null;
        screen.PreviewMouse -= OnScreenMouse;
        screen.PreviewWheel -= OnScreenWheel;
        screen.Remove(this);
        if (ReturnFocus is { } previous && previous.Screen == screen)
        {
            screen.Focus.Focus(previous);
        }

        Closed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Closes, then runs the item shown at <paramref name="index"/> if it can
    /// be chosen; an item with entries of its own expands or folds instead.
    /// </summary>
    public void Choose(int index)
    {
        if (index < 0 || index >= _rows.Count || _rows[index].Item is not { IsSeparator: false, IsEnabled: true } item)
        {
            return;
        }

        if (item.HasChildren)
        {
            Expand(index, !IsExpanded(index));
            return;
        }

        Close();
        item.Invoke?.Invoke();
    }

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        var width = canvas.Width;
        canvas.Clear(Colors.Normal);
        canvas.Write(0, 0, "┌" + new string('─', width - 2) + "┐", Colors.Normal);
        canvas.Write(canvas.Height - 1, 0, "└" + new string('─', width - 2) + "┘", Colors.Normal);
        var anyLight = _rows.Any(x => x.Item.Light is not null);
        var keyRoom = _rows.Any(x => x.Item.Key is not null) ? 2 : 0;
        var markerRoom = Every(_entries, 0).Any(x => x.Item.HasChildren) ? MarkerRoom : 0;
        for (var i = 0; i < _rows.Count && i + 1 < canvas.Height - 1; i++)
        {
            var row = i + 1;
            var (item, depth) = _rows[i];
            if (item.IsSeparator)
            {
                canvas.Write(row, 0, "├" + new string('─', width - 2) + "┤", Colors.Normal);
                continue;
            }

            var style = i == Selected ? Colors.Selected : item.IsEnabled ? Colors.Normal : Colors.Disabled;
            canvas.Write(row, 0, "│", Colors.Normal);
            canvas.Fill(new Rect(row, 1, 1, width - 2), ' ', style);
            var labelColumn = 2 + (depth * ChildIndent);
            if (anyLight)
            {
                if (item.Light is { } light)
                {
                    canvas.Write(row, labelColumn, "●", style with { Foreground = light });
                }

                labelColumn += 2;
            }

            WriteLabel(canvas, row, labelColumn, item, style, selected: i == Selected);
            var rightRoom = keyRoom + markerRoom;
            if (item.Progress is { } progress)
            {
                ProgressBar.Draw(canvas, row, width - 2 - rightRoom - ProgressBar.Width, progress, style);
            }
            else if (item.Detail is { } detail)
            {
                canvas.Write(row, width - 2 - rightRoom - TextCells.Width(detail), detail, style);
            }

            if (item.HasChildren)
            {
                canvas.Write(row, width - 2 - keyRoom - 1, _expanded.Contains(item) ? Unfolded : Folded, style);
            }

            if (item.Key is { } key)
            {
                canvas.Write(row, width - 3, key.ToString(), style);
            }

            canvas.Write(row, width - 1, "│", Colors.Normal);
        }
    }

    // The label as shown: without its key marks when labels mark keys.
    private string Shown(MenuItem item) =>
        LabelsMarkKeys ? string.Concat(RoutedCommand.LabelRuns(item.Label).Select(run => run.Text)) : item.Label;

    // The key that chooses the item: its own, or the one its label marks with &.
    private char? KeyOf(MenuItem item)
    {
        if (item.Key is { } key || !LabelsMarkKeys)
        {
            return item.Key;
        }

        var mark = item.Label.IndexOf('&', StringComparison.Ordinal);
        return mark >= 0 && mark + 1 < item.Label.Length ? item.Label[mark + 1] : null;
    }

    private void WriteLabel(Canvas canvas, int row, int column, MenuItem item, Style style, bool selected)
    {
        if (!LabelsMarkKeys)
        {
            canvas.Write(row, column, item.Label, style);
            return;
        }

        var keyStyle = selected || !item.IsEnabled ? style : style with { Foreground = Colors.Key.Foreground };
        foreach (var (text, isKey) in RoutedCommand.LabelRuns(item.Label))
        {
            canvas.Write(row, column, text, isKey ? keyStyle : style);
            column += TextCells.Width(text);
        }
    }

    // The next choosable index from 'from' in 'direction' (wrapping), or -1.
    private int Step(int from, int direction)
    {
        var count = _rows.Count;
        for (var n = 1; n <= count; n++)
        {
            var i = ((from + (direction * n)) % count + count) % count;
            if (_rows[i].Item is { IsSeparator: false, IsEnabled: true })
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Selects the item at <paramref name="index"/> (one that can be chosen; anything else is ignored).</summary>
    public void Select(int index)
    {
        if (index != Selected && index >= 0 && index < _rows.Count && CanSelect(_rows[index].Item))
        {
            Selected = index;
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnNavigate(object? sender, NavigateEventArgs e)
    {
        switch (e.Action)
        {
            case NavigationAction.Up:
                Select(Step(Selected, -1));
                break;
            case NavigationAction.Down:
                Select(Step(Selected, +1));
                break;
            case NavigationAction.Right:
                Expand(Selected, true);
                break;
            case NavigationAction.Left:
                FoldAround(Selected);
                break;
            case NavigationAction.Accept:
                Choose(Selected);
                break;
            case NavigationAction.Back:
                Close();
                break;
        }

        e.Handled = true; // focus stays in the menu while it is open
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Key.Key != KeyCode.Character)
        {
            return;
        }

        var letter = e.Key.Character;
        e.Handled = true; // letters are not commands while the menu is open
        if (ItemWithKey(letter) is { } keyed)
        {
            Choose(keyed);
        }
        else if (NextStartingWith(letter) is { } next)
        {
            Select(next); // ZTW's menus: the next item starting with the letter
        }
    }

    // Left: an expanded entry folds; an entry of one folds that one, which is selected.
    private void FoldAround(int index)
    {
        if (IsExpanded(index))
        {
            Expand(index, false);
            return;
        }

        if (index < 0 || index >= _rows.Count || _rows[index].Depth == 0)
        {
            return;
        }

        var depth = _rows[index].Depth;
        var parent = index - 1;
        while (parent >= 0 && _rows[parent].Depth >= depth)
        {
            parent--;
        }

        Expand(parent, false);
    }

    // The item whose key is the letter, or null.
    private int? ItemWithKey(char letter)
    {
        var index = _rows.FindIndex(row => KeyOf(row.Item) is { } key && SameLetter(key, letter));
        return index >= 0 ? index : null;
    }

    // After the selection, round to the start: the next item without a key of its own whose label starts with the letter.
    private int? NextStartingWith(char letter)
    {
        var count = _rows.Count;
        for (var step = 1; step <= count; step++)
        {
            var index = (Selected + step + count) % count;
            if (CanSelect(_rows[index].Item) && KeyOf(_rows[index].Item) is null && StartsWith(Shown(_rows[index].Item), letter))
            {
                return index;
            }
        }

        return null;
    }

    private static bool CanSelect(MenuItem item) => !item.IsSeparator && item.IsEnabled;

    private static bool SameLetter(char a, char b) => char.ToUpperInvariant(a) == char.ToUpperInvariant(b);

    private static bool StartsWith(string label, char letter) => label.TrimStart() is { Length: > 0 } text && SameLetter(text[0], letter);

    private void OnClick(object? sender, ClickEventArgs e)
    {
        e.Handled = true;
        var index = e.PositionIn(this).Row - 1;
        if (e.Button is MouseButton.Left or MouseButton.Right)
        {
            Choose(index);
        }
    }

    // A press anywhere outside closes the menu; the click still goes where it was aimed.
    private void OnScreenMouse(object? sender, MouseEventArgs e)
    {
        if (e.Input.Action == MouseAction.Press && !ScreenBounds.Contains(e.Row, e.Column))
        {
            Close();
        }
    }

    private void OnScreenWheel(object? sender, WheelEventArgs e)
    {
        if (!ScreenBounds.Contains(e.Row, e.Column))
        {
            Close();
        }
    }
}
