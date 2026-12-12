using System.Text;

namespace ShojiTty.Terminal;

/// <summary>
/// Parses the terminal's input stream into key and mouse events and query
/// answers. Part of the Vt layer: one of the only files allowed to contain
/// the escape character.
/// </summary>
/// <remarks>
/// Push-based: <see cref="Feed"/> each character as it arrives. A lone ESC is
/// ambiguous (the Escape key, or the start of a sequence that has not fully
/// arrived), so it is held until more input comes or <see cref="Flush"/> is
/// called after a short quiet period.
/// </remarks>
internal sealed class VtInputParser
{
    private const char Esc = '\u001b';
    private const char Bel = '\u0007';

    private enum State { Ground, Escape, Csi, Ss3, Dcs, DcsEscape, Osc, OscEscape }

    private readonly StringBuilder _seq = new();
    private State _state = State.Ground;

    /// <summary>A partial sequence is being held (e.g. a lone ESC).</summary>
    public bool HasPending => _state != State.Ground;

    /// <summary>Feeds one character; returns what it completed, if anything.</summary>
    public IEnumerable<object> Feed(char c)
    {
        switch (_state)
        {
            case State.Ground:
                if (c == Esc)
                {
                    _state = State.Escape;
                    yield break;
                }

                yield return Plain(c, KeyModifiers.None);
                break;

            case State.Escape:
                switch (c)
                {
                    case '[': Begin(State.Csi); break;
                    case 'O': Begin(State.Ss3); break;
                    case 'P': Begin(State.Dcs); break;
                    case ']': Begin(State.Osc); break;
                    case Esc:
                        yield return new KeyInput(KeyCode.Escape); // ESC ESC: first is the key
                        break;
                    default:
                        _state = State.Ground;
                        yield return Plain(c, KeyModifiers.Alt);   // ESC x = Alt-x
                        break;
                }

                break;

            case State.Csi:
                if (c >= 0x40 && c <= 0x7E)
                {
                    _state = State.Ground;
                    yield return InterpretCsi(_seq.ToString(), c);
                }
                else
                {
                    _seq.Append(c);
                }

                break;

            case State.Ss3:
                _state = State.Ground;
                yield return c switch
                {
                    'P' => new KeyInput(KeyCode.F1),
                    'Q' => new KeyInput(KeyCode.F2),
                    'R' => new KeyInput(KeyCode.F3),
                    'S' => new KeyInput(KeyCode.F4),
                    'A' => new KeyInput(KeyCode.Up),
                    'B' => new KeyInput(KeyCode.Down),
                    'C' => new KeyInput(KeyCode.Right),
                    'D' => new KeyInput(KeyCode.Left),
                    'H' => new KeyInput(KeyCode.Home),
                    'F' => new KeyInput(KeyCode.End),
                    _ => new KeyInput(KeyCode.Character, c, KeyModifiers.Alt),
                };
                break;

            case State.Dcs:
                if (c == Esc) { _state = State.DcsEscape; } else { _seq.Append(c); }
                break;

            case State.DcsEscape:
                if (c == '\\')
                {
                    _state = State.Ground;
                    yield return new DcsReply(_seq.ToString());
                }
                else
                {
                    _seq.Append(Esc).Append(c);
                    _state = State.Dcs;
                }

                break;

            case State.Osc:
                if (c == Bel)
                {
                    _state = State.Ground;
                    yield return new OscReply(_seq.ToString());
                }
                else if (c == Esc) { _state = State.OscEscape; }
                else { _seq.Append(c); }

                break;

            case State.OscEscape:
                if (c == '\\')
                {
                    _state = State.Ground;
                    yield return new OscReply(_seq.ToString());
                }
                else
                {
                    _seq.Append(Esc).Append(c);
                    _state = State.Osc;
                }

                break;
        }
    }

    /// <summary>
    /// Called after a quiet period: a held lone ESC was the Escape key. An
    /// incomplete longer sequence is dropped.
    /// </summary>
    public IEnumerable<object> Flush()
    {
        var wasEscape = _state == State.Escape;
        _state = State.Ground;
        _seq.Clear();
        if (wasEscape)
        {
            yield return new KeyInput(KeyCode.Escape);
        }
    }

    private void Begin(State state)
    {
        _seq.Clear();
        _state = state;
    }

    private static KeyInput Plain(char c, KeyModifiers mods) => c switch
    {
        '\r' or '\n' => new KeyInput(KeyCode.Enter, '\0', mods),
        '\t' => new KeyInput(KeyCode.Tab, '\0', mods),
        '\b' or '\u007f' => new KeyInput(KeyCode.Backspace, '\0', mods),
        Esc => new KeyInput(KeyCode.Escape, '\0', mods),
        '\0' => new KeyInput(KeyCode.Character, ' ', mods | KeyModifiers.Control),
        < ' ' => new KeyInput(KeyCode.Character, (char)('a' + c - 1), mods | KeyModifiers.Control),
        _ => new KeyInput(KeyCode.Character, c, mods),
    };

    private static object InterpretCsi(string body, char final)
    {
        char? prefix = body.Length > 0 && "?<>=".Contains(body[0], StringComparison.Ordinal) ? body[0] : null;
        var rest = prefix is null ? body : body[1..];
        var split = rest.Length;
        while (split > 0 && rest[split - 1] >= 0x20 && rest[split - 1] <= 0x2F)
        {
            split--;
        }

        var reply = new CsiReply(prefix, rest[..split], rest[split..], final);

