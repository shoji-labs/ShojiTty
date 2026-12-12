using ShojiTty.Terminal;

namespace ShojiTty.Controls;

/// <summary>Which labels a pane's chrome shows.</summary>
[Flags]
public enum PaneLabels
{
    /// <summary>None.</summary>
    None = 0,

    /// <summary>What runs (the program's own title when it sets one).</summary>
    Title = 1,

    /// <summary>"focused", or how to focus it (its prefix key).</summary>
    Focus = 2,

    /// <summary>The program's progress (OSC 9;4): a bar, or "working".</summary>
    Progress = 4,

    /// <summary>All of them.</summary>
    All = Title | Focus | Progress,
}

/// <summary>The characters of a frame: corners, sides, and the brackets around a label on it.</summary>
public sealed record FrameGlyphs(
    char TopLeft, char TopRight, char BottomLeft, char BottomRight, char Horizontal, char Vertical, char LabelOpen, char LabelClose)
{
    /// <summary><c>┌─┐ │ ┤label├</c>.</summary>
    public static FrameGlyphs Light { get; } = new('┌', '┐', '└', '┘', '─', '│', '┤', '├');

    /// <summary><c>╭─╮ │ ┤label├</c>.</summary>
    public static FrameGlyphs Rounded { get; } = new('╭', '╮', '╰', '╯', '─', '│', '┤', '├');

    /// <summary><c>╔═╗ ║ ╡label╞</c>.</summary>
    public static FrameGlyphs DoubleLine { get; } = new('╔', '╗', '╚', '╝', '═', '║', '╡', '╞');

    /// <summary><c>┏━┓ ┃ ┫label┣</c>.</summary>
    public static FrameGlyphs Heavy { get; } = new('┏', '┓', '┗', '┛', '━', '┃', '┫', '┣');

    /// <summary><c>+-+ | [label]</c>, for fonts without box drawing.</summary>
    public static FrameGlyphs Ascii { get; } = new('+', '+', '+', '+', '-', '|', '[', ']');
}

/// <summary>
/// What surrounds a program in a <see cref="TerminalPane"/>: where its
/// interior is, and what is drawn around it (user, 2026-10-28: "users of
/// the framework need options to customize the chrome around the app").
/// The built-in ones are <see cref="Frame"/>, <see cref="TitleBar"/> and
/// <see cref="None"/>; an application can make its own by deriving from this.
/// </summary>
/// <remarks>
/// The pane reserves the interior, so the renderer never draws there (the
/// program does); a chrome draws only outside it. The labels' helpers
/// (<see cref="DrawLabels"/>) are here for chromes of one's own.
/// </remarks>
public abstract class PaneChrome
{
    /// <summary>A box all round, the labels on its top border.</summary>
    public static PaneChrome Frame { get; } = new FrameChrome();

    /// <summary>One line on top, the interior full width (as a console's is).</summary>
    public static PaneChrome TitleBar { get; } = new TitleBarChrome();

    /// <summary>Nothing: the program has all of the pane (inside a <see cref="Window"/>, whose title bar is its chrome, or full screen).</summary>
    public static PaneChrome None { get; } = new NoChrome();

    /// <summary>Where the program draws, relative to a pane of <paramref name="size"/>; empty when it does not fit.</summary>
    public abstract Rect InteriorOf(Size size);

    /// <summary>Draws the chrome of <paramref name="pane"/> around its interior.</summary>
    public abstract void Render(Canvas canvas, TerminalPane pane);

