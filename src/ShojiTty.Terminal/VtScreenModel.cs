using System.Text;
using Roslyn.Utilities;

namespace ShojiTty.Terminal;

/// <summary>The part of <see cref="ScreenModel"/> that reads and writes escape sequences.</summary>
public sealed partial class ScreenModel : IVtSequenceReceiver
{
    private const string Csi = "\u001b[";

    // DEC Special Graphics (ESC ( 0): what 0x60–0x7E stand for, in order.
    private const string DecSpecialGraphics = "◆▒␉␌␍␊°±␤␋┘┐┌└┼⎺⎻─⎼⎽├┤┴┬│≤≥π≠£·";

    /// <summary>
    /// The escape sequences that draw the screen on a terminal of the same
    /// size, whatever it showed before, and leave it with the program's
    /// cursor, attributes, scroll region and character sets. Which screen
    /// the terminal is on (<see cref="AlternateScreen"/>) and the input modes
    /// (<see cref="ModesFormatted"/>) are the caller's to send.
    /// </summary>
    public string Formatted()
    {
        var sb = new StringBuilder();
        Vt.CursorVisible(sb, false);
        Vt.SgrResetAll(sb);
        sb.Append(Csi).Append('H');
        Vt.EraseScreen(sb);

        var pen = TextAttributes.Defaults;
        for (var row = 0; row < Rows; row++)
        {
            var line = _lines[row];
            var length = line.Length;
            if (length == 0)
            {
                continue;
            }

            Vt.MoveTo(sb, row, 0);
            for (var column = 0; column < length; column++)
            {
                var cell = line.Cells[column];
                if (cell.IsRightHalf)
                {
                    continue;
                }

                Vt.SgrDiff(sb, pen, cell.Attributes);
                pen = cell.Attributes;
                _graphemes.Append(sb, cell);
            }
        }

        FormatState(sb, pen);
        return sb.ToString();
    }

    /// <summary>
    /// The escape sequences that draw the screen on a terminal of the same
    /// size and put that terminal where the program left its own: on the
    /// alternate screen if the program is, with its input modes
    /// (<see cref="Formatted"/>, then <see cref="ModesFormatted"/>).
    /// </summary>
    public string FormattedWithModes() =>
        (AlternateScreen ? Csi + "?1049h" : string.Empty) + Formatted() + ModesFormatted();

    /// <summary>
    /// Copies the screen as it is now into <paramref name="snapshot"/>, to
    /// compare with a later one: <see cref="ScreenChanges"/> writes only what
    /// changed between two, for a terminal that already shows the older.
    /// </summary>
    [PerformanceSensitive(KeystrokeLatency)]
    public void CopyTo(ScreenSnapshot snapshot) => snapshot.Fill(LineSpan, Columns, _graphemes, new TerminalModes
    {
        AlternateScreen = AlternateScreen,
        Printing = Printing,
        Attributes = _attributes,
        CursorRow = _row,
        CursorColumn = _column,
        CursorVisible = CursorVisible,
        CursorShape = CursorShape,
        ApplicationCursorKeys = ApplicationCursorKeys,
        ApplicationKeypad = ApplicationKeypad,
        BracketedPaste = BracketedPaste,
        WantsFocus = WantsFocus,
        Mouse = Mouse,
        SgrMouse = _sgrMouse,
    });

    // In origin mode a terminal cannot be told a row outside the scroll
    // region. A cursor there matters more than the mode, which is left out.
    private PrintingModes Printing
    {
        [PerformanceSensitive(KeystrokeLatency)]
        get => new(_top, _bottom, _originMode && _row >= _top && _row <= _bottom, _autoWrap, _insertMode, _g0, _g1, _shifted);
    }

