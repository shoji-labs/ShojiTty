using System.Globalization;
using System.Text;
using Roslyn.Utilities;

namespace ShojiTty.Terminal;

/// <summary>
/// VT escape-sequence encoding. THE ONLY PLACE IN THE LIBRARY THAT CONTAINS
/// THE ESCAPE CHARACTER: a test fails the build if one appears in any other
/// source file. Everything above this layer works with positions, styles and
/// scopes, never with sequences.
/// </summary>
/// <remarks>
/// All coordinates passed in are 0-based; VT is 1-based, and the conversion
/// happens here and nowhere else.
/// </remarks>
internal static class Vt
{
    private const char Esc = '\u001b';
    private const string Csi = "\u001b[";
    private const char Bel = '\u0007';

    // --- cursor ----------------------------------------------------------

    /// <summary>CUP: move to an absolute position (not confined by margins).</summary>
    public static void MoveTo(StringBuilder sb, int row, int column) =>
        sb.Append(Csi).Append(row + 1).Append(';').Append(column + 1).Append('H');

    /// <summary>DECTCEM: show or hide the cursor.</summary>
    public static void CursorVisible(StringBuilder sb, bool visible) =>
        sb.Append(Csi).Append("?25").Append(visible ? 'h' : 'l');

    /// <summary>CR LF: column 0, then down one row (scrolling at the bottom margin).</summary>
    public static void NewLine(StringBuilder sb) => sb.Append('\r').Append('\n');

    // --- erasing ---------------------------------------------------------

    /// <summary>ED 2: erase the whole screen (fills with the current background).</summary>
    public static void EraseScreen(StringBuilder sb) => sb.Append(Csi).Append("2J");

    /// <summary>EL 0: erase from the cursor to the end of the line.</summary>
    public static void EraseToEndOfLine(StringBuilder sb) => sb.Append(Csi).Append('K');

    // --- screen state ----------------------------------------------------

    /// <summary>DECSTBM: rows top..bottom (inclusive, 0-based) scroll; null resets to the full screen.</summary>
    public static void ScrollRegion(StringBuilder sb, int? top, int? bottom)
    {
        if (top is null || bottom is null)
        {
            sb.Append(Csi).Append('r');
        }
        else
        {
            sb.Append(Csi).Append(top.Value + 1).Append(';').Append(bottom.Value + 1).Append('r');
        }
    }

    /// <summary>Mode 1049: switch to (and clear) the alternate screen, or back to the main one.</summary>
    public static void AlternateScreen(StringBuilder sb, bool enable) =>
        sb.Append(Csi).Append("?1049").Append(enable ? 'h' : 'l');

    /// <summary>Mouse reporting: button events (1000), drag (1002) or all motion (1003), SGR-encoded (1006).</summary>
    public static void Mouse(StringBuilder sb, MouseTracking tracking, bool enable)
    {
        var mode = tracking switch
        {
            MouseTracking.Buttons => "1000",
            MouseTracking.Drag => "1002",
            MouseTracking.AllMotion => "1003",
            _ => throw new ArgumentOutOfRangeException(nameof(tracking)),
        };
        var final = enable ? 'h' : 'l';
        // Enable the encoding after the tracking mode, disable it before.
        if (enable)
        {
            sb.Append(Csi).Append('?').Append(mode).Append(final);
            sb.Append(Csi).Append("?1006").Append(final);
        }
        else
        {
            sb.Append(Csi).Append("?1006").Append(final);
            sb.Append(Csi).Append('?').Append(mode).Append(final);
        }
    }

    /// <summary>Mode 2026: begin or end a synchronized update.</summary>
    public static void SynchronizedUpdate(StringBuilder sb, bool begin) =>
        sb.Append(Csi).Append("?2026").Append(begin ? 'h' : 'l');

    /// <summary>OSC 9;4: the terminal's progress indicator (tab ring and taskbar in Windows Terminal).</summary>
    public static void Progress(StringBuilder sb, ProgressState state, int percent)
    {
        sb.Append(Esc).Append("]9;4;").Append((int)state).Append(';')
          .Append(Math.Clamp(percent, 0, 100)).Append(Bel);
    }

