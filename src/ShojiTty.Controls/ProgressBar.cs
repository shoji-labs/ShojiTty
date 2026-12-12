using System.Globalization;
using ShojiTty.Terminal;

namespace ShojiTty.Controls;

/// <summary>
/// A job's progress as a bar of a fixed width with its percent inside,
/// <c>[███ 25%     ]</c>, drawn with colours: the filled part is the bar's
/// colour as a background (the style inverted), so the percent blends with
/// it, dark on the fill and light past it, as a progress bar does; the cell
/// where the fill ends is an eighth block. The percent sits at a fixed place
/// (right-aligned in four cells) and the bar goes first on a line, so
/// neither moves while the job runs (user, 2026-10-28: the percent moved
/// back and forth because the text after it grew and shrank). As an element
/// it draws its <see cref="Percent"/>; a view that shows one inline (a
/// status line, a menu item) calls <see cref="Draw"/>.
/// </summary>
public sealed class ProgressBar : Element
{
    /// <summary>The cells between the brackets.</summary>
    public const int Inside = 12;

    /// <summary>The whole bar's width, brackets included.</summary>
    public const int Width = Inside + 2;

    private const string Eighths = "▏▎▍▌▋▊▉";
    private const int PercentCells = 4; // "100%"
    private const int PercentAt = (Inside - PercentCells) / 2;

    private Style? _style;

    /// <summary>How far, 0 to 100 (clamped).</summary>
    public int Percent { get; set; }

    /// <summary>Its colours: the foreground is the bar's; the theme's Running colour unless set.</summary>
    public Style Style { get => _style ?? Theme.On(Theme.Running, Theme.Frame); set => _style = value; }

    /// <summary>
    /// Draws the bar for <paramref name="percent"/> (0 to 100, clamped) at
    /// <paramref name="row"/>, <paramref name="column"/>, in
    /// <paramref name="style"/> (its foreground the bar's colour), cut at the
    /// canvas's edge; returns the column after it.
    /// </summary>
    public static int Draw(Canvas canvas, int row, int column, int percent, Style style)
    {
        var share = Math.Clamp(percent, 0, 100);
        var eighths = share * Inside * 8 / 100; // the fill, in eighths of a cell
        var filled = style with { Inverse = !(style.Inverse ?? false) };
        var number = (share.ToString(CultureInfo.CurrentCulture) + "%").PadLeft(PercentCells);
        var at = canvas.Write(row, column, "[", style);
        for (var i = 0; i < Inside; i++)
        {
            var part = Math.Clamp(eighths - (i * 8), 0, 8); // this cell's fill, in eighths
            var digit = i - PercentAt is >= 0 and < PercentCells ? number[i - PercentAt] : (char?)null;
            var (text, cell) = digit is { } c
                ? (c.ToString(), part >= 4 ? filled : style) // the percent: on the fill where the cell is mostly filled
                : part == 8 ? (" ", filled)
                : part > 0 ? (Eighths[part - 1].ToString(), style)
                : (" ", style);
            at = canvas.Write(row, at, text, cell);
        }

        return canvas.Write(row, at, "]", style);
    }

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        canvas.Clear(Theme.Background);
        Draw(canvas, 0, 0, Percent, Style);
    }
}