    /// <summary>
    /// The escape sequences that draw the screen as it was
    /// <paramref name="rowsBack"/> rows back in its history (no further than
    /// the history goes; 0: as it is now), on a terminal of the same size,
    /// with the cursor hidden: what a pane shows while it is scrolled back,
    /// or while text is being chosen in it.
    /// </summary>
    /// <param name="rowsBack">How far back; clamped to <see cref="HistoryCount"/>.</param>
    /// <param name="selection">Cells to draw inverted, in the view's rows and columns from its top left.</param>
    /// <param name="label">Text drawn last at the top right (a position marker such as <c>[5/200]</c>), if any.</param>
    /// <param name="labelStyle">The label's attributes, over the defaults.</param>
    public string FormattedBack(int rowsBack, TextSelection? selection = null, string? label = null, Style labelStyle = default)
    {
        var top = HistoryCount - Math.Clamp(rowsBack, 0, HistoryCount);
        var sb = new StringBuilder();
        Vt.CursorVisible(sb, false);
        Vt.SgrResetAll(sb);
        sb.Append(Csi).Append('H');
        Vt.EraseScreen(sb);

        var pen = TextAttributes.Defaults;
        for (var row = 0; row < Rows; row++)
        {
            var line = LineAt(top + row);
            var width = Math.Min(line.Columns, Columns);
            var (from, to) = selection?.ColumnsOn(row, width) ?? (0, 0);
            var length = Math.Max(Math.Min(line.Length, width), to);
            if (length == 0)
            {
                continue;
            }

            Vt.MoveTo(sb, row, 0);
            for (var column = 0; column < length; column++)
            {
                var cell = line.Cells[column];
                if (cell.IsRightHalf)
                {
                    continue;
                }

                var attributes = column >= from && column < to
                    ? cell.Attributes with { Inverse = !cell.Attributes.Inverse }
                    : cell.Attributes;
                Vt.SgrDiff(sb, pen, attributes);
                pen = attributes;
                _graphemes.Append(sb, cell);
            }
        }

        if (label is { Length: > 0 })
        {
            var labelAttributes = labelStyle.ApplyTo(TextAttributes.Defaults);
            Vt.MoveTo(sb, 0, Math.Max(0, Columns - TextCells.Width(label)));
            Vt.SgrDiff(sb, pen, labelAttributes);
            pen = labelAttributes;
            sb.Append(label);
        }

        Vt.SgrDiff(sb, pen, TextAttributes.Defaults);
        return sb.ToString();
    }

    /// <summary>
    /// The text of the cells <paramref name="selection"/> chooses on the
    /// screen as it was <paramref name="rowsBack"/> rows back, rows joined by
    /// <paramref name="newLine"/>, each without its trailing blanks, as a
    /// terminal copies it. Rows above or below that screen (a selection made
    /// while scrolling) are read from the history and the screen too.
    /// </summary>
    public string TextOf(int rowsBack, TextSelection selection, string newLine)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(newLine);
        var top = HistoryCount - Math.Clamp(rowsBack, 0, HistoryCount);
        var rows = new List<string>();
        for (var row = Math.Max(-top, selection.Start.Row); row <= Math.Min(HistoryCount + Rows - 1 - top, selection.End.Row); row++)
        {
            var line = LineAt(top + row);
            var (from, to) = selection.ColumnsOn(row, Math.Min(line.Columns, Columns));
            var text = new StringBuilder();
            for (var column = Math.Max(0, from); column < to; column++)
            {
                _graphemes.Append(text, line.Cells[column]);
            }

            rows.Add(text.ToString().TrimEnd());
        }

