using ShojiTty.Controls;
using ShojiTty.Terminal;

namespace ShojiTty.Hosting;

/// <summary>
/// The keys of a pane's copy mode (<see cref="RelayedProgram.CopyMode"/>), as
/// tmux's vi copy mode has them, with the arrows and page keys too.
/// </summary>
public static class CopyModeCommands
{
    /// <summary>The cursor up a row; at the top, the history scrolls back a row.</summary>
    public static RoutedCommand Up { get; } = new("{↑ k} Up", "The cursor up a row, scrolling back at the top", new KeyInput(KeyCode.Up), new KeyInput(KeyCode.Character, 'k'));

    /// <summary>The cursor down a row; at the bottom, the history scrolls forward a row.</summary>
    public static RoutedCommand Down { get; } = new("{↓ j} Down", "The cursor down a row, scrolling forward at the bottom", new KeyInput(KeyCode.Down), new KeyInput(KeyCode.Character, 'j'));

    /// <summary>The cursor left a column.</summary>
    public static RoutedCommand Left { get; } = new("{← h} Left", "The cursor left a column", new KeyInput(KeyCode.Left), new KeyInput(KeyCode.Character, 'h'));

    /// <summary>The cursor right a column.</summary>
    public static RoutedCommand Right { get; } = new("{→ l} Right", "The cursor right a column", new KeyInput(KeyCode.Right), new KeyInput(KeyCode.Character, 'l'));

    /// <summary>The cursor to the start of its line.</summary>
    public static RoutedCommand LineStart { get; } = new("{Home 0} Line start", "The cursor to the start of the line", new KeyInput(KeyCode.Home), new KeyInput(KeyCode.Character, '0'));

    /// <summary>The cursor to the last character of its line.</summary>
    public static RoutedCommand LineEnd { get; } = new("{End $} Line end", "The cursor to the end of the line's text", new KeyInput(KeyCode.End), new KeyInput(KeyCode.Character, '$'));

    /// <summary>A screenful back.</summary>
    public static RoutedCommand PageUp { get; } = new("{PgUp} Page up", "A screenful back through the history", new KeyInput(KeyCode.PageUp), new KeyInput(KeyCode.Character, 'u', KeyModifiers.Control));

    /// <summary>A screenful forward.</summary>
    public static RoutedCommand PageDown { get; } = new("{PgDn} Page down", "A screenful forward", new KeyInput(KeyCode.PageDown), new KeyInput(KeyCode.Character, 'd', KeyModifiers.Control));

    /// <summary>The start of the history's first row.</summary>
    public static RoutedCommand Top { get; } = new("{g} Top", "The start of the history's first row", new KeyInput(KeyCode.Character, 'g'));

    /// <summary>The last row of the screen.</summary>
    public static RoutedCommand Bottom { get; } = new("{G} Bottom", "The last row of the screen as it is now", new KeyInput(KeyCode.Character, 'G'));

    /// <summary>The start of the next word, on this line or the ones after it.</summary>
    public static RoutedCommand WordNext { get; } = new("{w} Next word", "The cursor to the start of the next word", new KeyInput(KeyCode.Character, 'w'));

    /// <summary>The start of this word, or of the one before it.</summary>
    public static RoutedCommand WordBack { get; } = new("{b} Word back", "The cursor to the start of the word, or of the one before", new KeyInput(KeyCode.Character, 'b'));

    /// <summary>The end of this word, or of the next one.</summary>
    public static RoutedCommand WordEnd { get; } = new("{e} Word end", "The cursor to the end of the word, or of the next one", new KeyInput(KeyCode.Character, 'e'));

    /// <summary>Asks for text and goes to where it next appears, down from the cursor.</summary>
    public static RoutedCommand SearchDown { get; } = new("{/} Search down", "Type text, then Enter: the cursor goes to where it next appears", new KeyInput(KeyCode.Character, '/'));

    /// <summary>Asks for text and goes to where it last appeared, up from the cursor.</summary>
    public static RoutedCommand SearchUp { get; } = new("{?} Search up", "Type text, then Enter: the cursor goes to where it appeared before", new KeyInput(KeyCode.Character, '?'));

    /// <summary>The search again, the way it went.</summary>
    public static RoutedCommand SearchAgain { get; } = new("{n} Next match", "The search again, the way it went", new KeyInput(KeyCode.Character, 'n'));

    /// <summary>The search again, the other way.</summary>
    public static RoutedCommand SearchReverse { get; } = new("{N} Previous match", "The search again, the other way", new KeyInput(KeyCode.Character, 'N'));

    /// <summary>The selection starts at the cursor; moving the cursor stretches it.</summary>
    public static RoutedCommand Select { get; } = new("{Space v} Select", "Starts the selection at the cursor", new KeyInput(KeyCode.Character, ' '), new KeyInput(KeyCode.Character, 'v'));

    /// <summary>The selection as lines, or as a rectangle.</summary>
    public static RoutedCommand Rectangle { get; } = new("{r Ctrl+V} Rectangle", "Selects a rectangle rather than lines, or lines again", new KeyInput(KeyCode.Character, 'r'), new KeyInput(KeyCode.Character, 'v', KeyModifiers.Control));

    /// <summary>Copies the selection to the clipboard and leaves copy mode.</summary>
    public static RoutedCommand Copy { get; } = new("{Enter y} Copy", "Copies the selection and leaves copy mode", new KeyInput(KeyCode.Enter), new KeyInput(KeyCode.Character, 'y'));

    /// <summary>Drops the selection, staying in copy mode.</summary>
    public static RoutedCommand ClearSelection { get; } = new("{Esc} Clear", "Drops the selection; with none, leaves copy mode", new KeyInput(KeyCode.Escape));

    /// <summary>Leaves copy mode: the pane shows the program as it is now.</summary>
    public static RoutedCommand Leave { get; } = new("{q Esc} Leave", "Leaves copy mode", new KeyInput(KeyCode.Character, 'q'), new KeyInput(KeyCode.Escape));

    /// <summary>Every copy-mode command, for a list of keys.</summary>
    public static IReadOnlyList<RoutedCommand> All { get; } =
        [Up, Down, Left, Right, LineStart, LineEnd, WordNext, WordBack, WordEnd, PageUp, PageDown, Top, Bottom, SearchDown, SearchUp, SearchAgain, SearchReverse, Select, Rectangle, Copy, ClearSelection, Leave];
}
