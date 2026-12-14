using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Unicode;
using Roslyn.Utilities;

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
/// <para>
/// Drawing allocates nothing once the proxy has seen what it draws: the
/// output path is [PerformanceSensitive], so a pane's echo never waits for
/// a garbage collection.
/// </para>
/// <para>Not thread-safe: one writer at a time (the host's output lock).</para>
/// </remarks>
public sealed class ViewportProxy
{
    private const byte Esc = 0x1B;
    private const string Csi = "\u001b[";

    // A control sequence longer than this is garbage, and dropped.
    private const int LongestControlSequence = 256;

    // An OSC longer than this is cut there.
    private const int LongestString = 1 << 20;

    // Room for the sequences the proxy writes: ESC [ and up to three numbers, separators and a final.
    private const int LongestWrite = 48;

    // The longest UTF-8 encoding of a character.
    private const int Utf8Capacity = 4;

    // A sequence's intermediates: what ends its parameters.
    private static readonly SearchValues<byte> Intermediates = SearchValues.Create(" !\"#$%&'*+"u8);

    private readonly Saved _saved = new();
    private readonly Saved _alternateSaved = new();
    private byte[] _sequence = new byte[LongestControlSequence * 2];
    private int _sequenceLength;
    private byte[] _rendition = new byte[LongestControlSequence]; // the program's SGR since its last reset, as written: ESC [ ... m, in order
    private int _renditionLength;
    private byte[] _link = []; // the program's open hyperlink (OSC 8 text), closed in End and reopened in Begin
    private int _linkLength;
    private byte[] _titleUtf8 = [];
    private int _titleLength;
    private Utf8Array _utf8;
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
    private Utf8Array _lastPrinted; // the character REP (CSI n b) repeats
    private int _lastPrintedLength;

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
    private bool UsesHorizontalMargins
    {
        [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
        get => HorizontalMargins || _horizontalMarginMode;
    }

    // The column wrapping and carriage returns stop at: the program's margins when the cursor is inside them.
    private bool InsideHorizontalMargins
    {
        [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
        get => _column >= _marginLeft && _column <= _marginRight;
    }

    private int RightEdge
    {
        [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
        get => InsideHorizontalMargins ? _marginRight : Columns;
    }

    private int LeftEdge
    {
        [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
        get => InsideHorizontalMargins ? _marginLeft : 1;
    }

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
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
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
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    public void Begin(IBufferWriter<byte> console)
    {
        ArgumentNullException.ThrowIfNull(console);
        _console = console;
        Emit("\u001b[?7l"u8); // wrapping is done here, at the pane's edge
        if (UsesHorizontalMargins)
        {
            Emit("\u001b[?69h"u8);
            Sequence(_console, Left + _marginLeft, Left + _marginRight, "s"u8);
        }

        Sequence(_console, Top + _marginTop, Top + _marginBottom, "r"u8);
        if (_g0 != 'B')
        {
            Designation(_g0);
        }

        ReplayRendition();
        if (_linkLength > 0)
        {
            StringCommand(_link.AsSpan(0, _linkLength));
        }

        MoveCursor();
    }

    /// <summary>
    /// After the program's output: the terminal back to the UI's state. When
    /// <paramref name="focused"/>, the real cursor is left on the program's,
    /// with its shape and visibility; otherwise hidden.
    /// </summary>
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    public void End(IBufferWriter<byte> console, bool focused)
    {
        ArgumentNullException.ThrowIfNull(console);
        _console = console;
        Emit("\u001b[0m"u8);
        if (_linkLength > 0)
        {
            Emit("\u001b]8;;\u001b\\"u8);
        }

        if (_g0 != 'B')
        {
            Emit("\u001b(B"u8);
        }

        Emit("\u001b[r"u8);
        if (UsesHorizontalMargins)
        {
            Emit("\u001b[?69l"u8);
        }

        Emit("\u001b[?7h"u8);
        if (focused)
        {
            MoveCursor();
            Sequence(_console, CursorShape, " q"u8);
            Emit(CursorVisible ? "\u001b[?25h"u8 : "\u001b[?25l"u8);
        }
        else
        {
            Emit("\u001b[0 q\u001b[?25l"u8);
        }
    }

    /// <summary>
    /// Forgets the program's state (cursor home, margins, rendition, saved
    /// cursor, modes, alternate screen) without drawing anything: before a
    /// recorded stream is replayed into an erased pane, so it lands where it
    /// first did.
    /// </summary>
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    public void ResetState()
    {
        _renditionLength = 0;
        (_row, _column, _pendingWrap, _marginTop, _marginBottom, _originMode, _autoWrap, _g0) = (1, 1, false, 1, Rows, false, true, 'B');
        (_horizontalMarginMode, _marginLeft, _marginRight) = (false, 1, Columns);
        (_mouseTracking, _sgrMouse, WantsFocus, ApplicationCursorKeys, BracketedPaste, CursorShape) = (0, false, false, false, false, 0);
        (_saved.IsSet, _alternateSaved.IsSet, _linkLength, AlternateScreen, CursorVisible) = (false, false, 0, false, true);
        _state = State.Ground;
        _utf8Expected = 0;
    }

    /// <summary>
    /// The cursor moved without the proxy (the user's prompt, drawn by
    /// PSReadLine straight on the console): take it from the terminal
    /// (0-based terminal coordinates), clamped to the viewport.
    /// </summary>
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    public void Place(int terminalRow, int terminalColumn)
    {
        _row = Math.Clamp(terminalRow - Top + 1, 1, Rows);
        _column = Math.Clamp(terminalColumn - Left + 1, 1, Columns);
        _pendingWrap = false;
    }

    /// <summary>Erases the pane (between <see cref="Begin"/> and <see cref="End"/>, or alone).</summary>
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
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
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    public void Output(ReadOnlySpan<byte> output, IBufferWriter<byte> console, IBufferWriter<byte> replies)
    {
        ArgumentNullException.ThrowIfNull(console);
        ArgumentNullException.ThrowIfNull(replies);
        _console = console;
        _replies = replies;
        _changed = false;
        var i = 0;
        while (i < output.Length)
        {
            if (_state == State.Ground && _utf8Expected == 0 && _skipContinuation == 0)
            {
                var rest = output[i..];
                var run = rest.IndexOfAnyExceptInRange((byte)0x20, (byte)0x7E);
                if (run < 0)
                {
                    run = rest.Length;
                }

                if (run > 0)
                {
                    PrintAscii(rest[..run]);
                    i += run;
                    continue;
                }
            }

            Step(output[i]);
            i++;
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
    /// Sends pasted text to the program as a terminal does: Enter between
    /// lines, in brackets when the program asked for them (mode 2004), and
    /// without escape characters, which could end the brackets early.
    /// </summary>
    public void Paste(string text, IBufferWriter<byte> program)
    {
        const string start = "\u001b[200~", end = "\u001b[201~";
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(program);
        var typed = text
            .Replace("\r\n", "\r", StringComparison.Ordinal)
            .Replace('\n', '\r')
            .Replace("\u001b", string.Empty, StringComparison.Ordinal);
        if (typed.Length > 0)
        {
            Write(program, BracketedPaste ? start + typed + end : typed);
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

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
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
                    Append(b);
                }
                else if (b is >= 0x30 and <= 0x7E)
                {
                    Designate(SequenceSpan, (char)b);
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
                    ControlSequence(SequenceSpan, (char)b);
                }
                else if (b is 0x18 or 0x1A || _sequenceLength > LongestControlSequence)
                {
                    _state = State.Ground; // CAN/SUB abort, or garbage
                }
                else if (b == Esc)
                {
                    _state = State.Escape;
                }
                else if (b >= 0x20)
                {
                    Append(b);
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
                    OperatingSystemCommand(SequenceSpan);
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
                else if (_sequenceLength < LongestString)
                {
                    Append(b); // bytes: decoded as UTF-8 at the end
                }

                break;
            case State.OscEscape:
                _state = State.Ground;
                if (b == '\\')
                {
                    OperatingSystemCommand(SequenceSpan);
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

    private ReadOnlySpan<byte> SequenceSpan
    {
        [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
        get => _sequence.AsSpan(0, _sequenceLength);
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void Append(byte b)
    {
        if (_sequenceLength == _sequence.Length)
        {
            _sequence = Grown(_sequence, _sequenceLength + 1);
        }

        _sequence[_sequenceLength++] = b;
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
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
                    Print(_utf8[.._utf8Length]);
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
            PrintAscii(new ReadOnlySpan<byte>(in b));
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

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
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

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void EscapeByte(byte b)
    {
        if (b < 0x20 && b is not (Esc or 0x18 or 0x1A))
        {
            Control(b); // C0 controls act after ESC and leave it waiting
            return;
        }

        _sequenceLength = 0;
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
                Save(_saved);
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
                Append(b);
                _state = State.EscapeIntermediate;
                break;
            case (char)Esc:
                _state = State.Escape;
                break;
            default:
                break;
        }
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void Designate(ReadOnlySpan<byte> intermediates, char final)
    {
        if (intermediates is [(byte)'('] && final is 'B' or '0' or 'A')
        {
            _g0 = final;
            Designation(final);
        }
    }

    // ESC ( set: the character set G0 is.
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void Designation(char set)
    {
        Emit("\u001b("u8);
        var span = _console.GetSpan(1);
        span[0] = (byte)set;
        _console.Advance(1);
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void Print(ReadOnlySpan<byte> character)
    {
        var decoded = Rune.DecodeFromUtf8(character, out var rune, out _) == OperationStatus.Done;
        if (decoded && rune.Value is >= 0x80 and <= 0x9F)
        {
            return; // a C1 control as UTF-8: not a character, and never passed on (a terminal might take it for CSI)
        }

        Span<byte> printed = _lastPrinted;
        character.CopyTo(printed); // REP repeats it
        _lastPrintedLength = character.Length;
        var width = decoded ? CellWidth.Of(rune) : 1;
        if (width == 0)
        {
            Emit(character); // combining: joins the previous cell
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

        Emit(character);
        _column += width;
        if (_column > right)
        {
            _column = right;
            _pendingWrap = true;
        }
    }

    // What Print does for each of these characters, one cell each, with the
    // characters between two cursor moves written together.
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void PrintAscii(ReadOnlySpan<byte> text)
    {
        _lastPrinted[0] = text[^1];
        _lastPrintedLength = 1;
        var unwritten = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var right = RightEdge;
            if (_pendingWrap || _column > right)
            {
                Emit(text[unwritten..i]);
                unwritten = i;
                if (_autoWrap)
                {
                    _column = LeftEdge;
                    LineFeed();
                }
                else
                {
                    _column = right;
                    MoveCursor();
                }

                _pendingWrap = false;
            }

            _column++;
            if (_column > right)
            {
                _column = right;
                _pendingWrap = true;
            }
        }

        Emit(text[unwritten..]);
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void LineFeed()
    {
        _pendingWrap = false;
        if (_row == _marginBottom)
        {
            MoveCursor();
            Emit("\n"u8); // at the bottom margin: the terminal scrolls the region
        }
        else if (_row < Rows)
        {
            _row++;
        }

        MoveCursor();
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void ReverseIndex()
    {
        _pendingWrap = false;
        if (_row == _marginTop)
        {
            MoveCursor();
            Emit("\u001bM"u8); // at the top margin: the region scrolls down
        }
        else if (_row > 1)
        {
            _row--;
        }

        MoveCursor();
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void ControlSequence(ReadOnlySpan<byte> body, char final)
    {
        var prefix = body.Length > 0 && body[0] is (byte)'?' or (byte)'>' or (byte)'<' or (byte)'=' ? (char)body[0] : '\0';
        var rest = prefix == '\0' ? body : body[1..];
        var intermediateStart = rest.IndexOfAny(Intermediates);
        var intermediates = intermediateStart < 0 ? [] : rest[intermediateStart..];
        var p = intermediateStart < 0 ? rest : rest[..intermediateStart];
        var count = ParameterCount(p);

        if (prefix == '?')
        {
            if (intermediates.Length == 0 && final is 'h' or 'l')
            {
                for (var i = 0; i < count; i++)
                {
                    PrivateMode(Parameter(p, i), final == 'h');
                }
            }

            return; // DECRQM, DECXCPR, kitty keyboard queries...: dropped
        }

        if (prefix == '>')
        {
            if (final == 'c')
            {
                Write(_replies, "\u001b[>0;10;1c"u8);
            }

            return;
        }

        if (prefix != '\0')
        {
            return;
        }

        if (intermediates is [(byte)' '] && final == 'q')
        {
            CursorShape = P(p, 0, 0);
            return;
        }

        if (intermediates.Length > 0)
        {
            return;
        }

        switch (final)
        {
            case 'm':
                Rendition(p);
                break;
            case 'H' or 'f':
                SetRow(P(p, 0, 1));
                SetColumn(P(p, 1, 1));
                Moved();
                break;
            case 'A':
                _row = Math.Max(_row - P(p, 0, 1), _row >= _marginTop ? _marginTop : 1);
                Moved();
                break;
            case 'B' or 'e':
                _row = Math.Min(_row + P(p, 0, 1), _row <= _marginBottom ? _marginBottom : Rows);
                Moved();
                break;
            case 'C' or 'a':
                _column = Math.Min(RightEdge, _column + P(p, 0, 1));
                Moved();
                break;
            case 'D':
                _column = Math.Max(LeftEdge, _column - P(p, 0, 1));
                Moved();
                break;
            case 'E':
                _row = Math.Min(_row + P(p, 0, 1), _row <= _marginBottom ? _marginBottom : Rows);
                _column = 1;
                Moved();
                break;
            case 'F':
                _row = Math.Max(_row - P(p, 0, 1), _row >= _marginTop ? _marginTop : 1);
                _column = 1;
                Moved();
                break;
            case 'G' or '`':
                SetColumn(P(p, 0, 1));
                Moved();
                break;
            case 'd':
                SetRow(P(p, 0, 1));
                Moved();
                break;
            case 'J':
                EraseDisplay(count > 0 ? Parameter(p, 0) : 0);
                break;
            case 'K':
                EraseLine(count > 0 ? Parameter(p, 0) : 0);
                break;
            case 'X':
                Sequence(_console, Math.Min(P(p, 0, 1), Columns - _column + 1), "X"u8);
                break;
            case 'b':
                // REP: the last character again, printed here so the wrap
                // and the cursor are worked out as for any text.
                if (_lastPrintedLength > 0)
                {
                    for (var i = Math.Min(P(p, 0, 1), Rows * Columns); i > 0; i--)
                    {
                        Print(_lastPrinted[.._lastPrintedLength]);
                    }
                }

                break;
            case 'I':
                // CHT: forward to the next tab stops (every 8 columns, as HT).
                for (var i = P(p, 0, 1); i > 0; i--)
                {
                    Control(0x09);
                }

                break;
            case 'Z':
                // CBT: back to the previous tab stops.
                for (var i = P(p, 0, 1); i > 0 && _column > LeftEdge; i--)
                {
                    _column = Math.Max(LeftEdge, ((_column - 2) / 8 * 8) + 1);
                }

                Moved();
                break;
            case '@' or 'P':
                Sequence(_console, P(p, 0, 1), final); // inside the left/right margins
                break;
            case 'L' or 'M':
                if (_row >= _marginTop && _row <= _marginBottom)
                {
                    Sequence(_console, P(p, 0, 1), final);
                    _column = 1;
                    MoveCursor();
                }

                break;
            case 'S' or 'T':
                if (count <= 1)
                {
                    Sequence(_console, P(p, 0, 1), final);
                    MoveCursor();
                }

                break;
            case 'r':
                var top = P(p, 0, 1);
                var bottom = Math.Min(P(p, 1, Rows), Rows);
                if (top < bottom)
                {
                    _marginTop = top;
                    _marginBottom = bottom;
                    Sequence(_console, Top + top, Top + bottom, "r"u8);
                    _row = _originMode ? top : 1;
                    _column = 1;
                    Moved();
                }

                break;
            case 's':
                if (_horizontalMarginMode)
                {
                    // DECSLRM: the program's left/right margins, translated in Begin.
                    var leftMargin = P(p, 0, 1);
                    var rightMargin = Math.Min(P(p, 1, Columns), Columns);
                    if (leftMargin < rightMargin)
                    {
                        _marginLeft = leftMargin;
                        _marginRight = rightMargin;
                        Emit("\u001b[?69h"u8);
                        Sequence(_console, Left + leftMargin, Left + rightMargin, "s"u8);
                        _row = _originMode ? _marginTop : 1;
                        _column = _originMode ? leftMargin : 1;
                        Moved();
                    }
                }
                else if (count == 0)
                {
                    Save(_saved);
                }

                break;
            case 'u':
                Restore(_saved);
                break;
            case 'n':
                if (P(p, 0, 0) == 6)
                {
                    Sequence(_replies, _originMode ? _row - _marginTop + 1 : _row, _column, "R"u8);
                }
                else if (P(p, 0, 0) == 5)
                {
                    Write(_replies, "\u001b[0n"u8);
                }

                break;
            case 'c':
                if (P(p, 0, 0) == 0)
                {
                    Write(_replies, "\u001b[?1;2c"u8);
                }

                break;
            case 't':
                if (P(p, 0, 0) == 18)
                {
                    Write(_replies, "\u001b[8;"u8);
                    Sequence(_replies, Rows, Columns, "t"u8, introducer: false);
                }

                break;
            default:
                break; // modes (SM/RM), tab stops, window operations...: dropped
        }
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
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
                    Emit("\u001b[?69h"u8);
                    Sequence(_console, Left + 1, Left + Columns, "s"u8);
                }
                else
                {
                    Emit("\u001b[?69l"u8);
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

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void AlternateScreenMode(int mode, bool set)
    {
        if (set == AlternateScreen)
        {
            return;
        }

        if (set && mode == 1049)
        {
            Save(_alternateSaved);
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

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void OperatingSystemCommand(ReadOnlySpan<byte> text)
    {
        if (!Utf8.IsValid(text))
        {
            OperatingSystemCommand(Replaced(text));
            return;
        }

        var separator = text.IndexOf((byte)';');
        var command = separator < 0 ? text : text[..separator];
        var argument = separator < 0 ? [] : text[(separator + 1)..];
        switch (command)
        {
            case [(byte)'0'] or [(byte)'2']:
                SetTitle(argument);
                _changed = true;
                break;
            case [(byte)'8']:
                StringCommand(text); // hyperlinks: the real terminal's job
                KeepLink(text[^1] == ';' ? [] : text); // "8;params;" with no address closes it
                break;
            case [(byte)'5', (byte)'2']:
                StringCommand(text); // the clipboard: the real terminal's job
                break;
            case [(byte)'9'] when argument is [(byte)'4'] or [(byte)'4', (byte)';', ..]:
                ProgressReport(argument);
                break;
            default:
                break; // colour queries, notifications, working directory...: dropped
        }
    }

    // An OSC that is not valid UTF-8, with each bad sequence replaced (U+FFFD), as a terminal shows it.
    private static byte[] Replaced(ReadOnlySpan<byte> text) => Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(text));

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void StringCommand(ReadOnlySpan<byte> text)
    {
        Emit("\u001b]"u8);
        Emit(text);
        Emit("\u001b\\"u8);
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void KeepLink(ReadOnlySpan<byte> link)
    {
        if (_link.Length < link.Length)
        {
            _link = Grown(_link, link.Length);
        }

        link.CopyTo(_link);
        _linkLength = link.Length;
    }

    // A program sends the same title over and over: it becomes a string only when it changes.
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void SetTitle(ReadOnlySpan<byte> title)
    {
        if (Title is null || !title.SequenceEqual(_titleUtf8.AsSpan(0, _titleLength)))
        {
            KeepTitle(title);
        }
    }

    private void KeepTitle(ReadOnlySpan<byte> title)
    {
        if (_titleUtf8.Length < title.Length)
        {
            _titleUtf8 = new byte[title.Length];
        }

        title.CopyTo(_titleUtf8);
        _titleLength = title.Length;
        Title = Encoding.UTF8.GetString(title);
    }

    // OSC 9;4;state;percent (ConEmu, Windows Terminal).
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void ProgressReport(ReadOnlySpan<byte> argument)
    {
        var parts = ParameterCount(argument);
        var state = parts > 1 && int.TryParse(Part(argument, 1, (byte)';'), NumberStyles.None, CultureInfo.InvariantCulture, out var s) && s is >= 0 and <= 4 ? (ProgressState)s : ProgressState.Hidden;
        var percent = parts > 2 && int.TryParse(Part(argument, 2, (byte)';'), NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, 0, 100) : 0;
        if (state != Progress || percent != ProgressPercent)
        {
            Progress = state;
            ProgressPercent = percent;
            _changed = true;
        }
    }

    // SGR is cumulative: the program's sequences since its last full reset,
    // replayed in order after the UI drew, give back exactly its rendition.
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void Rendition(ReadOnlySpan<byte> parameters)
    {
        if (parameters.Length == 0 || parameters is [(byte)'0'] or [(byte)'0', (byte)';', ..])
        {
            _renditionLength = 0;
            parameters = parameters.Length > 2 ? parameters[2..] : [];
            Emit("\u001b[0m"u8);
        }

        if (parameters.Length > 0)
        {
            var sequence = parameters.Length + 3; // ESC [ ... m
            if (_rendition.Length < _renditionLength + sequence)
            {
                _rendition = Grown(_rendition, _renditionLength + sequence);
            }

            var kept = _rendition.AsSpan(_renditionLength, sequence);
            "\u001b["u8.CopyTo(kept);
            parameters.CopyTo(kept[2..]);
            kept[^1] = (byte)'m';
            _renditionLength += sequence;
            Emit(kept);
        }
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void ReplayRendition()
    {
        Emit("\u001b[0m"u8);
        Emit(_rendition.AsSpan(0, _renditionLength));
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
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

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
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

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void EraseRows(int from, int to)
    {
        for (var row = from; row <= to; row++)
        {
            EraseColumns(row, 1, Columns);
        }
    }

    // ECH erases with the current background, as ED and EL would, but only
    // the cells it is told to: the pane's.
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void EraseColumns(int row, int from, int to)
    {
        if (to >= from)
        {
            Sequence(_console, Top + row, Left + from, "H"u8);
            Sequence(_console, to - from + 1, "X"u8);
        }
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void SetColumn(int column) =>
        _column = _originMode ? Math.Clamp(_marginLeft + column - 1, _marginLeft, _marginRight) : Math.Clamp(column, 1, Columns);

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void SetRow(int row) =>
        _row = _originMode ? Math.Clamp(_marginTop + row - 1, _marginTop, _marginBottom) : Math.Clamp(row, 1, Rows);

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void Moved()
    {
        _pendingWrap = false;
        MoveCursor();
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void MoveCursor() => Sequence(_console, Top + _row, Left + _column, "H"u8);

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void Save(Saved slot)
    {
        (slot.IsSet, slot.Row, slot.Column, slot.PendingWrap, slot.OriginMode, slot.G0) = (true, _row, _column, _pendingWrap, _originMode, _g0);
        if (slot.Rendition.Length < _renditionLength)
        {
            slot.Rendition = Grown(slot.Rendition, _renditionLength);
        }

        _rendition.AsSpan(0, _renditionLength).CopyTo(slot.Rendition);
        slot.RenditionLength = _renditionLength;
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void Restore(Saved saved)
    {
        if (!saved.IsSet)
        {
            _row = 1;
            _column = 1;
            Moved();
            return;
        }

        (_row, _column, _pendingWrap, _originMode, _g0) = (Math.Min(saved.Row, Rows), Math.Min(saved.Column, Columns), saved.PendingWrap, saved.OriginMode, saved.G0);
        if (_rendition.Length < saved.RenditionLength)
        {
            _rendition = Grown(_rendition, saved.RenditionLength);
        }

        saved.Rendition.AsSpan(0, saved.RenditionLength).CopyTo(_rendition);
        _renditionLength = saved.RenditionLength;
        Designation(_g0);
        ReplayRendition();
        MoveCursor();
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void Reset()
    {
        _renditionLength = 0;
        (_row, _column, _pendingWrap, _marginTop, _marginBottom, _originMode, _autoWrap, _g0) = (1, 1, false, 1, Rows, false, true, 'B');
        (_horizontalMarginMode, _marginLeft, _marginRight) = (false, 1, Columns);
        (_mouseTracking, _sgrMouse, WantsFocus, ApplicationCursorKeys, BracketedPaste, CursorShape) = (0, false, false, false, false, 0);
        Emit("\u001b[0m\u001b(B"u8);
        Sequence(_console, Top + 1, Top + Rows, "r"u8);
        EraseRows(1, Rows);
        MoveCursor();
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void Emit(ReadOnlySpan<byte> bytes) => _console.Write(bytes);

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private static void Write(IBufferWriter<byte> writer, ReadOnlySpan<byte> bytes) => writer.Write(bytes);

    private static void Write(IBufferWriter<byte> writer, string text)
    {
        var span = writer.GetSpan(Encoding.UTF8.GetMaxByteCount(text.Length));
        writer.Advance(Encoding.UTF8.GetBytes(text, span));
    }

    // ESC [ value final.
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private static void Sequence(IBufferWriter<byte> writer, int value, ReadOnlySpan<byte> final)
    {
        var span = writer.GetSpan(LongestWrite);
        "\u001b["u8.CopyTo(span);
        var length = 2 + Number(span[2..], value);
        final.CopyTo(span[length..]);
        writer.Advance(length + final.Length);
    }

    // ESC [ value final, the final a letter.
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private static void Sequence(IBufferWriter<byte> writer, int value, char final)
    {
        var letter = (byte)final;
        Sequence(writer, value, new ReadOnlySpan<byte>(in letter));
    }

    // ESC [ first ; second final, or without the ESC [ when the caller wrote it with more.
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private static void Sequence(IBufferWriter<byte> writer, int first, int second, ReadOnlySpan<byte> final, bool introducer = true)
    {
        var span = writer.GetSpan(LongestWrite);
        var length = 0;
        if (introducer)
        {
            "\u001b["u8.CopyTo(span);
            length = 2;
        }

        length += Number(span[length..], first);
        span[length++] = (byte)';';
        length += Number(span[length..], second);
        final.CopyTo(span[length..]);
        writer.Advance(length + final.Length);
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private static int Number(Span<byte> destination, int value)
    {
        Utf8Formatter.TryFormat(value, destination, out var written);
        return written;
    }

    // How many ';'-separated parameters: none when there is no text.
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private static int ParameterCount(ReadOnlySpan<byte> parameters) =>
        parameters.IsEmpty ? 0 : parameters.Count((byte)';') + 1;

    // Parameter `index` (which must exist): its digits before any ':', at most 9999; anything else is 0.
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private static int Parameter(ReadOnlySpan<byte> parameters, int index)
    {
        var part = Part(parameters, index, (byte)';');
        var colon = part.IndexOf((byte)':');
        var digits = colon < 0 ? part : part[..colon];
        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? Math.Min(value, 9999) : 0;
    }

    // Parameter `index`, or `fallback` when it is missing or 0.
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private static int P(ReadOnlySpan<byte> parameters, int index, int fallback)
    {
        if (index >= ParameterCount(parameters))
        {
            return fallback;
        }

        var value = Parameter(parameters, index);
        return value > 0 ? value : fallback;
    }

    // Field `index` of `text` split at `separator`, or nothing when there are fewer.
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private static ReadOnlySpan<byte> Part(ReadOnlySpan<byte> text, int index, byte separator)
    {
        for (var i = 0; i < index; i++)
        {
            var next = text.IndexOf(separator);
            if (next < 0)
            {
                return [];
            }

            text = text[(next + 1)..];
        }

        var end = text.IndexOf(separator);
        return end < 0 ? text : text[..end];
    }

    // A buffer that has to hold `needed` bytes: the only allocation drawing makes, and only until the buffers are as long as the program's sequences.
    private static byte[] Grown(byte[] buffer, int needed)
    {
        var grown = new byte[Math.Max(needed, buffer.Length * 2)];
        buffer.CopyTo(grown, 0);
        return grown;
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

    /// <summary>A cursor DECSC or 1049 saved, with the rendition it had; kept, and its buffer reused, for the life of the proxy.</summary>
    private sealed class Saved
    {
        public bool IsSet;
        public int Row;
        public int Column;
        public bool PendingWrap;
        public bool OriginMode;
        public char G0;
        public byte[] Rendition = [];
        public int RenditionLength;
    }

    [InlineArray(Utf8Capacity)]
    private struct Utf8Array
    {
        private byte _first;
    }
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
