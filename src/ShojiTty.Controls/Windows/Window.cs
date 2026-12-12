using ShojiTty.Terminal;

namespace ShojiTty.Controls;

/// <summary>What a window's title bar buttons ask for.</summary>
public enum WindowCommand
{
    /// <summary>The red light: close.</summary>
    Close,

    /// <summary>The yellow light: minimise to the taskbar.</summary>
    Minimise,

    /// <summary>The green light: full screen, or back.</summary>
    FullScreen,
}

/// <summary>A title bar button chosen.</summary>
public sealed class WindowCommandEventArgs(WindowCommand command) : EventArgs
{
    /// <summary>The command.</summary>
    public WindowCommand Command { get; } = command;
}

/// <summary>How a window's title bar is laid out (a theme's <see cref="Theme.Chrome"/>).</summary>
public enum WindowChrome
{
    /// <summary>macOS: three lights on the left (close, minimise, full screen), the title centred.</summary>
    MacOS,

    /// <summary>Windows: the title on the left, <c>─ □ ×</c> (minimise, full screen, close) on the right.</summary>
    Windows,
}

/// <summary>
/// A window (CLAUDE.md, "Windows and the taskbar"): a title bar over its
/// content, which fills the rest. The title bar follows the theme's
/// <see cref="Theme.Chrome"/>: macOS (three lights on the left, red close,
/// yellow minimise, green full screen, grey while another window is active;
/// the title centred) or Windows (the title on the left, minimise, full
/// screen and close on the right). Windows are tiled by a
/// <see cref="SplitContainer"/>: they cannot be moved, only the borders
/// between them resized.
/// </summary>
/// <remarks>
/// The window only asks (<see cref="Command"/>); its host minimises, closes or
/// makes it full screen, so it can also keep a window that must not close.
/// </remarks>
public sealed class Window : Element
{
    private const int CloseColumn = 1;
    private const int MinimiseColumn = 3;
    private const int FullScreenColumn = 5;
    private Element? _content;

    /// <summary>A window around <paramref name="content"/>.</summary>
    public Window(Element content, string title)
    {
        Title = title ?? throw new ArgumentNullException(nameof(title));
        Content = content ?? throw new ArgumentNullException(nameof(content));
        IsFocusScope = true; // a click on the title bar activates the client area
        Click += OnClick;
    }

    /// <summary>The title, centred in the title bar.</summary>
    public string Title { get; set; }

    /// <summary>Its name on the taskbar (short, like an application's in the Dock); null: <see cref="Title"/>.</summary>
    public string? TaskTitle { get; set; }

    /// <summary>A short state on the right of the title bar (a counter, "running").</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>The colours of <see cref="Status"/> (a program's progress: cyan, red, orange, green); null: the title bar's.</summary>
    public Style? StatusStyle { get; set; }

    /// <summary>A running program's percent (0–100), on the right of the title bar as a <see cref="ProgressBar"/> instead of <see cref="Status"/>; or null.</summary>
    public int? StatusProgress { get; set; }

