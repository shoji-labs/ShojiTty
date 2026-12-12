using ShojiTty.Terminal;

namespace ShojiTty.Controls;

/// <summary>
/// A one-line prompt drawn inside another view (the viewer's "Search for:"):
/// its text, the cursor, plain editing keys, and Up/Down through
/// <see cref="History"/>, which the host supplies and records what is
/// accepted in (PowerShell's history, or one of PwrZTree's own lists).
/// Enter and Esc are the owner's.
/// </summary>
public sealed class LineEditor(string label, string text = "")
{
    private int _back = -1; // the history entry shown: -1 is the line being typed
    private string _typed = text;
    private bool _replace;

    /// <summary>What is asked (<c>Search for:</c>).</summary>
    public string Label { get; } = label;

    /// <summary>The line.</summary>
    public string Text { get; private set; } = text;

    /// <summary>The cursor: the index in <see cref="Text"/> it is before.</summary>
    public int Cursor { get; private set; } = text.Length;

    /// <summary>Earlier lines, newest first.</summary>
    public IReadOnlyList<string> History { get; set; } = []; // a host reading it off the UI thread sets it once read

    /// <summary>
    /// The line is a proposal (ZTW's rename prompt offers the current name):
    /// shown selected, the first character typed replaces it; any other key
    /// keeps it for editing.
    /// </summary>
    public bool ReplaceOnType
    {
        get => _replace;
        init => _replace = value && Text.Length > 0;
    }

    /// <summary>Edits the line with <paramref name="key"/>; false for keys it has no use for (Enter, Esc...).</summary>
    public bool Handle(KeyInput key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var replace = _replace;
        _replace = false;
        switch (key.Key)
        {
            case KeyCode.Character when (key.Modifiers & (KeyModifiers.Control | KeyModifiers.Alt)) == 0 && replace:
                Set(key.Character.ToString(), 1);
                return true;
            case KeyCode.Character when (key.Modifiers & (KeyModifiers.Control | KeyModifiers.Alt)) == 0:
                Set(Text.Insert(Cursor, key.Character.ToString()), Cursor + 1);
                return true;
            case KeyCode.Backspace when Cursor > 0:
                Set(Text.Remove(Cursor - 1, 1), Cursor - 1);
                return true;
            case KeyCode.Delete when Cursor < Text.Length:
                Set(Text.Remove(Cursor, 1), Cursor);
                return true;
            case KeyCode.Backspace or KeyCode.Delete:
                return true;
            case KeyCode.Left:
                Cursor = Math.Max(0, Cursor - 1);
                return true;
            case KeyCode.Right:
                Cursor = Math.Min(Text.Length, Cursor + 1);
                return true;
            case KeyCode.Home:
                Cursor = 0;
                return true;
            case KeyCode.End:
                Cursor = Text.Length;
                return true;
            case KeyCode.Up:
                Recall(_back + 1);
                return true;
            case KeyCode.Down:
                Recall(_back - 1);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Replaces <paramref name="length"/> characters from <paramref name="start"/> with <paramref name="text"/> (a completion); the cursor goes after it.</summary>
    public void Replace(int start, int length, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        start = Math.Clamp(start, 0, Text.Length);
        length = Math.Clamp(length, 0, Text.Length - start);
        Set(Text.Remove(start, length).Insert(start, text), start + text.Length);
    }

    /// <summary>Draws the prompt on <paramref name="row"/> of <paramref name="canvas"/>, the cursor as an inverted cell.</summary>
    public void Render(Canvas canvas, int row, Style label, Style text, Style cursor)
    {
        canvas.Fill(new Rect(row, 0, 1, canvas.Width), ' ', text);
        var column = canvas.Write(row, 0, Label + " ", label);
        var room = canvas.Width - column - 1;
        if (room <= 0)
        {
            return;
        }

        // The cursor stays in view: the line scrolls under it.
        var first = Math.Max(0, Cursor - room + 1);
        var shown = Text[first..];
        canvas.Write(row, column, TextCells.Truncate(shown, room, string.Empty), _replace ? cursor : text); // a proposal shows selected
        if (_replace)
        {
            return;
        }

        var under = Cursor < Text.Length ? Text[Cursor].ToString() : " ";
        canvas.Write(row, column + TextCells.Width(Text[first..Cursor]), under, cursor);
    }

    private void Set(string value, int cursor)
    {
        _replace = false; // edited: no longer a proposal
        Text = value;
        Cursor = cursor;
        _typed = value;
        _back = -1;
    }

    private void Recall(int back)
    {
        if (back < -1 || back >= History.Count)
        {
            return;
        }

        _back = back;
        Text = back == -1 ? _typed : History[back];
        Cursor = Text.Length;
    }
}
