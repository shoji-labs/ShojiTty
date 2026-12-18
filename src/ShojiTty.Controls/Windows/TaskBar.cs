using ShojiTty.Terminal;

namespace ShojiTty.Controls;

/// <summary>Where the taskbar sits (CLAUDE.md, "Windows and the taskbar").</summary>
public enum TaskBarPosition
{
    /// <summary>Across the top, entries on the left and the clock on the right (macOS menu bar). The default.</summary>
    Top,

    /// <summary>At the bottom, entries centred (macOS Dock).</summary>
    BottomCenter,

    /// <summary>At the bottom, entries on the right (Windows 7).</summary>
    BottomRight,

    /// <summary>At the bottom, entries on the left and the clock on the right (tmux's status line).</summary>
    BottomLeft,
}

/// <summary>
/// One thing on the taskbar: a window, a job, a logged drive. Its light
/// shows its state in the colours of OSC 9;4 (running, failed red, warnings
/// orange, done green); a known percent shows as an eighths bar.
/// </summary>
public sealed class TaskBarEntry
{
    /// <summary>An entry titled <paramref name="title"/>.</summary>
    public TaskBarEntry(string title) => Title = title ?? throw new ArgumentNullException(nameof(title));

    /// <summary>What it is.</summary>
    public string Title { get; set; }

    /// <summary>Its state: hidden (a window, nothing running), running, failed, warnings, unknown progress.</summary>
    public ProgressState State { get; set; }

    /// <summary>Percent done when known (0–100), else null.</summary>
    public int? Percent { get; set; }

    /// <summary>A window that is minimised: shown dimmed.</summary>
    public bool IsMinimised { get; set; }

    /// <summary>Finished, its result kept until acknowledged (green done, red failed, orange warnings).</summary>
    public bool IsFinished { get; set; }

    /// <summary>
    /// When set, the entry opens this menu (for example a logged drive's
    /// running jobs, each with its own progress and state) instead of raising
    /// <see cref="TaskBar.Activated"/>.
    /// </summary>
    public Func<IReadOnlyList<MenuItem>>? Menu { get; set; }

    /// <summary>Anything the host keeps with it (its window, its job).</summary>
    public object? Tag { get; set; }
}

/// <summary>An entry chosen.</summary>
public sealed class TaskBarEntryEventArgs(TaskBarEntry entry) : EventArgs
{
    /// <summary>The entry.</summary>
    public TaskBarEntry Entry { get; } = entry;
}

/// <summary>
/// The bar of what is open and what runs (windows, terminal panes, jobs,
/// logged drives), macOS style by default. One row; the host places it at
/// the top or the bottom and sets <see cref="Position"/>, which decides how
/// entries are aligned. Clicking an entry activates it, or opens its menu.
/// </summary>
public sealed class TaskBar : Element
{
    private readonly List<(int Start, int End, TaskBarEntry Entry)> _hits = [];

    /// <summary>A taskbar; its clicks are its own.</summary>
    public TaskBar() => Click += OnClick;

    /// <summary>Where it sits, which decides the alignment.</summary>
    public TaskBarPosition Position { get; set; } = TaskBarPosition.Top;

    /// <summary>The entries, in order.</summary>
    public IList<TaskBarEntry> Entries { get; } = new List<TaskBarEntry>();

    /// <summary>Text on the left, before the entries (tmux's <c>[session]</c>).</summary>
    public string Left { get; set; } = string.Empty;

    /// <summary>Text on the right (the clock), shown when there is room.</summary>
    public string Right { get; set; } = string.Empty;

    /// <summary>
    /// A message shown across the whole bar in place of its labels and
    /// entries (tmux's display-message), until set back to null or empty.
    /// </summary>
    public string? Message { get; set; }

    /// <summary>The message (tmux's message-style: black on yellow).</summary>
    public Style MessageStyle { get; set; } = Style.Colors(Color.Black, Color.Yellow);

    /// <summary>The bar.</summary>
    public Style BarStyle { get => _barStyle ?? Theme.TaskBar; set => _barStyle = value; }

    private Style? _barStyle;

    /// <summary>A minimised window's entry.</summary>
    public Style DimStyle { get => _dimStyle ?? Theme.TaskBarDim; set => _dimStyle = value; }

    private Style? _dimStyle;

