using System.Text;

namespace ShojiTty.Terminal;

/// <summary>
/// One row of styled text that someone else produced (a <c>prompt</c>
/// function, oh-my-posh), reduced to printable text and SGR colours.
/// </summary>
/// <remarks>
/// <para>
/// Its width is never measured: such text is long in characters and short on
/// screen, and the terminal's idea of its icons' widths is the only one that
/// counts. It is drawn as an overlay (<see cref="Canvas.Overlay"/>): the
/// renderer writes it with auto-wrap off and then repaints the rest of the
/// row from the overlay's clip edge, so nothing it draws survives past it.
/// </para>
/// <para>
/// Equality is by content, so a cache can tell whether a folder's text
/// changed.
/// </para>
/// </remarks>
public sealed class ForeignText : IEquatable<ForeignText>
{
    private ForeignText(string sequence)
    {
        Sequence = sequence;
        PlainText = Vt.StripSgr(sequence);
    }

    /// <summary>Nothing to show.</summary>
    public static ForeignText Empty { get; } = new(string.Empty);

    /// <summary>What it shows, without colours (for comparisons and diagnostics; never for widths).</summary>
    public string PlainText { get; }

    /// <summary>Shows nothing but blanks.</summary>
    public bool IsBlank => string.IsNullOrWhiteSpace(PlainText);

    /// <summary>The sanitized text and SGR sequences, as sent to the terminal.</summary>
    internal string Sequence { get; }

    /// <summary>
    /// Sanitizes raw terminal output: keeps text and SGR, drops every other
    /// sequence and control, and keeps only the first line with visible text.
    /// </summary>
    public static ForeignText FromVt(string raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        var sequence = Vt.SanitizeForeign(raw);
        return sequence.Length == 0 ? Empty : new ForeignText(sequence);
    }

    /// <summary>
    /// Text that someone else formatted for a terminal (a format view's value
    /// with colours, icons and a hyperlink) as plain text: every line's text,
    /// joined by spaces, without any escape sequence; and the target of its
    /// first hyperlink, if it has one.
    /// </summary>
    public static string Plain(string raw, out string? link)
    {
        ArgumentNullException.ThrowIfNull(raw);
        link = Vt.FirstHyperlink(raw);
        var lines = raw.Split('\n').Select(line => Vt.StripSgr(Vt.SanitizeForeign(line)).Trim()).Where(line => line.Length > 0);
        return string.Join(' ', lines);
    }

    /// <summary>
    /// One line someone else formatted for a terminal, without its escape
    /// sequences, spacing kept (a table's columns stay aligned).
    /// </summary>
    public static string WithoutEscapes(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return Vt.StripSgr(Vt.SanitizeForeign(line));
    }

    /// <summary>
    /// The words a program's whole output stream puts on screen, for finding
    /// text in it, not for drawing (cursor-forward as spaces, moves as line breaks).
    /// </summary>
    public static string ScreenWords(string stream) => Vt.ScreenWords(stream);

    /// <summary>
    /// The pieces between full SGR resets. A prompt resets at the boundaries
    /// of its segments (user, path, git, time), so these are its segments;
    /// each carries all of its own colours.
    /// </summary>
    public IReadOnlyList<ForeignText> Segments() =>
        Vt.SplitAtResets(Sequence).Select(s => new ForeignText(s)).ToList();

    /// <summary>Pieces one after the other.</summary>
    public static ForeignText Join(IEnumerable<ForeignText> pieces)
    {
        ArgumentNullException.ThrowIfNull(pieces);
        var text = new StringBuilder();
        foreach (var piece in pieces)
        {
            text.Append(piece.Sequence);
        }

        return text.Length == 0 ? Empty : new ForeignText(text.ToString());
    }

    /// <inheritdoc/>
    public bool Equals(ForeignText? other) => other is not null && string.Equals(Sequence, other.Sequence, StringComparison.Ordinal);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as ForeignText);

    /// <inheritdoc/>
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Sequence);

    /// <inheritdoc/>
    public override string ToString() => PlainText;
}