    /// <summary>What the window shows, below its title bar.</summary>
    public Element Content
    {
        get => _content!;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (_content is not null)
            {
                Remove(_content);
            }

            _content = value;
            Add(value);
        }
    }

    /// <summary>In the taskbar, not on screen (the host also hides it).</summary>
    public bool IsMinimised { get; set; }

    /// <summary>Covering the whole screen (the <see cref="Desktop"/> gives it the bounds).</summary>
    public bool IsFullScreen { get; set; }

    /// <summary>What runs in it, for its taskbar entry: running, failed (red), warnings; hidden when idle.</summary>
    public ProgressState State { get; set; }

    /// <summary>Its progress when known (0–100).</summary>
    public int? Percent { get; set; }

    /// <summary>What ran in it has finished (its result colour stays until acknowledged).</summary>
    public bool IsFinished { get; set; }

    /// <summary>The title bar.</summary>
    public Style BarStyle { get => _barStyle ?? Theme.TitleBar; set => _barStyle = value; }

    private Style? _barStyle;

    /// <summary>The title bar of the active window.</summary>
    public Style ActiveBarStyle { get => _activeBarStyle ?? Theme.ActiveTitleBar; set => _activeBarStyle = value; }

    private Style? _activeBarStyle;

    /// <summary>Close, minimise and full screen lights, active.</summary>
    public (Color Close, Color Minimise, Color FullScreen) Lights { get; set; } = (Color.BrightRed, Color.BrightYellow, Color.BrightGreen);

    /// <summary>A light while another window is active; null: the title bar's text colour.</summary>
    public Color? InactiveLight { get; set; }

    /// <summary>A title bar button was clicked.</summary>
    public event EventHandler<WindowCommandEventArgs>? Command;

    // Windows chrome: the buttons' columns from the right edge.
    private const int WindowsCloseFromRight = 2;
    private const int WindowsFullScreenFromRight = 4;
    private const int WindowsMinimiseFromRight = 6;

    /// <summary>The button at <paramref name="column"/> of the title bar, or null (the rest of the bar).</summary>
    public WindowCommand? ButtonAt(int column)
    {
        if (Theme.Chrome == WindowChrome.MacOS)
        {
            return column switch
            {
                CloseColumn => WindowCommand.Close,
                MinimiseColumn => WindowCommand.Minimise,
                FullScreenColumn => WindowCommand.FullScreen,
                _ => null,
            };
        }

        var fromRight = Bounds.Width - column;
        return fromRight switch
        {
            WindowsCloseFromRight => WindowCommand.Close,
            WindowsFullScreenFromRight => WindowCommand.FullScreen,
            WindowsMinimiseFromRight => WindowCommand.Minimise,
            _ => null,
        };
    }

    /// <summary>Raises <see cref="Command"/> (the host's keys use it too).</summary>
    public void Request(WindowCommand command) => Command?.Invoke(this, new WindowCommandEventArgs(command));

    /// <inheritdoc/>
    protected override Size ArrangeOverride(Size finalSize)
    {
        // The title bar is the first row; the content is the rest.
        var content = new Rect(1, 0, Math.Max(0, finalSize.Height - 1), finalSize.Width);
        Content.Measure(new Size(content.Width, content.Height));
        Content.Arrange(content);
        return finalSize;
    }

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        if (canvas.Height == 0 || canvas.Width == 0)
        {
            return;
        }

        var active = IsFocusWithin;
        var bar = active ? ActiveBarStyle : BarStyle;
        canvas.Fill(new Rect(0, 0, 1, canvas.Width), ' ', bar);
        if (Theme.Chrome == WindowChrome.Windows)
        {
            RenderWindowsBar(canvas, bar);
            return;
        }

        Light(canvas, CloseColumn, active ? Lights.Close : InactiveLight ?? bar.Foreground ?? Color.White, bar);
        Light(canvas, MinimiseColumn, active ? Lights.Minimise : InactiveLight ?? bar.Foreground ?? Color.White, bar);
        Light(canvas, FullScreenColumn, active ? Lights.FullScreen : InactiveLight ?? bar.Foreground ?? Color.White, bar);

        var status = StatusThatFits(canvas.Width - FullScreenColumn - 3);
        var room = canvas.Width - FullScreenColumn - 3 - status;
        if (room > 2)
        {
            var title = TextCells.Truncate(Title, room);
            var width = TextCells.Width(title);
            var start = Math.Max(FullScreenColumn + 2, (canvas.Width - width) / 2);
            canvas.Write(0, start, title, bar);
        }

        DrawStatus(canvas, canvas.Width - status, status, bar);
    }

    // Windows: " Title          status ─ □ × " (the buttons in the bar's colour).
    private void RenderWindowsBar(Canvas canvas, Style bar)
    {
        var width = canvas.Width;
        if (width > WindowsMinimiseFromRight)
        {
            canvas.Write(0, width - WindowsMinimiseFromRight, "─", bar);
            canvas.Write(0, width - WindowsFullScreenFromRight, "□", bar);
            canvas.Write(0, width - WindowsCloseFromRight, "×", bar);
        }

        var buttons = width - WindowsMinimiseFromRight - 1;
        var status = StatusThatFits(buttons - 2);
        if (buttons - status > 1)
        {
            DrawStatus(canvas, buttons - status, status, bar);
        }

        var room = buttons - status - 2;
        if (room > 2)
        {
            canvas.Write(0, 1, TextCells.Truncate(Title, room), bar);
        }
    }

    // The status as a label in its state's colour (readable on any bar), else in the bar's.
    private Style StatusOn(Style bar) => StatusStyle is { } state ? Theme.Label(state) : bar;

    // The status's cells with a space either side: the progress bar, else the text.
    private int StatusCells => StatusProgress is not null ? ProgressBar.Width + 2 : Status.Length > 0 ? TextCells.Width(Status) + 2 : 0;

    // The status's cells, or 0 when the title would not fit beside it: a narrow window keeps its title.
    private int StatusThatFits(int room)
    {
        var titleNeeds = Math.Min(TextCells.Width(Title), MinimumTitleCells);
        return room - StatusCells >= titleNeeds ? StatusCells : 0;
    }

    // The status at `column`: a progress bar in the state's colour on the bar, else the text as a label.
    private void DrawStatus(Canvas canvas, int column, int cells, Style bar)
    {
        if (cells == 0)
        {
            return;
        }

        if (StatusProgress is { } percent)
        {
            var colours = new Style { Foreground = StatusStyle?.Foreground ?? bar.Foreground, Background = bar.Background };
            ProgressBar.Draw(canvas, 0, column + 1, percent, colours);
            return;
        }

        canvas.Write(0, column, " " + Status + " ", StatusOn(bar));
    }

    private const int MinimumTitleCells = 12;

    private static void Light(Canvas canvas, int column, Color color, Style bar) =>
        canvas.Write(0, column, "●", new Style { Foreground = color, Background = bar.Background });

    private void OnClick(object? sender, ClickEventArgs e)
    {
        var at = e.PositionIn(this);
        if (at.Row != 0 || e.Button != MouseButton.Left)
        {
            return;
        }

        if (ButtonAt(at.Column) is { } chosen)
        {
            Request(chosen);
            e.Handled = true;
        }
    }
}
