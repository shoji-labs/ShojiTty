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

    /// <summary>The dark scheme (the selection is the tree's highlight bar).</summary>
    public static ContextMenuColors Default { get; } = new();

    /// <summary>A theme's menus.</summary>
    public static ContextMenuColors From(Theme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        return new() { Normal = theme.Menu, Selected = theme.Bar, Disabled = theme.MenuDisabled };
    }
}

/// <summary>
/// A popup menu (right click, or Shift+F10): drawn above everything, with
/// the keyboard focus while open. Up/Down (arrows or gamepad) select, Enter
/// (Accept) or an item's key chooses, Esc (Back) closes, a click chooses, and
/// a click or wheel anywhere else closes it. Focus returns to where it was.
/// </summary>
public sealed class ContextMenu : Element
{
    private Element? _previousFocus;
    private Screen? _shownOn;

    /// <summary>A menu of <paramref name="items"/>, the first enabled one selected.</summary>
    public ContextMenu(IReadOnlyList<MenuItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        Items = items;
        IsFocusable = true;
        ZIndex = int.MaxValue;
        Selected = Step(-1, +1);
        Navigate += OnNavigate;
        KeyPressed += OnKey;
        Click += OnClick;
    }

    /// <summary>The entries.</summary>
    public IReadOnlyList<MenuItem> Items { get; }

    /// <summary>The selected entry's index, or -1 when none can be chosen.</summary>
    public int Selected { get; private set; }

    /// <summary>Colours by role.</summary>
    public ContextMenuColors Colors { get => _colors ?? ContextMenuColors.From(Theme); set => _colors = value; }

    private ContextMenuColors? _colors;

    /// <summary>Whether it is on a screen.</summary>
    public bool IsOpen => _shownOn is not null;

    /// <summary>Raised after it closed, chosen or not.</summary>
    public event EventHandler? Closed;

    /// <summary>Raised when the selection moved (a preview of what the item would do, such as a theme's colours).</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>Width and height including the frame.</summary>
    public (int Height, int Width) Measure()
    {
        var label = Items.Count == 0 ? 0 : Items.Max(i => TextCells.Width(i.Label));
        var key = Items.Any(i => i.Key is not null) ? 2 : 0;
        var light = Items.Any(i => i.Light is not null) ? 2 : 0;
        var detail = Items.Count == 0 ? 0 : Items.Max(i => i.Progress is not null ? ProgressBar.Width + 2 : i.Detail is { } d ? TextCells.Width(d) + 2 : 0);
        return (Items.Count + 2, light + label + detail + key + 4);
    }

    /// <summary>
    /// Opens on <paramref name="screen"/> with its corner at (<paramref name="row"/>,
    /// <paramref name="column"/>), moved up or left to fit, and takes the focus.
    /// </summary>
    public void Show(Screen screen, int row, int column)
    {
        ArgumentNullException.ThrowIfNull(screen);
        var (height, width) = Measure();
        var area = screen.Bounds;
        var top = row + height <= area.Height ? row : Math.Max(0, row - height + 1);
        var left = column + width <= area.Width ? column : Math.Max(0, area.Width - width);
        Bounds = new Rect(top, left, Math.Min(height, area.Height), Math.Min(width, area.Width));
        _previousFocus = screen.Focus.Focused;
        _shownOn = screen;
        screen.Add(this);
        screen.PreviewMouse += OnScreenMouse;
        screen.PreviewWheel += OnScreenWheel;
        screen.Focus.Focus(this);
    }

    /// <summary>Closes without choosing; focus returns to where it was.</summary>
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
        if (_previousFocus is { } previous && previous.Screen == screen)
        {
            screen.Focus.Focus(previous);
        }

        Closed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Closes, then runs the item at <paramref name="index"/> if it can be chosen.</summary>
    public void Choose(int index)
    {
        if (index < 0 || index >= Items.Count || Items[index] is not { IsSeparator: false, IsEnabled: true } item)
        {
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
        for (var i = 0; i < Items.Count && i + 1 < canvas.Height - 1; i++)
        {
            var row = i + 1;
            var item = Items[i];
            if (item.IsSeparator)
            {
                canvas.Write(row, 0, "├" + new string('─', width - 2) + "┤", Colors.Normal);
                continue;
            }

            var style = i == Selected ? Colors.Selected : item.IsEnabled ? Colors.Normal : Colors.Disabled;
            canvas.Write(row, 0, "│", Colors.Normal);
            canvas.Fill(new Rect(row, 1, 1, width - 2), ' ', style);
            var labelColumn = 2;
            if (Items.Any(x => x.Light is not null))
            {
                if (item.Light is { } light)
                {
                    canvas.Write(row, 2, "●", style with { Foreground = light });
                }

                labelColumn = 4;
            }

            canvas.Write(row, labelColumn, item.Label, style);
            var keyRoom = Items.Any(x => x.Key is not null) ? 2 : 0;
            if (item.Progress is { } progress)
            {
                ProgressBar.Draw(canvas, row, width - 2 - keyRoom - ProgressBar.Width, progress, style);
            }
            else if (item.Detail is { } detail)
            {
                canvas.Write(row, width - 2 - keyRoom - TextCells.Width(detail), detail, style);
            }

            if (item.Key is { } key)
            {
                canvas.Write(row, width - 3, key.ToString(), style);
            }

            canvas.Write(row, width - 1, "│", Colors.Normal);
        }
    }

    // The next choosable index from 'from' in 'direction' (wrapping), or -1.
    private int Step(int from, int direction)
    {
        for (var n = 1; n <= Items.Count; n++)
        {
            var i = ((from + (direction * n)) % Items.Count + Items.Count) % Items.Count;
            if (Items[i] is { IsSeparator: false, IsEnabled: true })
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Selects the item at <paramref name="index"/> (one that can be chosen; anything else is ignored).</summary>
    public void Select(int index)
    {
        if (index != Selected && index >= 0 && index < Items.Count && CanSelect(Items[index]))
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

    // The item whose key is the letter, or null.
    private int? ItemWithKey(char letter)
    {
        var index = Items.ToList().FindIndex(item => item.Key is { } key && SameLetter(key, letter));
        return index >= 0 ? index : null;
    }

    // After the selection, round to the start: the next item without a key of its own whose label starts with the letter.
    private int? NextStartingWith(char letter)
    {
        for (var step = 1; step <= Items.Count; step++)
        {
            var index = (Selected + step + Items.Count) % Items.Count;
            if (CanSelect(Items[index]) && Items[index].Key is null && StartsWith(Items[index].Label, letter))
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