    /// <summary>A minimised pane: one line saying what runs, its progress, and how to get it back.</summary>
    public virtual void RenderMinimised(Canvas canvas, TerminalPane pane)
    {
        ArgumentNullException.ThrowIfNull(pane);
        canvas.Fill(new Rect(0, 0, 1, canvas.Width), ' ', pane.FrameStyle);
        var column = canvas.Write(0, 0, "▸ ", pane.FrameStyle);
        column = canvas.Write(0, column, pane.Title, pane.TitleStyle);
        column = canvas.Write(0, column, " · running", pane.FrameStyle);
        if (pane.Progress != ProgressState.Hidden)
        {
            column = canvas.Write(0, column, " · ", pane.FrameStyle);
            column = DrawLabel(canvas, 0, column, ProgressLabel(pane), pane.ProgressPercent);
        }

        canvas.Write(0, column, $" · {pane.PrefixLabel} m to restore", pane.FrameStyle);
    }

    /// <summary>
    /// The right-hand labels of <paramref name="pane"/> on <paramref name="row"/>,
    /// ending at <paramref name="end"/> (exclusive), each between
    /// <paramref name="glyphs"/>' brackets; returns the column where they start.
    /// </summary>
    protected static int DrawLabels(Canvas canvas, int row, int end, TerminalPane pane, PaneLabels labels, FrameGlyphs glyphs)
    {
        ArgumentNullException.ThrowIfNull(pane);
        ArgumentNullException.ThrowIfNull(glyphs);
        var shown = new List<(string Text, Style Style, bool IsBar)>();
        if (labels.HasFlag(PaneLabels.Focus))
        {
            shown.Add((pane.IsFocused ? " focused " : $" {pane.PrefixLabel} to focus ", pane.IsFocused ? pane.ActiveStyle : pane.FrameStyle, false));
        }

        if (labels.HasFlag(PaneLabels.Progress) && pane.Progress != ProgressState.Hidden)
        {
            var (text, style, isBar) = ProgressLabel(pane);
            shown.Add((text + " ", style, isBar));
        }

        if (shown.Count == 0)
        {
            return end;
        }

        var start = Math.Max(0, end - 2 - shown.Sum(l => TextCells.Width(l.Text)));
        var column = canvas.Write(row, start, glyphs.LabelOpen.ToString(), pane.FrameStyle);
        foreach (var label in shown)
        {
            column = DrawLabel(canvas, row, column, label, pane.ProgressPercent);
        }

        canvas.Write(row, column, glyphs.LabelClose.ToString(), pane.FrameStyle);
        return start;
    }

    /// <summary>
    /// The title of <paramref name="pane"/> on <paramref name="row"/> from
    /// <paramref name="column"/>, between brackets, in at most <paramref name="room"/> cells.
    /// </summary>
    protected static void DrawTitle(Canvas canvas, int row, int column, int room, TerminalPane pane, FrameGlyphs glyphs)
    {
        ArgumentNullException.ThrowIfNull(pane);
        ArgumentNullException.ThrowIfNull(glyphs);
        const int brackets = 2;
        if (room - brackets <= 0 || pane.Title.Length == 0)
        {
            return;
        }

        var end = canvas.Write(row, column, glyphs.LabelOpen.ToString(), pane.FrameStyle);
        end = canvas.Write(row, end, TextCells.Truncate(" " + pane.Title + " ", room - brackets), pane.TitleStyle);
        canvas.Write(row, end, glyphs.LabelClose.ToString(), pane.FrameStyle);
    }

    // The progress label: "⠿ working" without a percent; with one, the room a
    // ProgressBar takes, which DrawLabel draws there.
    private static (string Text, Style Style, bool IsBar) ProgressLabel(TerminalPane pane) =>
        pane.Progress == ProgressState.Indeterminate
            ? ("⠿ working", pane.ActiveStyle, false)
            : (new string(' ', ProgressBar.Width), pane.Progress switch
            {
                ProgressState.Error => pane.ErrorStyle,
                ProgressState.Warning => pane.WarningStyle,
                _ => pane.ActiveStyle,
            }, true);

