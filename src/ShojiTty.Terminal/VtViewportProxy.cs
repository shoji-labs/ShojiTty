using System.Buffers;
using System.Globalization;
using System.Text;

namespace ShojiTty.Terminal;

/// <summary>
/// Puts a program's screen inside a rectangle of the real terminal: the
/// heart of the terminal pane (CLAUDE.md, "Terminal pane"). The program
/// (on a pseudo console of <see cref="Columns"/> × <see cref="Rows"/>)
/// believes it owns a whole screen at (1,1); the proxy maps that viewport
/// onto the pane, so the real terminal does the drawing and nothing lands
/// outside the pane's borders.
/// </summary>
/// <remarks>
/// <para>
/// No emulation of the screen: the proxy keeps no cells. It controls every
/// byte in both directions and tracks only what the mapping needs: the
/// program's cursor, its scroll margins, its graphic rendition (replayed
/// after the UI drew), and its modes.
/// </para>
/// <list type="bullet">
/// <item>Positions are rewritten as absolute moves in the pane; relative
/// moves, tabs, carriage returns and wrapping are worked out here.</item>
/// <item>Scrolling is the terminal's own, inside margins set to the
/// program's (translated) region while its output is written
/// (<see cref="Begin"/> / <see cref="End"/>).</item>
/// <item>"The whole screen" or "the whole line" (erases, the alternate
/// screen) means the pane.</item>
/// <item>Queries are answered here from the pane's geometry; modes that
/// would change the real terminal are recorded instead (mouse, focus,
/// cursor keys, title), and input is translated back
/// (<see cref="Input"/>).</item>
/// <item>Anything not understood is dropped, never passed through.</item>
/// </list>
/// <para>Not thread-safe: one writer at a time (the host's output lock).</para>
/// </remarks>
public sealed class ViewportProxy
{
    private const byte Esc = 0x1B;
    private const string Csi = "\u001b[";

    private readonly StringBuilder _sequence = new();
    private readonly List<string> _rendition = [];
    private readonly byte[] _utf8 = new byte[4];
    private IBufferWriter<byte> _console = null!;
    private IBufferWriter<byte> _replies = null!;
    private State _state;
    private int _utf8Length;
    private int _utf8Expected;
    private int _row = 1;
    private int _column = 1;
    private bool _pendingWrap;
    private int _marginTop = 1;
    private int _marginBottom;
    private bool _horizontalMarginMode;
    private int _marginLeft = 1;
    private int _marginRight;
    private bool _originMode;
    private bool _autoWrap = true;
    private char _g0 = 'B';
    private string? _link; // the program's open hyperlink (OSC 8 text), closed in End and reopened in Begin
    private Saved? _saved;
    private Saved? _alternateSaved;
    private int _mouseTracking;
    private bool _sgrMouse;
    private bool _changed;

    /// <summary>A program's viewport of <paramref name="rows"/> × <paramref name="columns"/>, drawn at 0-based <paramref name="top"/>, <paramref name="left"/> of the real terminal.</summary>
    public ViewportProxy(int top, int left, int rows, int columns) => Move(top, left, rows, columns);

    private enum State
    {
        Ground,
        Escape,
        EscapeIntermediate,
        Csi,
        CsiIgnore, // a malformed control sequence, read to its final byte and dropped
        Osc,
        OscEscape,
        Ignore,
        IgnoreEscape,
    }

    // The rest of a non-ASCII character met inside a sequence: a terminal
    // reads characters, not bytes, so the whole character is the sequence's
    // (an ESC before "…" takes all of it), never printed as stray bytes.
    private int _skipContinuation;
    private byte[]? _lastPrinted; // the character REP (CSI n b) repeats

    /// <summary>The pane's top row on the real terminal (0-based).</summary>
    public int Top { get; private set; }

    /// <summary>The pane's left column on the real terminal (0-based).</summary>
    public int Left { get; private set; }

    /// <summary>The program's (and the pane's) height.</summary>
    public int Rows { get; private set; }

    /// <summary>The program's (and the pane's) width.</summary>
    public int Columns { get; private set; }

    /// <summary>
    /// Use left/right margins (DECLRMM + DECSLRM) so the terminal scrolls only
    /// the pane's columns. Needed when the pane is narrower than the
    /// terminal; without them, scrolling a narrow pane moves its neighbours.
    /// </summary>
    public bool HorizontalMargins { get; set; } = true;

    /// <summary>Whether the program set left/right margins (DECLRMM, mode 69); they are translated like the others.</summary>
    public bool ProgramHorizontalMargins => _horizontalMarginMode;

    // The real terminal needs left/right margins for a narrow pane, or when the program set its own.
    private bool UsesHorizontalMargins => HorizontalMargins || _horizontalMarginMode;

    // The column wrapping and carriage returns stop at: the program's margins when the cursor is inside them.
    private bool InsideHorizontalMargins => _column >= _marginLeft && _column <= _marginRight;

    private int RightEdge => InsideHorizontalMargins ? _marginRight : Columns;

    private int LeftEdge => InsideHorizontalMargins ? _marginLeft : 1;

    /// <summary>The program's cursor (1-based, in its viewport).</summary>
    public (int Row, int Column) Cursor => (_row, _column);

    /// <summary>The program's cursor on the real terminal (0-based).</summary>
    public (int Row, int Column) TerminalCursor => (Top + _row - 1, Left + _column - 1);

    /// <summary>Whether the program shows its cursor (DECTCEM).</summary>
    public bool CursorVisible { get; private set; } = true;

    /// <summary>The program's cursor shape (DECSCUSR parameter; 0 = the terminal's default).</summary>
    public int CursorShape { get; private set; }