        if (prefix == '<' && (final == 'M' || final == 'm'))
        {
            return Mouse(reply.Numbers(), final == 'M') ?? (object)reply;
        }

        if (prefix is not null || reply.Intermediates.Length > 0)
        {
            return reply; // keys never have a prefix or intermediates
        }

        var n = reply.Numbers();
        var mods = n.Length >= 2 ? Modifiers(n[1]) : KeyModifiers.None;
        KeyCode? key = final switch
        {
            'A' => KeyCode.Up,
            'B' => KeyCode.Down,
            'C' => KeyCode.Right,
            'D' => KeyCode.Left,
            'H' => KeyCode.Home,
            'F' => KeyCode.End,
            'P' => KeyCode.F1,
            'Q' => KeyCode.F2,
            'S' => KeyCode.F4,
            'Z' => KeyCode.Tab,
            '~' when n.Length >= 1 => n[0] switch
            {
                1 or 7 => KeyCode.Home,
                2 => KeyCode.Insert,
                3 => KeyCode.Delete,
                4 or 8 => KeyCode.End,
                5 => KeyCode.PageUp,
                6 => KeyCode.PageDown,
                15 => KeyCode.F5,
                17 => KeyCode.F6,
                18 => KeyCode.F7,
                19 => KeyCode.F8,
                20 => KeyCode.F9,
                21 => KeyCode.F10,
                23 => KeyCode.F11,
                24 => KeyCode.F12,
                _ => null,
            },
            // 'R' is F3 with modifiers OR a cursor position report; the
            // dispatcher decides, depending on whether a query is pending.
            _ => null,
        };

        if (key is null)
        {
            return reply;
        }

        if (final == 'Z')
        {
            mods |= KeyModifiers.Shift; // CSI Z is Shift-Tab
        }

        return new KeyInput(key.Value, '\0', mods);
    }

    /// <summary>xterm modifier parameter: 1 + shift(1) + alt(2) + ctrl(4).</summary>
    internal static KeyModifiers Modifiers(int parameter) =>
        parameter <= 1 ? KeyModifiers.None : (KeyModifiers)((parameter - 1) & 7);

    private static MouseInput? Mouse(int[] n, bool press)
    {
        if (n.Length < 3)
        {
            return null;
        }

        var b = n[0];
        var mods = KeyModifiers.None;
        if ((b & 4) != 0) { mods |= KeyModifiers.Shift; }
        if ((b & 8) != 0) { mods |= KeyModifiers.Alt; }
        if ((b & 16) != 0) { mods |= KeyModifiers.Control; }

        var row = n[2] - 1;
        var column = n[1] - 1;
        if ((b & 64) != 0)
        {
            return new MouseInput((b & 1) == 0 ? MouseAction.WheelUp : MouseAction.WheelDown, MouseButton.None, row, column, mods);
        }

        var action = (b & 32) != 0 ? MouseAction.Move : press ? MouseAction.Press : MouseAction.Release;
        return new MouseInput(action, (MouseButton)(b & 3), row, column, mods);
    }
}

/// <summary>Encodes keys reported by <see cref="Console.ReadKey(bool)"/> as the VT input they stand for.</summary>
internal static class VtKeyEncoder
{
    /// <summary>
    /// The VT input for a key: its character, or the sequence a terminal
    /// sends for it. Normalises console key events into one stream the
    /// parser understands, on every platform.
    /// </summary>
    public static string Encode(ConsoleKeyInfo key)
    {
        var alt = key.Modifiers.HasFlag(ConsoleModifiers.Alt);
        if (key.KeyChar != '\0')
        {
            return alt ? $"\u001b{key.KeyChar}" : key.KeyChar.ToString();
        }

        var m = 1 + (key.Modifiers.HasFlag(ConsoleModifiers.Shift) ? 1 : 0) + (alt ? 2 : 0) +
                (key.Modifiers.HasFlag(ConsoleModifiers.Control) ? 4 : 0);
        string Csi(char final) => m == 1 ? $"\u001b[{final}" : $"\u001b[1;{m}{final}";
        string Tilde(int n) => m == 1 ? $"\u001b[{n}~" : $"\u001b[{n};{m}~";

        return key.Key switch
        {
            ConsoleKey.UpArrow => Csi('A'),
            ConsoleKey.DownArrow => Csi('B'),
            ConsoleKey.RightArrow => Csi('C'),
            ConsoleKey.LeftArrow => Csi('D'),
            ConsoleKey.Home => Csi('H'),
            ConsoleKey.End => Csi('F'),
            ConsoleKey.Insert => Tilde(2),
            ConsoleKey.Delete => Tilde(3),
            ConsoleKey.PageUp => Tilde(5),
            ConsoleKey.PageDown => Tilde(6),
            ConsoleKey.F1 => Csi('P'),
            ConsoleKey.F2 => Csi('Q'),
            ConsoleKey.F3 => m == 1 ? "\u001bOR" : Csi('R'),
            ConsoleKey.F4 => Csi('S'),
            ConsoleKey.F5 => Tilde(15),
            ConsoleKey.F6 => Tilde(17),
            ConsoleKey.F7 => Tilde(18),
            ConsoleKey.F8 => Tilde(19),
            ConsoleKey.F9 => Tilde(20),
            ConsoleKey.F10 => Tilde(21),
            ConsoleKey.F11 => Tilde(23),
            ConsoleKey.F12 => Tilde(24),
            _ => string.Empty,
        };
    }
}
