namespace ShojiTty.Terminal;

/// <summary>A size in character cells.</summary>
/// <param name="Width">Columns.</param>
/// <param name="Height">Rows.</param>
public readonly record struct TerminalSize(int Width, int Height);

/// <summary>A 0-based cell position.</summary>
/// <param name="Row">Row, 0 at the top.</param>
/// <param name="Column">Column, 0 at the left.</param>
public readonly record struct CellPosition(int Row, int Column);

/// <summary>
/// PwrZTree's model of what the terminal has received. A transaction works on
/// a copy; the terminal's model is replaced by that copy only when the
/// frame is sent, so it always matches what was actually sent.
/// </summary>
internal sealed class TerminalState
{
    public TerminalSize Size { get; set; }

    public int Row { get; set; }

    public int Column { get; set; }

    /// <summary>
    /// Row/Column are known to match the terminal. False until an explicit
    /// positioning (move, home, verify): where the cursor is when a program
    /// starts is not something the model can assume.
    /// </summary>
    public bool CursorKnown { get; set; }

    /// <summary>
    /// A character was written in the last column: the cursor stays there and
    /// the next printable character wraps (and scrolls at the bottom margin).
    /// </summary>
    public bool PendingWrap { get; set; }

    public bool CursorVisible { get; set; } = true;

    public TextAttributes Attributes { get; set; } = TextAttributes.Defaults;

    /// <summary>The active OSC 8 link, or null. Like colours, it is state, not markup.</summary>
    public Hyperlink? Link { get; set; }

    /// <summary>Scrolling region rows (inclusive, 0-based); null = the whole screen.</summary>
    public int? ScrollTop { get; set; }

    public int? ScrollBottom { get; set; }

    public bool AlternateScreen { get; set; }

    public MouseTracking? Mouse { get; set; }

    public int RegionTop => ScrollTop ?? 0;

    public int RegionBottom => ScrollBottom ?? Size.Height - 1;

    public TerminalState Clone() => (TerminalState)MemberwiseClone();

    /// <summary>The model's effect of a line feed: scroll at the bottom margin, otherwise move down.</summary>
    public void LineFeed()
    {
        PendingWrap = false;
        if (Row == RegionBottom)
        {
            return; // the region scrolls; the cursor stays on its bottom row
        }

        if (Row < Size.Height - 1)
        {
            Row++;
        }
    }
}