    /// <summary>The light of a window or an idle entry: by default the bar's text colour (white vanished on a light bar).</summary>
    public Color IdleLight { get => _idleLight ?? BarStyle.Foreground ?? Color.White; set => _idleLight = value; }

    private Color? _idleLight;

    /// <summary>The light of running work.</summary>
    public Color RunningLight { get; set; } = Color.BrightCyan;

    /// <summary>The light of finished, successful work.</summary>
    public Color DoneLight { get; set; } = Color.BrightGreen;

    /// <summary>The light of failed work.</summary>
    public Color ErrorLight { get; set; } = Color.BrightRed;

    /// <summary>The light of work finished with warnings.</summary>
    public Color WarningLight { get; set; } = Color.BrightYellow;

    /// <summary>An entry without a menu was clicked.</summary>
    public event EventHandler<TaskBarEntryEventArgs>? Activated;

    /// <summary>The colour of an entry's light.</summary>
    public Color LightOf(TaskBarEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.State switch
        {
            ProgressState.Error => ErrorLight,
            ProgressState.Warning => WarningLight,
            ProgressState.Normal or ProgressState.Indeterminate when entry.IsFinished => DoneLight,
            ProgressState.Normal or ProgressState.Indeterminate => RunningLight,
            _ => IdleLight,
        };
    }

    /// <summary>
    /// What an entry shows: its light, its title, its progress (an eighths
    /// bar, or "…" when unknown), a "▾" when it has a menu.
    /// </summary>
    public static string TextOf(TaskBarEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var progress = entry is { IsFinished: false, Percent: { } percent }
            ? " " + Eighths(percent)
            : entry is { IsFinished: false, State: ProgressState.Indeterminate } ? " …" : string.Empty;
        return $" ● {entry.Title}{progress}{(entry.Menu is null ? string.Empty : " ▾")} ";
    }

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        _hits.Clear();
        if (canvas.Height == 0 || canvas.Width == 0)
        {
            return;
        }

        if (!string.IsNullOrEmpty(Message))
        {
            canvas.Fill(new Rect(0, 0, 1, canvas.Width), ' ', MessageStyle);
            canvas.Write(0, 0, Message, MessageStyle);
            return;
        }

        canvas.Fill(new Rect(0, 0, 1, canvas.Width), ' ', BarStyle);
        var left = canvas.Write(0, 0, Left, BarStyle);
        var right = Right.Length > 0 ? " " + Right + " " : string.Empty;
        var rightWidth = TextCells.Width(right);
        var widths = Entries.Select(e => TextCells.Width(TextOf(e))).ToList();
        var total = widths.Sum();
        var room = canvas.Width - rightWidth;
        var column = Position switch
        {
            TaskBarPosition.BottomCenter => Math.Max(left, (canvas.Width - total) / 2),
            TaskBarPosition.BottomRight => Math.Max(left, room - total),
            _ => left,
        };

        for (var i = 0; i < Entries.Count && column < canvas.Width; i++)
        {
            var entry = Entries[i];
            var style = entry.IsMinimised ? DimStyle : BarStyle;
            var text = TextOf(entry);
            var start = column;
            canvas.Write(0, column, " ", style);
            canvas.Write(0, column + 1, "●", new Style { Foreground = LightOf(entry), Background = BarStyle.Background });
            column = canvas.Write(0, column + 2, text[2..], style);
            _hits.Add((start, column, entry));
        }

        if (right.Length > 0 && column <= canvas.Width - rightWidth)
        {
            canvas.Write(0, canvas.Width - rightWidth, right, BarStyle);
        }
    }

    private static string Eighths(int percent) =>
        "▁▂▃▄▅▆▇█"[Math.Clamp(percent, 0, 100) * 7 / 100].ToString();

    private void OnClick(object? sender, ClickEventArgs e)
    {
        var at = e.PositionIn(this);
        foreach (var (start, end, entry) in _hits)
        {
            if (at.Column >= start && at.Column < end)
            {
                if (entry.Menu is { } menu && Screen is { } screen)
                {
                    // Under the entry at the top, above it at the bottom.
                    var items = menu();
                    var row = Position == TaskBarPosition.Top ? e.Row + 1 : Math.Max(0, e.Row - items.Count - 2);
                    new ContextMenu(items).Show(screen, row, ScreenBounds.Column + start);
                }
                else
                {
                    Activated?.Invoke(this, new TaskBarEntryEventArgs(entry));
                }

                e.Handled = true;
                return;
            }
        }
    }
}