    /// <summary>OSC 52: puts <paramref name="text"/> on the terminal's clipboard (works over SSH; the terminal may ask the user, or refuse).</summary>
    public static void Clipboard(StringBuilder sb, string text) =>
        sb.Append(Esc).Append("]52;c;").Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(text))).Append(Bel);

    /// <summary>OSC 52 with <c>?</c>: asks the terminal what its clipboard holds (it may ask the user, or not answer).</summary>
    public static void ClipboardQuery(StringBuilder sb) => sb.Append(Esc).Append("]52;c;?").Append(Bel);

    /// <summary>DECAWM: auto-wrap at the right margin on or off. Off, text past the last column overwrites it instead of wrapping.</summary>
    public static void AutoWrap(StringBuilder sb, bool on) =>
        sb.Append(Csi).Append("?7").Append(on ? 'h' : 'l');

    // --- foreign text (a prompt's output) ----------------------------------

    /// <summary>
    /// Reduces text written by someone else (a <c>prompt</c> function,
    /// oh-my-posh) to what can be drawn on one row: printable text and SGR
    /// sequences. Every other sequence goes: cursor moves, erases, OSC (window
    /// titles, hyperlinks, progress), DCS/APC/PM/SOS strings, charset
    /// designations, C1 controls; tabs become spaces. Only the first line
    /// with visible text is kept (a prompt may start with a blank line and
    /// end with a second line).
    /// </summary>
    public static string SanitizeForeign(string raw)
    {
        var line = new StringBuilder();
        var visible = false;
        var i = 0;
        while (i < raw.Length)
        {
            var c = raw[i];
            if (c == Esc || c == '\u009b' || c == '\u009d' || c == '\u0090' || c == '\u0098' || c == '\u009e' || c == '\u009f')
            {
                var introducer = c == Esc ? (i + 1 < raw.Length ? raw[i + 1] : '\0') : (char)(c - 0x40);
                var start = c == Esc ? i + 2 : i + 1;
                if (introducer == '[')
                {
                    var end = start;
                    while (end < raw.Length && raw[end] >= 0x30 && raw[end] <= 0x3F) { end++; }
                    var parameters = raw[start..end];
                    var intermediates = end;
                    while (end < raw.Length && raw[end] >= 0x20 && raw[end] <= 0x2F) { end++; }
                    if (end >= raw.Length)
                    {
                        break; // unterminated: nothing after it can be trusted
                    }

                    if (raw[end] == 'm' && end == intermediates && IsSgrParameters(parameters))
                    {
                        line.Append(Csi).Append(parameters).Append('m');
                    }

                    i = end + 1;
                }
                else if (introducer is ']' or 'P' or 'X' or '^' or '_')
                {
                    // A string: up to BEL (OSC only) or ST (ESC \, or C1 0x9C).
                    var end = start;
                    while (end < raw.Length && raw[end] != Bel && raw[end] != '\u009c' && !(raw[end] == Esc && end + 1 < raw.Length && raw[end + 1] == '\\'))
                    {
                        end++;
                    }

                    i = end >= raw.Length ? end : raw[end] == Esc ? end + 2 : end + 1;
                }
                else if (introducer is >= ' ' and <= '/')
                {
                    // ESC, intermediates, final (e.g. a charset designation).
                    var end = start;
                    while (end < raw.Length && raw[end] >= 0x20 && raw[end] <= 0x2F) { end++; }
                    i = end + 1;
                }
                else
                {
                    i = start; // ESC and one character (ESC 7, ESC =, ...)
                }

                continue;
            }

            if (c is '\n' or '\r')
            {
                if (visible)
                {
                    break;
                }

                line.Clear(); // a blank line: start again
                i++;
                continue;
            }

            if (c == '\t')
            {
                c = ' ';
            }
            else if (char.IsControl(c))
            {
                i++;
                continue;
            }

            visible |= !char.IsWhiteSpace(c);
            line.Append(c);
            i++;
        }

        return visible ? line.ToString() : string.Empty;
    }

    /// <summary>
    /// The target of the first hyperlink (OSC 8) in raw terminal output, or
    /// null: the end-of-link OSC 8 (empty URI) is skipped.
    /// </summary>
    public static string? FirstHyperlink(string raw)
    {
        var i = 0;
        while (i < raw.Length)
        {
            int start;
            if (raw[i] == Esc && i + 1 < raw.Length && raw[i + 1] == ']')
            {
                start = i + 2;
            }
            else if (raw[i] == '\u009d')
            {
                start = i + 1;
            }
            else
            {
                i++;
                continue;
            }

            var end = start;
            while (end < raw.Length && raw[end] != Bel && raw[end] != '\u009c' && !(raw[end] == Esc && end + 1 < raw.Length && raw[end + 1] == '\\'))
            {
                end++;
            }

            // OSC 8 ; params ; URI
            var body = raw[start..end];
            if (body.StartsWith("8;", StringComparison.Ordinal))
            {
                var separator = body.IndexOf(';', 2);
                if (separator >= 0 && separator + 1 < body.Length)
                {
                    return body[(separator + 1)..];
                }
            }

            i = end + 1;
        }

        return null;
    }

    /// <summary>
    /// Splits sanitized foreign text at its full resets (<c>SGR 0</c>, or
    /// <c>SGR</c> with no parameters): each piece after the first starts with
    /// its reset, so it carries all of its own attributes.
    /// </summary>
    public static List<string> SplitAtResets(string sanitized)
    {
        var pieces = new List<string>();
        var start = 0;
        var i = 0;
        while (i < sanitized.Length)
        {
            if (sanitized[i] == Esc)
            {
                var end = sanitized.IndexOf('m', i);
                var parameters = sanitized[(i + 2)..end];
                if (i > start && (parameters.Length == 0 || parameters == "0" || parameters.StartsWith("0;", StringComparison.Ordinal)))
                {
                    pieces.Add(sanitized[start..i]);
                    start = i;
                }

                i = end + 1;
            }
            else
            {
                i++;
            }
        }

        if (start < sanitized.Length)
        {
            pieces.Add(sanitized[start..]);
        }

        return pieces;
    }

    /// <summary>Sanitized foreign text without its SGR sequences: what it shows.</summary>
    public static string StripSgr(string sanitized)
    {
        var text = new StringBuilder(sanitized.Length);
        for (var i = 0; i < sanitized.Length; i++)
        {
            if (sanitized[i] == Esc)
            {
                i = sanitized.IndexOf('m', i);
            }
            else
            {
                text.Append(sanitized[i]);
            }
        }

        return text.ToString();
    }

    /// <summary>
    /// The words a program's output stream puts on screen, for finding text
    /// in it (not for drawing): printable characters kept; a cursor-forward
    /// (<c>CSI n C</c>, how ConPTY writes a run of spaces) becomes that many
    /// spaces; line feeds, carriage returns and cursor positioning become line
    /// breaks; every other sequence and control is dropped.
    /// </summary>
    public static string ScreenWords(string stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var text = new StringBuilder(stream.Length);
        for (var i = 0; i < stream.Length; i++)
        {
            var c = stream[i];
            if (c == Esc && i + 1 < stream.Length)
            {
                i = stream[i + 1] switch
                {
                    '[' => SkipCsi(stream, i + 2, text),
                    ']' => SkipString(stream, i + 2),
                    _ => i + 1,
                };
            }
            else if (c is '\n' or '\r')
            {
                text.Append('\n');
            }
            else if (!char.IsControl(c))
            {
                text.Append(c);
            }
        }

        return text.ToString();
    }

    // A CSI from its parameters: a cursor-forward adds its spaces, a move to a
    // row a line break. Returns the index of its final byte.
    private static int SkipCsi(string stream, int start, StringBuilder text)
    {
        var end = start;
        while (end < stream.Length && stream[end] is < '@' or > '~')
        {
            end++;
        }

        if (end >= stream.Length)
        {
            return stream.Length - 1;
        }

        var parameters = stream[start..end];
        switch (stream[end])
        {
            case 'C':
                text.Append(' ', int.TryParse(parameters, NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count > 0 ? count : 1);
                break;
            case 'H' or 'f' or 'd' or 'E' or 'F':
                text.Append('\n');
                break;
        }

        return end;
    }

    // An OSC (or other string) up to its BEL or ST; returns the index of its last character.
    private static int SkipString(string stream, int start)
    {
        for (var i = start; i < stream.Length; i++)
        {
            if (stream[i] == '\a')
            {
                return i;
            }

            if (stream[i] == Esc && i + 1 < stream.Length && stream[i + 1] == '\\')
            {
                return i + 1;
            }
        }

        return stream.Length - 1;
    }

    private static bool IsSgrParameters(string parameters)
    {
        foreach (var p in parameters)
        {
            if (p is not ((>= '0' and <= '9') or ';' or ':'))
            {
                return false;
            }
        }

        return true;
    }
    // --- queries (answers arrive on the input stream) ---------------------

    /// <summary>DECRQM: request the state of private mode <paramref name="mode"/>.</summary>
    public static void QueryMode(StringBuilder sb, int mode) =>
        sb.Append(Csi).Append('?').Append(mode).Append("$p");

    /// <summary>DECRQSS for DECSTBM: request the scroll margins.</summary>
    public static void QueryScrollRegion(StringBuilder sb) =>
        sb.Append(Esc).Append("P$qr").Append(Esc).Append('\\');

    /// <summary>CPR: request the cursor position.</summary>
    public static void QueryCursor(StringBuilder sb) => sb.Append(Csi).Append("6n");

    /// <summary>DA1: primary device attributes. Every terminal answers; used as the fence.</summary>
    public static void QueryDeviceAttributes(StringBuilder sb) => sb.Append(Csi).Append('c');

    /// <summary>XTVERSION: the terminal's name and version.</summary>
    public static void QueryVersion(StringBuilder sb) => sb.Append(Csi).Append(">q");

    /// <summary>XTWINOPS 16: the size of a character cell in pixels.</summary>
    public static void QueryCellSize(StringBuilder sb) => sb.Append(Csi).Append("16t");

    // --- hyperlinks (OSC 8) -----------------------------------------------

    /// <summary>
    /// OSC 8: from here on, text links to <paramref name="uri"/> (null ends the
    /// link). Terminated with ST (ESC \), as the spec recommends over BEL.
    /// The caller guarantees the URI and id are printable ASCII.
    /// </summary>
    public static void Hyperlink(StringBuilder sb, string? uri, string? id)
    {
        sb.Append(Esc).Append("]8;");
        if (uri is not null && id is not null)
        {
            sb.Append("id=").Append(id);
        }

        sb.Append(';').Append(uri).Append(Esc).Append('\\');
    }

    // --- text attributes (SGR) -------------------------------------------

    /// <summary>
    /// The minimal SGR sequence that changes <paramref name="from"/> into
    /// <paramref name="to"/>, using only targeted resets (39, 49, 22, 24...).
    /// Emits nothing when they are equal. Never emits SGR 0.
    /// </summary>
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    public static void SgrDiff(StringBuilder sb, TextAttributes from, TextAttributes to)
    {
        if (from == to)
        {
            return;
        }

        sb.Append(Csi);
        var codes = sb.Length; // each code ends with a semicolon; the last one becomes the m

        // Bold and dim share one reset (22), which clears both: if either has
        // to go off, reset both and re-enable whichever must stay on.
        var reset = (from.Bold && !to.Bold) || (from.Dim && !to.Dim);
        if (reset) { Code(sb, 22); }
        if (to.Bold && (reset || !from.Bold)) { Code(sb, 1); }
        if (to.Dim && (reset || !from.Dim)) { Code(sb, 2); }

        Flag(sb, from.Italic, to.Italic, 3, 23);
        Flag(sb, from.Underline, to.Underline, 4, 24);
        Flag(sb, from.Blink, to.Blink, 5, 25);
        Flag(sb, from.Inverse, to.Inverse, 7, 27);
        Flag(sb, from.Hidden, to.Hidden, 8, 28);
        Flag(sb, from.Strikethrough, to.Strikethrough, 9, 29);
        Flag(sb, from.Overline, to.Overline, 53, 55);

        if (from.Foreground != to.Foreground) { ColorCode(sb, to.Foreground, 30, 90, 38, 39); }
        if (from.Background != to.Background) { ColorCode(sb, to.Background, 40, 100, 48, 49); }
        if (from.UnderlineColor != to.UnderlineColor) { UnderlineColorCode(sb, to.UnderlineColor); }

        System.Diagnostics.Debug.Assert(sb.Length > codes, "different attributes with no code between them");
        sb.Length--;
        sb.Append('m');
    }
    /// <summary>SGR 0: reset every attribute. Only for session boundaries.</summary>
    public static void SgrResetAll(StringBuilder sb) => sb.Append(Csi).Append("0m");

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private static void Code(StringBuilder sb, int code) => sb.Append(code).Append(';');

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private static void Flag(StringBuilder sb, bool from, bool to, int on, int off)
    {
        if (from != to)
        {
            Code(sb, to ? on : off);
        }
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private static void ColorCode(StringBuilder sb, Color c, int basicBase, int brightBase, int extended, int reset)
    {
        switch (c.Kind)
        {
            case ColorKind.Default:
                Code(sb, reset);
                break;
            case ColorKind.Basic:
                Code(sb, c.Index < 8 ? basicBase + c.Index : brightBase + c.Index - 8);
                break;
            default:
                ExtendedColorCode(sb, c, extended);
                break;
        }
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private static void UnderlineColorCode(StringBuilder sb, Color c)
    {
        if (c.Kind == ColorKind.Default)
        {
            Code(sb, 59);
        }
        else
        {
            ExtendedColorCode(sb, c, 58);
        }
    }

    // 5;n for a palette entry, 2;r;g;b for the rest.
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private static void ExtendedColorCode(StringBuilder sb, Color c, int extended)
    {
        Code(sb, extended);
        if (c.Kind is ColorKind.Basic or ColorKind.Indexed)
        {
            Code(sb, 5);
            Code(sb, c.Index);
        }
        else
        {
            Code(sb, 2);
            Code(sb, c.R);
            Code(sb, c.G);
            Code(sb, c.B);
        }
    }
}