    // A label at `column`: the progress one as a ProgressBar, any other as its text; returns the column after it.
    private static int DrawLabel(Canvas canvas, int row, int column, (string Text, Style Style, bool IsBar) label, int percent)
    {
        if (!label.IsBar)
        {
            return canvas.Write(row, column, label.Text, label.Style);
        }

        var end = ProgressBar.Draw(canvas, row, column, percent, label.Style);
        return canvas.Write(row, end, label.Text[ProgressBar.Width..], label.Style);
    }
}

/// <summary>A box all round the program, the labels on its top border.</summary>
public sealed class FrameChrome : PaneChrome
{
    /// <summary>The box's characters.</summary>
    public FrameGlyphs Glyphs { get; init; } = FrameGlyphs.Light;

    /// <summary>The labels on the top border.</summary>
    public PaneLabels Labels { get; init; } = PaneLabels.All;

    /// <inheritdoc/>
    public override Rect InteriorOf(Size size) =>
        size.Height < 3 || size.Width < 3 ? default : new Rect(1, 1, size.Height - 2, size.Width - 2);

    /// <inheritdoc/>
    public override void Render(Canvas canvas, TerminalPane pane)
    {
        ArgumentNullException.ThrowIfNull(pane);
        var (w, h) = (canvas.Width, canvas.Height);
        var style = pane.FrameStyle;
        canvas.Fill(new Rect(0, 0, 1, w), Glyphs.Horizontal, style);
        canvas.Fill(new Rect(h - 1, 0, 1, w), Glyphs.Horizontal, style);
        canvas.Fill(new Rect(1, 0, h - 2, 1), Glyphs.Vertical, style);
        canvas.Fill(new Rect(1, w - 1, h - 2, 1), Glyphs.Vertical, style);
        canvas.Write(0, 0, Glyphs.TopLeft.ToString(), style);
        canvas.Write(0, w - 1, Glyphs.TopRight.ToString(), style);
        canvas.Write(h - 1, 0, Glyphs.BottomLeft.ToString(), style);
        canvas.Write(h - 1, w - 1, Glyphs.BottomRight.ToString(), style);

        // The state on the right, the title in what is left.
        const int titleColumn = 2, gap = 2;
        var labels = DrawLabels(canvas, 0, w - 1, pane, Labels, Glyphs);
        if (Labels.HasFlag(PaneLabels.Title))
        {
            DrawTitle(canvas, 0, titleColumn, labels - titleColumn - gap, pane, Glyphs);
        }
    }
}

/// <summary>One line on top (the title, the state on the right), the program below it, full width.</summary>
public sealed class TitleBarChrome : PaneChrome
{
    /// <summary>The line's characters (its horizontal and label brackets).</summary>
    public FrameGlyphs Glyphs { get; init; } = FrameGlyphs.Light;

    /// <summary>The labels on the line.</summary>
    public PaneLabels Labels { get; init; } = PaneLabels.All;

    /// <inheritdoc/>
    public override Rect InteriorOf(Size size) => size.Height < 2 ? default : new Rect(1, 0, size.Height - 1, size.Width);

    /// <inheritdoc/>
    public override void Render(Canvas canvas, TerminalPane pane)
    {
        ArgumentNullException.ThrowIfNull(pane);
        const int titleColumn = 1, gap = 3;
        canvas.Fill(new Rect(0, 0, 1, canvas.Width), Glyphs.Horizontal, pane.FrameStyle);
        var labels = DrawLabels(canvas, 0, canvas.Width, pane, Labels, Glyphs);
        if (Labels.HasFlag(PaneLabels.Title))
        {
            DrawTitle(canvas, 0, titleColumn, labels - titleColumn - gap, pane, Glyphs);
        }
    }
}

/// <summary>No chrome: the program has all of the pane.</summary>
public sealed class NoChrome : PaneChrome
{
    /// <inheritdoc/>
    public override Rect InteriorOf(Size size) => new(0, 0, size.Height, size.Width);

    /// <inheritdoc/>
    public override void Render(Canvas canvas, TerminalPane pane)
    {
    }
}