        return string.Join(newLine, rows);
    }

    /// <summary>The escape sequences that put a terminal in the input modes the program asked for: cursor keys, keypad, bracketed paste, focus and mouse reports.</summary>
    public string ModesFormatted()
    {
        var sb = new StringBuilder();
        if (ApplicationCursorKeys)
        {
            sb.Append(Csi).Append("?1h");
        }

        if (ApplicationKeypad)
        {
            sb.Append("\u001b=");
        }

        if (BracketedPaste)
        {
            sb.Append(Csi).Append("?2004h");
        }

        if (WantsFocus)
        {
            sb.Append(Csi).Append("?1004h");
        }

        if (Mouse is { } mouse)
        {
            sb.Append(Csi).Append('?').Append(MouseMode(mouse)).Append('h');
        }

        if (_sgrMouse)
        {
            sb.Append(Csi).Append("?1006h");
        }

        return sb.ToString();
    }

    [PerformanceSensitive(KeystrokeLatency)]
    void IVtSequenceReceiver.Print(Rune character) => Print(Translate(character));

    [PerformanceSensitive(KeystrokeLatency)]
    void IVtSequenceReceiver.PrintAscii(ReadOnlySpan<byte> text)
    {
        if (_insertMode || (_shifted ? _g1 : _g0) == '0')
        {
            foreach (var b in text)
            {
                Print(Translate(new Rune(b)));
            }

            return;
        }

        PrintAscii(text);
    }

    [PerformanceSensitive(KeystrokeLatency)]
    void IVtSequenceReceiver.Control(byte control)
    {
        switch (control)
        {
            case 0x07: // BEL
                Bells++;
                break;
            case 0x08: // BS
                Backspace();
                break;
            case 0x09: // HT
                Tab(1);
                break;
            case 0x0A or 0x0B or 0x0C: // LF, VT, FF
                LineFeed();
                break;
            case 0x0D: // CR
                CarriageReturn();
                break;
            case 0x0E: // SO
                _shifted = true;
                break;
            case 0x0F: // SI
                _shifted = false;
                break;
        }
    }

    [PerformanceSensitive(KeystrokeLatency)]
    void IVtSequenceReceiver.Escape(ReadOnlySpan<char> intermediates, char final)
    {
        if (intermediates.Length == 1)
        {
            switch (intermediates[0], final)
            {
                case ('(', _):
                    _g0 = final;
                    break;
                case (')', _):
                    _g1 = final;
                    break;
                case ('#', '8'):
                    AlignmentTest();
                    break;
            }

            return;
        }

        if (intermediates.Length > 0)
        {
            return;
        }

        switch (final)
        {
            case '7': // DECSC
                SaveCursor();
                break;
            case '8': // DECRC
                RestoreCursor();
                break;
            case 'D': // IND
                LineFeed();
                break;
            case 'E': // NEL
                CarriageReturn();
                LineFeed();
                break;
            case 'M': // RI
                ReverseIndex();
                break;
            case 'H': // HTS
                _tabStops[_column] = true;
                break;
            case 'c': // RIS
                HardReset();
                break;
            case '=': // DECKPAM
                ApplicationKeypad = true;
                break;
            case '>': // DECKPNM
                ApplicationKeypad = false;
                break;
        }
    }

    [PerformanceSensitive(KeystrokeLatency)]
    void IVtSequenceReceiver.ControlSequence(char marker, VtParameters parameters, ReadOnlySpan<char> intermediates, char final)
    {
        if (intermediates.Length > 0)
        {
            if (intermediates is " " && final == 'q' && marker == '\0')
            {
                CursorShape = parameters.Get(0, 0); // DECSCUSR
            }

            return;
        }

        if (marker == '?')
        {
            if (final is 'h' or 'l')
            {
                for (var i = 0; i < parameters.Count; i++)
                {
                    PrivateMode(parameters.Get(i, 0), final == 'h');
                }
            }

            return;
        }

        if (marker != '\0')
        {
            return;
        }

        Dispatch(parameters, final);
    }

    [PerformanceSensitive(KeystrokeLatency)]
    void IVtSequenceReceiver.OperatingSystemCommand(ReadOnlySpan<byte> text)
    {
        // OSC 0 and 2: the title. OSC 8 (hyperlinks) is not kept yet.
        var separator = text.IndexOf((byte)';');
        if (separator > 0 && text[..separator] is [(byte)'0'] or [(byte)'2'])
        {
            SetTitle(text[(separator + 1)..]);
        }
    }

    // A prompt sends the same title every time: it becomes a string only when it changes.
    [PerformanceSensitive(KeystrokeLatency)]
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

    [PerformanceSensitive(KeystrokeLatency)]
    private void Dispatch(VtParameters p, char final)
    {
        var count = p.Count1(0);
        switch (final)
        {
            case '@': InsertCells(count); break; // ICH
            case 'A': CursorUp(count); break; // CUU
            case 'B' or 'e': CursorDown(count); break; // CUD, VPR
            case 'C' or 'a': SetColumn(_column + count); break; // CUF, HPR
            case 'D': SetColumn(_column - count); break; // CUB
            case 'E': CursorDown(count); CarriageReturn(); break; // CNL
            case 'F': CursorUp(count); CarriageReturn(); break; // CPL
            case 'G' or '`': SetColumn(count - 1); break; // CHA, HPA
            case 'H' or 'f': SetPosition(count - 1, p.Count1(1) - 1); break; // CUP, HVP
            case 'I': Tab(count); break; // CHT
            case 'J': EraseDisplay(p.Get(0, 0)); break; // ED
            case 'K': EraseLine(p.Get(0, 0)); break; // EL
            case 'L': InsertLines(count); break; // IL
            case 'M': DeleteLines(count); break; // DL
            case 'P': DeleteCells(count); break; // DCH
            case 'S': ScrollUp(count); break; // SU
            case 'T' when p.Count <= 1: ScrollDown(count); break; // SD (with more parameters it is a mouse report request)
            case 'X': EraseCells(count); break; // ECH
            case 'Z': BackTab(count); break; // CBT
            case 'b': Repeat(count); break; // REP
            case 'd': SetRow(count - 1); break; // VPA
            case 'g': ClearTabs(p.Get(0, 0)); break; // TBC
            case 'h' or 'l': Mode(p, final == 'h'); break; // SM, RM
            case 'm': SelectGraphicRendition(p); break; // SGR
            case 'r': SetScrollRegion(p.Get(0, 0), p.Get(1, 0)); break; // DECSTBM
            case 's': SaveCursor(); break; // SCOSC
            case 'u': RestoreCursor(); break; // SCORC
        }
    }

    [PerformanceSensitive(KeystrokeLatency)]
    private void Mode(VtParameters p, bool on)
    {
        // The only ANSI mode a screen keeps: IRM (4), insert instead of replace.
        const int InsertReplace = 4;
        for (var i = 0; i < p.Count; i++)
        {
            if (p.Get(i, 0) == InsertReplace)
            {
                _insertMode = on;
            }
        }
    }

    [PerformanceSensitive(KeystrokeLatency)]
    private void PrivateMode(int mode, bool on)
    {
        switch (mode)
        {
            case 1: // DECCKM
                ApplicationCursorKeys = on;
                break;
            case 6: // DECOM
                _originMode = on;
                SetPosition(0, 0);
                break;
            case 7: // DECAWM
                _autoWrap = on;
                _pendingWrap &= on;
                break;
            case 25: // DECTCEM
                CursorVisible = on;
                break;
            case 47 or 1047: // the alternate screen
                UseAlternateScreen(on, keepCursor: false);
                break;
            case 1049: // the alternate screen, with the cursor saved and restored
                UseAlternateScreen(on, keepCursor: true);
                break;
            case 66: // DECNKM
                ApplicationKeypad = on;
                break;
            case 1000:
                TrackMouse(MouseTracking.Buttons, on);
                break;
            case 1002:
                TrackMouse(MouseTracking.Drag, on);
                break;
            case 1003:
                TrackMouse(MouseTracking.AllMotion, on);
                break;
            case 1004:
                WantsFocus = on;
                break;
            case 1006:
                _sgrMouse = on;
                break;
            case 2004:
                BracketedPaste = on;
                break;
        }
    }

    // Turning one tracking mode off leaves another that is on.
    [PerformanceSensitive(KeystrokeLatency)]
    private void TrackMouse(MouseTracking tracking, bool on)
    {
        if (on)
        {
            Mouse = tracking;
        }
        else if (Mouse == tracking)
        {
            Mouse = null;
        }
    }

    internal static string MouseMode(MouseTracking tracking) => tracking switch
    {
        MouseTracking.Buttons => "1000",
        MouseTracking.Drag => "1002",
        _ => "1003",
    };

    [PerformanceSensitive(KeystrokeLatency)]
    private Rune Translate(Rune character)
    {
        var set = _shifted ? _g1 : _g0;
        var first = '`';
        return set == '0' && character.Value >= first && character.Value < first + DecSpecialGraphics.Length
            ? new Rune(DecSpecialGraphics[character.Value - first])
            : character;
    }

    [PerformanceSensitive(KeystrokeLatency)]
    private void SelectGraphicRendition(VtParameters p)
    {
        if (p.Count == 0)
        {
            _attributes = TextAttributes.Defaults;
            return;
        }

        for (var i = 0; i < p.Count; i++)
        {
            var code = p.Get(i, 0);
            switch (code)
            {
                case 38 or 48 or 58:
                    i = ExtendedColor(p, i, code);
                    continue;
                case 4 when p.IsSub(i + 1):
                    // 4:0 is no underline; 4:1 to 4:5 are underline styles, all underline here.
                    _attributes = _attributes with { Underline = p.Get(i + 1, 0) != 0 };
                    break;
                default:
                    Rendition(code);
                    break;
            }

            while (p.IsSub(i + 1))
            {
                i++;
            }
        }
    }

    [PerformanceSensitive(KeystrokeLatency)]
    private void Rendition(int code)
    {
        var a = _attributes;
        _attributes = code switch
        {
            0 => TextAttributes.Defaults,
            1 => a with { Bold = true },
            2 => a with { Dim = true },
            3 => a with { Italic = true },
            4 or 21 => a with { Underline = true },
            5 or 6 => a with { Blink = true },
            7 => a with { Inverse = true },
            8 => a with { Hidden = true },
            9 => a with { Strikethrough = true },
            22 => a with { Bold = false, Dim = false },
            23 => a with { Italic = false },
            24 => a with { Underline = false },
            25 => a with { Blink = false },
            27 => a with { Inverse = false },
            28 => a with { Hidden = false },
            29 => a with { Strikethrough = false },
            >= 30 and <= 37 => a with { Foreground = Color.Basic(code - 30) },
            39 => a with { Foreground = Color.Default },
            >= 40 and <= 47 => a with { Background = Color.Basic(code - 40) },
            49 => a with { Background = Color.Default },
            53 => a with { Overline = true },
            55 => a with { Overline = false },
            59 => a with { UnderlineColor = Color.Default },
            >= 90 and <= 97 => a with { Foreground = Color.Basic(code - 90 + 8) },
            >= 100 and <= 107 => a with { Background = Color.Basic(code - 100 + 8) },
            _ => a,
        };
    }

    // 38, 48 and 58 take a colour: 5;n or 2;r;g;b, or the same with colons,
    // where 2 may carry a colour space before r (38:2::r:g:b). Returns the
    // index of the colour's last parameter.
    [PerformanceSensitive(KeystrokeLatency)]
    private int ExtendedColor(VtParameters p, int i, int code)
    {
        const int Indexed = 5;
        const int Direct = 2;
        Color? color = null;
        int last;
        if (p.IsSub(i + 1))
        {
            last = i + 1;
            while (p.IsSub(last + 1))
            {
                last++;
            }

            var kind = p.Get(i + 1, 0);
            var values = last - (i + 1); // what follows the kind
            if (kind == Indexed && values >= 1)
            {
                color = Color.Indexed(Channel(p, i + 2));
            }
            else if (kind == Direct && values >= 3)
            {
                var red = last - 2; // a colour space, when there is one, comes before
                color = Color.FromRgb(Channel(p, red), Channel(p, red + 1), Channel(p, red + 2));
            }
        }
        else
        {
            var kind = p.Get(i + 1, 0);
            if (kind == Indexed)
            {
                color = Color.Indexed(Channel(p, i + 2));
                last = i + 2;
            }
            else if (kind == Direct)
            {
                color = Color.FromRgb(Channel(p, i + 2), Channel(p, i + 3), Channel(p, i + 4));
                last = i + 4;
            }
            else
            {
                last = i + 1;
            }
        }

        if (color is { } value)
        {
            _attributes = code switch
            {
                38 => _attributes with { Foreground = value },
                48 => _attributes with { Background = value },
                _ => _attributes with { UnderlineColor = value },
            };
        }

        return last;
    }

    [PerformanceSensitive(KeystrokeLatency)]
    private static byte Channel(VtParameters p, int index) => (byte)Math.Clamp(p.Get(index, 0), 0, byte.MaxValue);

    // After the cells: what the program had set up, so its next output lands as it would have.
    private void FormatState(StringBuilder sb, TextAttributes pen)
    {
        Printing.Set(sb, Rows);
        Vt.SgrDiff(sb, pen, _attributes);
        Vt.MoveTo(sb, Printing.Origin ? _row - _top : _row, _column);
        if (CursorShape != 0)
        {
            sb.Append(Csi).Append(CursorShape).Append(" q");
        }

        if (CursorVisible)
        {
            Vt.CursorVisible(sb, true);
        }
    }
}