    /// <summary>The program's window title (OSC 0/2), for the pane's frame.</summary>
    public string? Title { get; private set; }

    /// <summary>The program's progress (OSC 9;4), for the pane's frame and the jobs strip.</summary>
    public ProgressState Progress { get; private set; }

    /// <summary>The percent of <see cref="Progress"/> (0–100).</summary>
    public int ProgressPercent { get; private set; }

    /// <summary>How many times the program rang the bell.</summary>
    public int Bells { get; private set; }

    /// <summary>Whether the program uses the alternate screen (inside the pane).</summary>
    public bool AlternateScreen { get; private set; }

    /// <summary>Whether the program asked for mouse reports.</summary>
    public bool WantsMouse => _mouseTracking != 0;

    /// <summary>Whether the program asked for focus reports (mode 1004).</summary>
    public bool WantsFocus { get; private set; }

    /// <summary>Cursor keys in application mode (DECCKM): <see cref="Input"/> sends <c>ESC O A</c> instead of <c>ESC [ A</c>.</summary>
    public bool ApplicationCursorKeys { get; private set; }

    /// <summary>Whether the program asked for bracketed paste (mode 2004).</summary>
    public bool BracketedPaste { get; private set; }

    /// <summary>Raised after <see cref="Output"/> when the title, progress, bell, cursor visibility or alternate screen changed.</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Places the viewport (a resize or a maximise; resize the pseudo console
    /// to match). The margins become the whole viewport; the cursor stays,
    /// clamped.
    /// </summary>
    public void Move(int top, int left, int rows, int columns)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(top);
        ArgumentOutOfRangeException.ThrowIfNegative(left);
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(columns, 1);
        (Top, Left, Rows, Columns) = (top, left, rows, columns);
        _marginTop = 1;
        _marginBottom = rows;
        _marginLeft = 1;
        _marginRight = columns;
        _row = Math.Clamp(_row, 1, rows);
        _column = Math.Clamp(_column, 1, columns);
        _pendingWrap = false;
    }

    /// <summary>
    /// Before the program's output: the real terminal takes the program's
    /// state (margins, wrap handled here, character set, rendition, cursor).
    /// </summary>
    public void Begin(IBufferWriter<byte> console)
    {
        ArgumentNullException.ThrowIfNull(console);
        _console = console;
        Emit(Csi + "?7l"); // wrapping is done here, at the pane's edge
        if (UsesHorizontalMargins)
        {
            Emit($"{Csi}?69h{Csi}{Left + _marginLeft};{Left + _marginRight}s");
        }

        Emit($"{Csi}{Top + _marginTop};{Top + _marginBottom}r");
        if (_g0 != 'B')
        {
            Emit("\u001b(" + _g0);
        }

        ReplayRendition();
        if (_link is not null)
        {
            Emit($"\u001b]{_link}\u001b\\");
        }

        MoveCursor();
    }

    /// <summary>
    /// After the program's output: the terminal back to the UI's state. When
    /// <paramref name="focused"/>, the real cursor is left on the program's,
    /// with its shape and visibility; otherwise hidden.
    /// </summary>
    public void End(IBufferWriter<byte> console, bool focused)
    {
        ArgumentNullException.ThrowIfNull(console);
        _console = console;
        Emit(Csi + "0m");
        if (_link is not null)
        {
            Emit("\u001b]8;;\u001b\\");
        }

        if (_g0 != 'B')
        {
            Emit("\u001b(B");
        }

        Emit(Csi + "r");
        if (UsesHorizontalMargins)
        {
            Emit(Csi + "?69l");
        }

        Emit(Csi + "?7h");
        if (focused)
        {
            MoveCursor();
            Emit($"{Csi}{CursorShape} q{Csi}?25{(CursorVisible ? 'h' : 'l')}");
        }
        else
        {
            Emit($"{Csi}0 q{Csi}?25l");
        }
    }

    /// <summary>
    /// Forgets the program's state (cursor home, margins, rendition, saved
    /// cursor, modes, alternate screen) without drawing anything: before a
    /// recorded stream is replayed into an erased pane, so it lands where it
    /// first did.
    /// </summary>
    public void ResetState()
    {
        _rendition.Clear();
        (_row, _column, _pendingWrap, _marginTop, _marginBottom, _originMode, _autoWrap, _g0) = (1, 1, false, 1, Rows, false, true, 'B');
        (_horizontalMarginMode, _marginLeft, _marginRight) = (false, 1, Columns);
        (_mouseTracking, _sgrMouse, WantsFocus, ApplicationCursorKeys, BracketedPaste, CursorShape) = (0, false, false, false, false, 0);
        (_saved, _alternateSaved, _link, AlternateScreen, CursorVisible) = (null, null, null, false, true);
        _state = State.Ground;
        _utf8Expected = 0;
    }

    /// <summary>
    /// The cursor moved without the proxy (the user's prompt, drawn by
    /// PSReadLine straight on the console): take it from the terminal
    /// (0-based terminal coordinates), clamped to the viewport.
    /// </summary>
    public void Place(int terminalRow, int terminalColumn)
    {
        _row = Math.Clamp(terminalRow - Top + 1, 1, Rows);
        _column = Math.Clamp(terminalColumn - Left + 1, 1, Columns);
        _pendingWrap = false;
    }

    /// <summary>Erases the pane (between <see cref="Begin"/> and <see cref="End"/>, or alone).</summary>
    public void Clear(IBufferWriter<byte> console)
    {
        ArgumentNullException.ThrowIfNull(console);
        _console = console;
        EraseRows(1, Rows);
        MoveCursor();
    }

    /// <summary>
    /// Translates the program's output onto the real terminal. Answers to
    /// its queries (cursor position, device attributes, size) go to
    /// <paramref name="replies"/>, which is the program's input. Call between
    /// <see cref="Begin"/> and <see cref="End"/>; a sequence split across
    /// calls is carried over.
    /// </summary>
    public void Output(ReadOnlySpan<byte> output, IBufferWriter<byte> console, IBufferWriter<byte> replies)
    {
        ArgumentNullException.ThrowIfNull(console);
        ArgumentNullException.ThrowIfNull(replies);
        _console = console;
        _replies = replies;
        _changed = false;
        foreach (var b in output)
        {
            Step(b);
        }

        if (_changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Splits input from the real terminal into keys and reports: one
    /// escape sequence, or one character, per token. A batch is read whole,
    /// so a lone ESC at its end is the Esc key.
    /// </summary>
    public static IEnumerable<string> InputTokens(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var i = 0;
        while (i < input.Length)
        {
            var start = i;
            if (input[i] != (char)Esc || i + 1 >= input.Length)
            {
                i += char.IsSurrogatePair(input, i) ? 2 : 1;
            }
            else if (input[i + 1] == '[')
            {
                i += 2;
                if (i < input.Length && input[i] == 'M' && i + 3 < input.Length)
                {
                    i += 4; // a legacy mouse report: three raw bytes
                }
                else
                {
                    while (i < input.Length && (input[i] < '@' || input[i] > '~'))
                    {
                        i++;
                    }

                    i = Math.Min(i + 1, input.Length);
                }
            }
            else if (input[i + 1] == 'O' && i + 2 < input.Length)
            {
                i += 3; // SS3: F1–F4, application keys
            }
            else
            {
                i += input[i + 1] == (char)Esc ? 1 : 2; // Alt+key, or Esc followed by another sequence
            }

            yield return input[start..i];
        }
    }

    /// <summary>
    /// Translates one input token (see <see cref="InputTokens"/>) for the
    /// program: mouse reports into its viewport (or dropped, outside it or
    /// when not asked for), cursor keys into its DECCKM mode, paste brackets
    /// only when asked for; everything else as typed. Returns false when the
    /// token was dropped.
    /// </summary>
    public bool Input(string token, IBufferWriter<byte> program)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(program);
        if (token.StartsWith("\u001b[<", StringComparison.Ordinal))
        {
            return Mouse(token, program);
        }

        if (token is "\u001b[200~" or "\u001b[201~" && !BracketedPaste)
        {
            return false;
        }

        if (token is "\u001b[I" or "\u001b[O")
        {
            if (!WantsFocus)
            {
                return false;
            }
        }
        else if (ApplicationCursorKeys && token.Length == 3 && token.StartsWith(Csi, StringComparison.Ordinal) && "ABCDHF".Contains(token[2], StringComparison.Ordinal))
        {
            token = "\u001bO" + token[2];
        }

        Write(program, token);
        return true;
    }

    /// <summary>
    /// Sends a key to the program, encoded the way a terminal would for its
    /// modes (cursor keys in application mode after DECCKM). The UI parses
    /// input into <see cref="KeyInput"/>s; this is the way back.
    /// </summary>
    public void Key(KeyInput key, IBufferWriter<byte> program)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(program);
        var text = Encode(key);
        if (text.Length > 0)
        {
            Write(program, text);
        }
    }

    /// <summary>
    /// Sends a mouse event (0-based terminal coordinates) to the program, if
    /// it asked for mouse reports and the pointer is inside its viewport;
    /// returns false when dropped.
    /// </summary>
    public bool Mouse(MouseInput mouse, IBufferWriter<byte> program)
    {
        ArgumentNullException.ThrowIfNull(mouse);
        var code = mouse.Action switch
        {
            MouseAction.WheelUp => 64,
            MouseAction.WheelDown => 65,
            MouseAction.Move => 32 + (int)mouse.Button,
            _ => (int)mouse.Button,
        };
        code |= (mouse.Modifiers.HasFlag(KeyModifiers.Shift) ? 4 : 0) | (mouse.Modifiers.HasFlag(KeyModifiers.Alt) ? 8 : 0) | (mouse.Modifiers.HasFlag(KeyModifiers.Control) ? 16 : 0);
        var final = mouse.Action == MouseAction.Release ? 'm' : 'M';
        return Input($"{Csi}<{code};{mouse.Column + 1};{mouse.Row + 1}{final}", program);
    }

    /// <summary>
    /// The mouse wheel over the program, as a terminal passes it on: a report
    /// when it asked for mouse reports; on its alternate screen without them,
    /// Up or Down keys (xterm's alternate scroll, which Windows Terminal does
    /// too: full-screen programs scroll that way); otherwise nothing. Returns
    /// whether the program got something.
    /// </summary>
    public bool Wheel(MouseInput wheel, IBufferWriter<byte> program)
    {
        ArgumentNullException.ThrowIfNull(wheel);
        ArgumentNullException.ThrowIfNull(program);
        if (WantsMouse)
        {
            return Mouse(wheel, program);
        }

        if (!AlternateScreen)
        {
            return false;
        }

        Key(new KeyInput(wheel.Action == MouseAction.WheelUp ? KeyCode.Up : KeyCode.Down), program);
        return true;
    }

    private string Encode(KeyInput key)
    {
        var m = 1 + (key.Modifiers.HasFlag(KeyModifiers.Shift) ? 1 : 0) + (key.Modifiers.HasFlag(KeyModifiers.Alt) ? 2 : 0) + (key.Modifiers.HasFlag(KeyModifiers.Control) ? 4 : 0);
        var alt = key.Modifiers.HasFlag(KeyModifiers.Alt) ? "\u001b" : string.Empty;
        string Cursor(char final) => m > 1 ? $"{Csi}1;{m}{final}" : (ApplicationCursorKeys ? "\u001bO" : Csi) + final;
        string Tilde(int n) => m > 1 ? $"{Csi}{n};{m}~" : $"{Csi}{n}~";
        string Function(char final) => m > 1 ? $"{Csi}1;{m}{final}" : "\u001bO" + final;
        return key.Key switch
        {
            KeyCode.Character when key.Modifiers.HasFlag(KeyModifiers.Control) => alt + Control(key.Character),
            KeyCode.Character => alt + key.Character,
            KeyCode.Enter => alt + "\r",
            KeyCode.Escape => alt + "\u001b",
            KeyCode.Tab => key.Modifiers.HasFlag(KeyModifiers.Shift) ? Csi + "Z" : alt + "\t",
            KeyCode.Backspace => alt + (key.Modifiers.HasFlag(KeyModifiers.Control) ? "\b" : "\u007f"),
            KeyCode.Up => Cursor('A'),
            KeyCode.Down => Cursor('B'),
            KeyCode.Right => Cursor('C'),
            KeyCode.Left => Cursor('D'),
            KeyCode.Home => Cursor('H'),
            KeyCode.End => Cursor('F'),
            KeyCode.Insert => Tilde(2),
            KeyCode.Delete => Tilde(3),
            KeyCode.PageUp => Tilde(5),
            KeyCode.PageDown => Tilde(6),
            KeyCode.F1 => Function('P'),
            KeyCode.F2 => Function('Q'),
            KeyCode.F3 => Function('R'),
            KeyCode.F4 => Function('S'),
            KeyCode.F5 => Tilde(15),
            KeyCode.F6 => Tilde(17),
            KeyCode.F7 => Tilde(18),
            KeyCode.F8 => Tilde(19),
            KeyCode.F9 => Tilde(20),
            KeyCode.F10 => Tilde(21),
            KeyCode.F11 => Tilde(23),
            KeyCode.F12 => Tilde(24),
            _ => string.Empty,
        };
    }

    // Ctrl+key as the C0 control a terminal sends: Ctrl-A is 0x01, Ctrl-Space 0x00, Ctrl-[ ESC.
    private static string Control(char c) => char.ToLowerInvariant(c) switch
    {
        >= 'a' and <= 'z' => ((char)(char.ToLowerInvariant(c) - 'a' + 1)).ToString(),
        ' ' or '@' or '2' => "\0",
        '[' or '3' => "\u001b",
        '\\' or '4' => "\u001c",
        ']' or '5' => "\u001d",
        '^' or '6' => "\u001e",
        '_' or '7' or '/' => "\u001f",
        '8' or '?' => "\u007f",
        _ => c.ToString(),
    };

    /// <summary>Tells the program it gained or lost focus, if it asked (mode 1004).</summary>
    public void Focus(bool focused, IBufferWriter<byte> program)
    {
        ArgumentNullException.ThrowIfNull(program);
        if (WantsFocus)
        {
            Write(program, focused ? "\u001b[I" : "\u001b[O");
        }
    }

    // --- output ---------------------------------------------------------

    private void Step(byte b)
    {
        if (_skipContinuation > 0)
        {
            if ((b & 0xC0) == 0x80)
            {
                _skipContinuation--;
                return;
            }

            _skipContinuation = 0; // a broken character: this byte starts something else
        }

        // A non-ASCII character inside an escape or control sequence (a
        // formatter cut "ESC[" short with "…"): read as one character, as
        // Windows Terminal's and xterm's parsers do. After ESC it ends the
        // escape; in a control sequence it makes it malformed, ignored up to
        // its final byte.
        if (b >= 0x80 && _state is State.Escape or State.EscapeIntermediate or State.Csi or State.CsiIgnore)
        {
            _skipContinuation = b >= 0xF0 ? 3 : b >= 0xE0 ? 2 : b >= 0xC0 ? 1 : 0;
            _state = _state is State.Csi or State.CsiIgnore ? State.CsiIgnore : State.Ground;
            return;
        }

        switch (_state)
        {
            case State.Ground:
                Ground(b);
                break;
            case State.Escape:
                EscapeByte(b);
                break;
            case State.CsiIgnore:
                if (b is >= 0x40 and <= 0x7E or 0x18 or 0x1A)
                {
                    _state = State.Ground;
                }
                else if (b == Esc)
                {
                    _state = State.Escape;
                }
                else if (b < 0x20)
                {
                    Control(b); // C0 controls act inside a sequence too
                }

                break;
            case State.EscapeIntermediate:
                if (b is >= 0x20 and <= 0x2F)
                {
                    _sequence.Append((char)b);
                }
                else if (b is >= 0x30 and <= 0x7E)
                {
                    Designate(_sequence.ToString(), (char)b);
                    _state = State.Ground;
                }
                else if (b == Esc)
                {
                    _state = State.Escape;
                }
                else if (b is < 0x20 and not (0x18 or 0x1A))
                {
                    Control(b);
                }
                else
                {
                    _state = State.Ground;
                }

                break;
            case State.Csi:
                if (b is >= 0x40 and <= 0x7E)
                {
                    _state = State.Ground;
                    ControlSequence(_sequence.ToString(), (char)b);
                }
                else if (b is 0x18 or 0x1A || _sequence.Length > 256)
                {
                    _state = State.Ground; // CAN/SUB abort, or garbage
                }
                else if (b == Esc)
                {
                    _state = State.Escape;
                }
                else if (b >= 0x20)
                {
                    _sequence.Append((char)b);
                }
                else
                {
                    Control(b); // C0 controls act inside a sequence and leave it open
                }

                break;
            case State.Osc:
                if (b == 0x07)
                {
                    _state = State.Ground;
                    OperatingSystemCommand(_sequence.ToString());
                }
                else if (b is 0x0A or 0x0D or 0x18 or 0x1A)
                {
                    // An OSC cut short (a formatter truncated a hyperlink in
                    // the middle) would swallow the lines after it: drop it at
                    // the line end and carry on with the line end.
                    _state = State.Ground;
                    if (b is 0x0A or 0x0D)
                    {
                        Control(b);
                    }
                }
                else if (b == Esc)
                {
                    _state = State.OscEscape;
                }
                else if (_sequence.Length < 1 << 20)
                {
                    _sequence.Append((char)b); // bytes: decoded as UTF-8 at the end
                }

                break;
            case State.OscEscape:
                _state = State.Ground;
                if (b == '\\')
                {
                    OperatingSystemCommand(_sequence.ToString());
                }
                else
                {
                    EscapeByte(b);
                }

                break;
            case State.Ignore:
                if (b == 0x07)
                {
                    _state = State.Ground;
                }
                else if (b == Esc)
                {
                    _state = State.IgnoreEscape;
                }

                break;
            case State.IgnoreEscape:
                _state = b == '\\' ? State.Ground : State.Ignore;
                break;
        }
    }

    private void Ground(byte b)
    {
        if (_utf8Expected > 0)
        {
            if ((b & 0xC0) == 0x80)
            {
                _utf8[_utf8Length++] = b;
                if (_utf8Length == _utf8Expected)
                {
                    _utf8Expected = 0;
                    Print(_utf8.AsSpan(0, _utf8Length));
                }

                return;
            }

            _utf8Expected = 0;
            Print("�"u8);
        }

        if (b >= 0xC2 && b <= 0xF4)
        {
            _utf8[0] = b;
            _utf8Length = 1;
            _utf8Expected = b >= 0xF0 ? 4 : b >= 0xE0 ? 3 : 2;
        }
        else if (b is >= 0x20 and < 0x7F)
        {
            Span<byte> one = [b];
            Print(one);
        }
        else if (b == Esc)
        {
            _state = State.Escape;
        }
        else if (b < 0x20)
        {
            Control(b);
        }
        else if (b >= 0x80)
        {
            Print("�"u8);
        }
    }

    private void Control(byte b)
    {
        switch (b)
        {
            case 0x07:
                Bells++;
                _changed = true;
                break;
            case 0x08:
                _pendingWrap = false;
                _column = Math.Max(1, _column - 1);
                MoveCursor();
                break;
            case 0x09:
                _pendingWrap = false;
                _column = Math.Min(Columns, ((_column - 1) / 8 * 8) + 9);
                MoveCursor();
                break;
            case 0x0A or 0x0B or 0x0C:
                LineFeed();
                break;
            case 0x0D:
                _pendingWrap = false;
                _column = LeftEdge;
                MoveCursor();
                break;
            default:
                break; // SO, SI and the rest: dropped
        }
    }

    private void EscapeByte(byte b)
    {
        if (b < 0x20 && b is not (Esc or 0x18 or 0x1A))
        {
            Control(b); // C0 controls act after ESC and leave it waiting
            return;
        }

        _sequence.Clear();
        _state = State.Ground;
        switch ((char)b)
        {
            case '[':
                _state = State.Csi;
                break;
            case ']':
                _state = State.Osc;
                break;
            case 'P' or 'X' or '^' or '_':
                _state = State.Ignore; // DCS, SOS, PM, APC: never passed on
                break;
            case '7':
                Save(ref _saved);
                break;
            case '8':
                Restore(_saved);
                break;
            case 'D':
                LineFeed();
                break;
            case 'E':
                _column = 1;
                LineFeed();
                break;
            case 'M':
                ReverseIndex();
                break;
            case 'c':
                Reset();
                break;
            case '=' or '>':
                break; // keypad modes: keys are translated in Input
            case >= ' ' and <= '/':
                _sequence.Append((char)b);
                _state = State.EscapeIntermediate;
                break;
            case (char)Esc:
                _state = State.Escape;
                break;
            default:
                break;
        }
    }

    private void Designate(string intermediates, char final)
    {
        if (intermediates == "(" && final is 'B' or '0' or 'A')
        {
            _g0 = final;
            Emit("\u001b(" + final);
        }
    }

    private void Print(ReadOnlySpan<byte> character)
    {
        var decoded = Rune.DecodeFromUtf8(character, out var rune, out _) == OperationStatus.Done;
        if (decoded && rune.Value is >= 0x80 and <= 0x9F)
        {
            return; // a C1 control as UTF-8: not a character, and never passed on (a terminal might take it for CSI)
        }

        _lastPrinted = character.ToArray(); // REP repeats it
        var width = decoded ? CellWidth.Of(rune) : 1;
        if (width == 0)
        {
            EmitBytes(character); // combining: joins the previous cell
            return;
        }

        var right = RightEdge;
        if (_pendingWrap || _column + width - 1 > right)
        {
            if (_autoWrap)
            {
                _column = LeftEdge;
                LineFeed();
            }
            else
            {
                _column = right - width + 1;
                MoveCursor();
            }

            _pendingWrap = false;
        }

        EmitBytes(character);
        _column += width;
        if (_column > right)
        {
            _column = right;
            _pendingWrap = true;
        }
    }

    private void LineFeed()
    {
        _pendingWrap = false;
        if (_row == _marginBottom)
        {
            MoveCursor();
            Emit("\n"); // at the bottom margin: the terminal scrolls the region
        }
        else if (_row < Rows)
        {
            _row++;
        }

        MoveCursor();
    }

    private void ReverseIndex()
    {
        _pendingWrap = false;
        if (_row == _marginTop)
        {
            MoveCursor();
            Emit("\u001bM"); // at the top margin: the region scrolls down
        }
        else if (_row > 1)
        {
            _row--;
        }

        MoveCursor();
    }

    private void ControlSequence(string body, char final)
    {
        var prefix = body.Length > 0 && body[0] is '?' or '>' or '<' or '=' ? body[0] : '\0';
        var rest = prefix == '\0' ? body : body[1..];
        var intermediateStart = rest.IndexOfAny([' ', '!', '"', '#', '$', '%', '&', '\'', '*', '+']);
        var intermediates = intermediateStart < 0 ? string.Empty : rest[intermediateStart..];
        var parameters = intermediateStart < 0 ? rest : rest[..intermediateStart];
        var p = Parameters(parameters);
        int P(int index, int fallback) => index < p.Length && p[index] > 0 ? p[index] : fallback;

        if (prefix == '?')
        {
            if (intermediates.Length == 0 && final is 'h' or 'l')
            {
                foreach (var mode in p)
                {
                    PrivateMode(mode, final == 'h');
                }
            }

            return; // DECRQM, DECXCPR, kitty keyboard queries...: dropped
        }

        if (prefix == '>')
        {
            if (final == 'c')
            {
                Write(_replies, "\u001b[>0;10;1c");
            }

            return;
        }

        if (prefix != '\0')
        {
            return;
        }

        if (intermediates == " " && final == 'q')
        {
            CursorShape = P(0, 0);
            return;
        }

        if (intermediates.Length > 0)
        {
            return;
        }

        switch (final)
        {
            case 'm':
                Rendition(parameters);
                break;
            case 'H' or 'f':
                SetRow(P(0, 1));
                SetColumn(P(1, 1));
                Moved();
                break;
            case 'A':
                _row = Math.Max(_row - P(0, 1), _row >= _marginTop ? _marginTop : 1);
                Moved();
                break;
            case 'B' or 'e':
                _row = Math.Min(_row + P(0, 1), _row <= _marginBottom ? _marginBottom : Rows);
                Moved();
                break;
            case 'C' or 'a':
                _column = Math.Min(RightEdge, _column + P(0, 1));
                Moved();
                break;
            case 'D':
                _column = Math.Max(LeftEdge, _column - P(0, 1));
                Moved();
                break;
            case 'E':
                _row = Math.Min(_row + P(0, 1), _row <= _marginBottom ? _marginBottom : Rows);
                _column = 1;
                Moved();
                break;
            case 'F':
                _row = Math.Max(_row - P(0, 1), _row >= _marginTop ? _marginTop : 1);
                _column = 1;
                Moved();
                break;
            case 'G' or '`':
                SetColumn(P(0, 1));
                Moved();
                break;
            case 'd':
                SetRow(P(0, 1));
                Moved();
                break;
            case 'J':
                EraseDisplay(p.Length > 0 ? p[0] : 0);
                break;
            case 'K':
                EraseLine(p.Length > 0 ? p[0] : 0);
                break;
            case 'X':
                Emit($"{Csi}{Math.Min(P(0, 1), Columns - _column + 1)}X");
                break;
            case 'b':
                // REP: the last character again, printed here so the wrap
                // and the cursor are worked out as for any text.
                if (_lastPrinted is { } repeated)
                {
                    for (var i = Math.Min(P(0, 1), Rows * Columns); i > 0; i--)
                    {
                        Print(repeated);
                    }
                }

                break;
            case 'I':
                // CHT: forward to the next tab stops (every 8 columns, as HT).
                for (var i = P(0, 1); i > 0; i--)
                {
                    Control(0x09);
                }

                break;
            case 'Z':
                // CBT: back to the previous tab stops.
                for (var i = P(0, 1); i > 0 && _column > LeftEdge; i--)
                {
                    _column = Math.Max(LeftEdge, ((_column - 2) / 8 * 8) + 1);
                }

                Moved();
                break;
            case '@' or 'P':
                Emit($"{Csi}{P(0, 1)}{final}"); // inside the left/right margins
                break;
            case 'L' or 'M':
                if (_row >= _marginTop && _row <= _marginBottom)
                {
                    Emit($"{Csi}{P(0, 1)}{final}");
                    _column = 1;
                    MoveCursor();
                }

                break;
            case 'S' or 'T':
                if (p.Length <= 1)
                {
                    Emit($"{Csi}{P(0, 1)}{final}");
                    MoveCursor();
                }

                break;
            case 'r':
                var top = P(0, 1);
                var bottom = Math.Min(P(1, Rows), Rows);
                if (top < bottom)
                {
                    _marginTop = top;
                    _marginBottom = bottom;
                    Emit($"{Csi}{Top + top};{Top + bottom}r");
                    _row = _originMode ? top : 1;
                    _column = 1;
                    Moved();
                }

                break;
            case 's':
                if (_horizontalMarginMode)
                {
                    // DECSLRM: the program's left/right margins, translated in Begin.
                    var leftMargin = P(0, 1);
                    var rightMargin = Math.Min(P(1, Columns), Columns);
                    if (leftMargin < rightMargin)
                    {
                        _marginLeft = leftMargin;
                        _marginRight = rightMargin;
                        Emit($"{Csi}?69h{Csi}{Left + leftMargin};{Left + rightMargin}s");
                        _row = _originMode ? _marginTop : 1;
                        _column = _originMode ? leftMargin : 1;
                        Moved();
                    }
                }
                else if (p.Length == 0)
                {
                    Save(ref _saved);
                }

                break;
            case 'u':
                Restore(_saved);
                break;
            case 'n':
                if (P(0, 0) == 6)
                {
                    Write(_replies, $"{Csi}{(_originMode ? _row - _marginTop + 1 : _row)};{_column}R");
                }
                else if (P(0, 0) == 5)
                {
                    Write(_replies, Csi + "0n");
                }

                break;
            case 'c':
                if (P(0, 0) == 0)
                {
                    Write(_replies, Csi + "?1;2c");
                }

                break;
            case 't':
                if (P(0, 0) == 18)
                {
                    Write(_replies, $"{Csi}8;{Rows};{Columns}t");
                }

                break;
            default:
                break; // modes (SM/RM), tab stops, window operations...: dropped
        }
    }

    private void PrivateMode(int mode, bool set)
    {
        switch (mode)
        {
            case 1:
                ApplicationCursorKeys = set;
                break;
            case 6:
                _originMode = set;
                _row = set ? _marginTop : 1;
                _column = set ? _marginLeft : 1;
                Moved();
                break;
            case 7:
                _autoWrap = set;
                break;
            case 69:
                _horizontalMarginMode = set;
                (_marginLeft, _marginRight) = (1, Columns);
                if (UsesHorizontalMargins)
                {
                    Emit($"{Csi}?69h{Csi}{Left + 1};{Left + Columns}s");
                }
                else
                {
                    Emit(Csi + "?69l");
                }

                MoveCursor();
                break;
            case 25:
                if (CursorVisible != set)
                {
                    CursorVisible = set;
                    _changed = true;
                }

                break;
            case 9 or 1000 or 1002 or 1003:
                _mouseTracking = set ? mode : 0;
                break;
            case 1006:
                _sgrMouse = set;
                break;
            case 1004:
                WantsFocus = set;
                break;
            case 2004:
                BracketedPaste = set;
                break;
            case 47 or 1047 or 1049:
                AlternateScreenMode(mode, set);
                break;
            default:
                break; // win32-input-mode, left/right margins, synchronized output...: dropped
        }
    }

    private void AlternateScreenMode(int mode, bool set)
    {
        if (set == AlternateScreen)
        {
            return;
        }

        if (set && mode == 1049)
        {
            Save(ref _alternateSaved);
        }

        AlternateScreen = set;
        _changed = true;
        EraseRows(1, Rows); // the pane is both screens: we keep no copy of the other (its host may)
        if (!set && mode == 1049)
        {
            Restore(_alternateSaved);
        }
        else
        {
            MoveCursor();
        }
    }

    private void OperatingSystemCommand(string raw)
    {
        var text = Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(raw));
        var separator = text.IndexOf(';', StringComparison.Ordinal);
        var command = separator < 0 ? text : text[..separator];
        var argument = separator < 0 ? string.Empty : text[(separator + 1)..];
        switch (command)
        {
            case "0" or "2":
                Title = argument;
                _changed = true;
                break;
            case "8":
                Emit($"\u001b]{text}\u001b\\"); // hyperlinks: the real terminal's job
                _link = text.EndsWith(';') ? null : text; // "8;params;" with no address closes it
                break;
            case "52":
                Emit($"\u001b]{text}\u001b\\"); // the clipboard: the real terminal's job
                break;
            case "9" when argument == "4" || argument.StartsWith("4;", StringComparison.Ordinal):
                ProgressReport(argument);
                break;
            default:
                break; // colour queries, notifications, working directory...: dropped
        }
    }

    // OSC 9;4;state;percent (ConEmu, Windows Terminal).
    private void ProgressReport(string argument)
    {
        var parts = argument.Split(';');
        var state = parts.Length > 1 && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var s) && s is >= 0 and <= 4 ? (ProgressState)s : ProgressState.Hidden;
        var percent = parts.Length > 2 && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, 0, 100) : 0;
        if (state != Progress || percent != ProgressPercent)
        {
            Progress = state;
            ProgressPercent = percent;
            _changed = true;
        }
    }

    // SGR is cumulative: the program's sequences since its last full reset,
    // replayed in order after the UI drew, give back exactly its rendition.
    private void Rendition(string parameters)
    {
        if (parameters.Length == 0 || parameters == "0" || parameters.StartsWith("0;", StringComparison.Ordinal))
        {
            _rendition.Clear();
            parameters = parameters.Length > 2 ? parameters[2..] : string.Empty;
            Emit(Csi + "0m");
        }

        if (parameters.Length > 0)
        {
            _rendition.Add(parameters);
            Emit($"{Csi}{parameters}m");
        }
    }

    private void ReplayRendition()
    {
        Emit(Csi + "0m");
        foreach (var parameters in _rendition)
        {
            Emit($"{Csi}{parameters}m");
        }
    }

    private void EraseDisplay(int mode)
    {
        switch (mode)
        {
            case 0:
                EraseColumns(_row, _column, Columns);
                EraseRows(_row + 1, Rows);
                break;
            case 1:
                EraseRows(1, _row - 1);
                EraseColumns(_row, 1, _column);
                break;
            case 2:
                EraseRows(1, Rows);
                break;
            default:
                break; // 3: scrollback, which the pane does not have
        }

        MoveCursor();
    }

    private void EraseLine(int mode)
    {
        switch (mode)
        {
            case 0:
                EraseColumns(_row, _column, Columns);
                break;
            case 1:
                EraseColumns(_row, 1, _column);
                break;
            case 2:
                EraseColumns(_row, 1, Columns);
                break;
            default:
                break;
        }

        MoveCursor();
    }

    private void EraseRows(int from, int to)
    {
        for (var row = from; row <= to; row++)
        {
            EraseColumns(row, 1, Columns);
        }
    }

    // ECH erases with the current background, as ED and EL would, but only
    // the cells it is told to: the pane's.
    private void EraseColumns(int row, int from, int to)
    {
        if (to >= from)
        {
            Emit($"{Csi}{Top + row};{Left + from}H{Csi}{to - from + 1}X");
        }
    }

    private void SetColumn(int column) =>
        _column = _originMode ? Math.Clamp(_marginLeft + column - 1, _marginLeft, _marginRight) : Math.Clamp(column, 1, Columns);

    private void SetRow(int row) =>
        _row = _originMode ? Math.Clamp(_marginTop + row - 1, _marginTop, _marginBottom) : Math.Clamp(row, 1, Rows);

    private void Moved()
    {
        _pendingWrap = false;
        MoveCursor();
    }

    private void MoveCursor() => Emit($"{Csi}{Top + _row};{Left + _column}H");

    private void Save(ref Saved? slot) =>
        slot = new Saved(_row, _column, _pendingWrap, _originMode, _g0, [.. _rendition]);

    private void Restore(Saved? saved)
    {
        if (saved is null)
        {
            _row = 1;
            _column = 1;
            Moved();
            return;
        }

        (_row, _column, _pendingWrap, _originMode, _g0) = (Math.Min(saved.Row, Rows), Math.Min(saved.Column, Columns), saved.PendingWrap, saved.OriginMode, saved.G0);
        _rendition.Clear();
        _rendition.AddRange(saved.Rendition);
        Emit("\u001b(" + _g0);
        ReplayRendition();
        MoveCursor();
    }

    private void Reset()
    {
        _rendition.Clear();
        (_row, _column, _pendingWrap, _marginTop, _marginBottom, _originMode, _autoWrap, _g0) = (1, 1, false, 1, Rows, false, true, 'B');
        (_horizontalMarginMode, _marginLeft, _marginRight) = (false, 1, Columns);
        (_mouseTracking, _sgrMouse, WantsFocus, ApplicationCursorKeys, BracketedPaste, CursorShape) = (0, false, false, false, false, 0);
        Emit($"{Csi}0m\u001b(B{Csi}{Top + 1};{Top + Rows}r");
        EraseRows(1, Rows);
        MoveCursor();
    }

    private void Emit(string ascii) => Write(_console, ascii);

    private void EmitBytes(ReadOnlySpan<byte> bytes) => _console.Write(bytes);

    private static void Write(IBufferWriter<byte> writer, string text)
    {
        var span = writer.GetSpan(Encoding.UTF8.GetMaxByteCount(text.Length));
        writer.Advance(Encoding.UTF8.GetBytes(text, span));
    }

    private static int[] Parameters(string text)
    {
        if (text.Length == 0)
        {
            return [];
        }

        var parts = text.Split(';');
        var values = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            var digits = parts[i].Split(':')[0];
            values[i] = int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? Math.Min(v, 9999) : 0;
        }

        return values;
    }

    // --- input ----------------------------------------------------------

    private bool Mouse(string token, IBufferWriter<byte> program)
    {
        var final = token[^1];
        var fields = token[3..^1].Split(';');
        if (_mouseTracking == 0 || final is not ('M' or 'm') || fields.Length != 3
            || !int.TryParse(fields[0], CultureInfo.InvariantCulture, out var button)
            || !int.TryParse(fields[1], CultureInfo.InvariantCulture, out var x)
            || !int.TryParse(fields[2], CultureInfo.InvariantCulture, out var y))
        {
            return false;
        }

        var column = x - Left;
        var row = y - Top;
        if (column < 1 || column > Columns || row < 1 || row > Rows)
        {
            return false;
        }

        var motion = (button & 32) != 0;
        var held = (button & 3) != 3;
        if (motion && !(_mouseTracking == 1003 || (_mouseTracking == 1002 && held)))
        {
            return false;
        }

        if (_mouseTracking == 9 && (final == 'm' || motion))
        {
            return false; // X10: presses only
        }

        if (_sgrMouse)
        {
            Write(program, $"{Csi}<{button};{column};{row}{final}");
        }
        else if (column <= 223 && row <= 223)
        {
            var code = final == 'm' ? 3 | (button & ~3) : button;
            Span<byte> legacy = [Esc, (byte)'[', (byte)'M', (byte)(32 + code), (byte)(32 + column), (byte)(32 + row)];
            program.Write(legacy);
        }

        return true;
    }

    private sealed record Saved(int Row, int Column, bool PendingWrap, bool OriginMode, char G0, string[] Rendition);
}

/// <summary>
/// What a program writes to move around its own screen, for a writer that
/// is not a program but draws in a pane as one (PSReadLine, its console
/// stood in for: the pane's rows and columns, 0-based, as a console's
/// <c>CursorTop</c> and <c>CursorLeft</c> are). Written through the pane's
/// <see cref="ViewportProxy"/>, which places it on the real terminal.
/// </summary>
public static class PaneSequences
{
    private const string Csi = "\u001b[";

    /// <summary>The cursor to a row and column of the pane (CUP).</summary>
    public static string MoveTo(int row, int column) => $"{Csi}{row + 1};{column + 1}H";

    /// <summary>Blanks from the cursor to the end of its row (EL).</summary>
    public static string EraseToEndOfLine => Csi + "K";

    /// <summary>Shows or hides the cursor (DECTCEM).</summary>
    public static string CursorVisible(bool visible) => Csi + "?25" + (visible ? 'h' : 'l');
}
