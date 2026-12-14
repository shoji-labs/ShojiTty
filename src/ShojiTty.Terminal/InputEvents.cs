namespace ShojiTty.Terminal;

/// <summary>Keys that are not plain characters.</summary>
public enum KeyCode
{
    /// <summary>A printable character; see <see cref="KeyInput.Character"/>.</summary>
    Character,
#pragma warning disable CS1591 // The names are the documentation.
    Enter, Escape, Tab, Backspace,
    Up, Down, Left, Right, Home, End, PageUp, PageDown, Insert, Delete,
    F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12,
#pragma warning restore CS1591
}

/// <summary>Modifier keys held with a key or mouse event.</summary>
[Flags]
public enum KeyModifiers
{
    /// <summary>No modifier.</summary>
    None = 0,

    /// <summary>Shift.</summary>
    Shift = 1,

    /// <summary>Alt (Meta).</summary>
    Alt = 2,

    /// <summary>Ctrl.</summary>
    Control = 4,
}

/// <summary>What a mouse event reports.</summary>
public enum MouseAction
{
    /// <summary>A button went down.</summary>
    Press,

    /// <summary>A button went up.</summary>
    Release,

    /// <summary>The pointer moved (with drag or all-motion tracking).</summary>
    Move,

    /// <summary>The wheel turned away from the user (scroll up).</summary>
    WheelUp,

    /// <summary>The wheel turned towards the user (scroll down).</summary>
    WheelDown,
}

/// <summary>Which mouse button an event is about.</summary>
public enum MouseButton
{
    /// <summary>The primary (left) button.</summary>
    Left = 0,

    /// <summary>The middle button (wheel click).</summary>
    Middle = 1,

    /// <summary>The secondary (right) button.</summary>
    Right = 2,

    /// <summary>No button: wheel events, and motion with no button held.</summary>
    None = 3,
}

/// <summary>Something the user did: a key or a mouse event.</summary>
public abstract record InputEvent;

/// <summary>A key press.</summary>
/// <param name="Key">The key; <see cref="KeyCode.Character"/> for printable characters.</param>
/// <param name="Character">The character for <see cref="KeyCode.Character"/>; for Ctrl+letter, the letter.</param>
/// <param name="Modifiers">Modifiers held.</param>
public sealed record KeyInput(KeyCode Key, char Character = '\0', KeyModifiers Modifiers = KeyModifiers.None) : InputEvent
{
    /// <inheritdoc/>
    public override string ToString()
    {
        var mods = (Modifiers.HasFlag(KeyModifiers.Control) ? "Ctrl-" : "") +
                   (Modifiers.HasFlag(KeyModifiers.Alt) ? "Alt-" : "") +
                   (Modifiers.HasFlag(KeyModifiers.Shift) ? "Shift-" : "");
        return Key == KeyCode.Character ? $"{mods}{Character}" : $"{mods}{Key}";
    }
}

/// <summary>A mouse event (SGR-encoded reports). Coordinates are 0-based cells.</summary>
/// <param name="Action">What happened.</param>
/// <param name="Button">The button pressed or released; <see cref="MouseButton.None"/> for the wheel and for motion without a button.</param>
/// <param name="Row">Row of the pointer.</param>
/// <param name="Column">Column of the pointer.</param>
/// <param name="Modifiers">Modifiers held.</param>
public sealed record MouseInput(MouseAction Action, MouseButton Button, int Row, int Column, KeyModifiers Modifiers = KeyModifiers.None) : InputEvent;

/// <summary>What the terminal's clipboard holds, answered after it was asked for (<see cref="WriteTransaction.RequestClipboard"/>).</summary>
/// <param name="Text">The text on the clipboard.</param>
public sealed record ClipboardInput(string Text) : InputEvent;

/// <summary>An answer from the terminal to a query, before interpretation.</summary>
internal abstract record TerminalReply;

/// <summary>A control sequence: CSI [prefix] params [intermediates] final.</summary>
internal sealed record CsiReply(char? Prefix, string Parameters, string Intermediates, char Final) : TerminalReply
{
    public int[] Numbers() => Parameters.Length == 0
        ? []
        : Parameters.Split(';').Select(p => int.TryParse(p, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0).ToArray();
}

/// <summary>A device control string: DCS body ST.</summary>
internal sealed record DcsReply(string Body) : TerminalReply;

/// <summary>An operating system command: OSC body ST/BEL.</summary>
internal sealed record OscReply(string Body) : TerminalReply;
