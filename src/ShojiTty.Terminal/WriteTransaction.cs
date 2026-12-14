using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;

namespace ShojiTty.Terminal;

/// <summary>
/// One frame of terminal output. Commands are recorded in memory; nothing
/// reaches the terminal until <see cref="Dispose"/>, which sends the whole
/// frame with a single write. There is no separate commit: disposing is
/// committing.
/// </summary>
/// <remarks>
/// <para>
/// Every operation that changes state which must later be undone ("push" or
/// "open") returns a scope; disposing the scope undoes exactly that change.
/// Scopes close in LIFO order, and <see cref="Dispose"/> throws
/// <see cref="UnclosedScopeException"/>, sending nothing, if any is still
/// open.
/// </para>
/// <para>
/// If an exception leaves the <c>using</c> block early, what was recorded up
/// to that point is sent. The terminal model is updated with exactly what was
/// sent, so it stays consistent with the screen.
/// </para>
/// </remarks>
public sealed class WriteTransaction : IDisposable
{
    private readonly Terminal _terminal;
    private readonly StringBuilder _buffer = new();
    private readonly List<TransactionScope> _scopes = [];
    private bool _disposed;

    internal WriteTransaction(Terminal terminal, TerminalState snapshot)
    {
        _terminal = terminal;
        State = snapshot;
    }

    /// <summary>The working copy of the terminal model, applied when the frame is sent.</summary>
    internal TerminalState State { get; }

    internal StringBuilder Buffer => _buffer;

    /// <summary>The transaction has ended and released the terminal.</summary>
    internal bool IsDisposed => _disposed;

    /// <summary>The terminal size.</summary>
    public TerminalSize Size => State.Size;

    /// <summary>Where the cursor will be when this frame is sent.</summary>
    public CellPosition Cursor => new(State.Row, State.Column);

    /// <summary>Moves the cursor to an absolute position (0-based). Not confined by scroll margins.</summary>
    public void MoveTo(int row, int column)
    {
        ThrowIfEnded();
        ArgumentOutOfRangeException.ThrowIfNegative(row);
        ArgumentOutOfRangeException.ThrowIfNegative(column);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(row, State.Size.Height);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(column, State.Size.Width);
        Vt.MoveTo(_buffer, row, column);
        State.Row = row;
        State.Column = column;
        State.PendingWrap = false;
        State.CursorKnown = true;
    }

    /// <summary>
    /// Writes text at the cursor in the current style, tracking the cursor
    /// exactly as the terminal will (cell widths, wrap at the last column,
    /// scrolling at the bottom margin). Control characters are rejected: use
    /// <see cref="NewLine"/> and <see cref="MoveTo"/>.
    /// </summary>
    public void Write(string text)
    {
        ThrowIfEnded();
        ArgumentNullException.ThrowIfNull(text);
        var width = State.Size.Width;
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsControl(rune))
            {
                throw new ArgumentException(
                    $"Control character U+{rune.Value:X4} in text; use NewLine() or MoveTo() instead.", nameof(text));
            }

            var cells = CellWidth.Of(rune);
            if (cells > 0 && (State.PendingWrap || State.Column + cells > width))
            {
                // The terminal's autowrap: column 0 of the next line, which
                // scrolls the region when the cursor is on its bottom row.
                State.Column = 0;
                State.LineFeed();
            }

            _buffer.Append(rune.ToString());
            State.Column += cells;
            if (State.Column >= width)
            {
                // Last column written: the cursor stays there, wrap pending.
                State.Column = width - 1;
                State.PendingWrap = true;
            }
        }
    }

    /// <summary>
    /// Carriage return and line feed. On the bottom row of the scroll region
    /// this scrolls the region; elsewhere it just moves down.
    /// </summary>
    public void NewLine()
    {
        ThrowIfEnded();
        Vt.NewLine(_buffer);
        State.Column = 0;
        State.LineFeed();
    }

    /// <summary>Erases the whole screen with the current background. The cursor does not move.</summary>
    public void EraseScreen()
    {
        ThrowIfEnded();
        Vt.EraseScreen(_buffer);
    }

    /// <summary>Erases from the cursor to the end of the line with the current background.</summary>
    public void EraseToEndOfLine()
    {
        ThrowIfEnded();
        Vt.EraseToEndOfLine(_buffer);
    }

    /// <summary>Puts <paramref name="text"/> on the terminal's clipboard (OSC 52: works over SSH, where the system's clipboard is the other end's).</summary>
    public void SetClipboard(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        ThrowIfEnded();
        Vt.Clipboard(_buffer, text);
    }

    /// <summary>Asks the terminal what its clipboard holds (OSC 52); a terminal that answers sends a <see cref="ClipboardInput"/>.</summary>
    public void RequestClipboard()
    {
        ThrowIfEnded();
        Vt.ClipboardQuery(_buffer);
    }

    /// <summary>
    /// Remembers the cursor position; disposing the scope moves the cursor
    /// back there. Use it to draw elsewhere (a status line, a clock) and
    /// return to where output was going.
    /// </summary>
    /// <remarks>
    /// The return is an explicit move computed from the terminal model, not
    /// the terminal's save/restore-cursor (DECSC/DECRC), whose single slot is
    /// shared with PSReadLine and other programs. A pending wrap at the saved
    /// position cannot be recreated by a move; it is dropped, and the model
    /// records that, so the next character overwrites the last column rather
    /// than wrapping.
    /// </remarks>
    public IDisposable PushPosition(
        [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        ThrowIfEnded();
        var row = State.Row;
        var column = State.Column;
        return Open(nameof(PushPosition), member, file, line, () =>
        {
            if (State.Row != row || State.Column != column || State.PendingWrap || !State.CursorKnown)
            {
                Vt.MoveTo(_buffer, row, column);
            }

            State.Row = row;
            State.Column = column;
            State.PendingWrap = false;
            State.CursorKnown = true;
        });
    }

    /// <summary>
    /// Moves the cursor to <paramref name="row"/>, <paramref name="column"/>;
    /// disposing the scope moves it back to where it was before.
    /// </summary>
    /// <example>
    /// <code>
    /// using (tx.PushPosition(0, width - 8))
    /// {
    ///     tx.Write(DateTime.Now.ToString("HH:mm:ss"));
    /// }   // the cursor is back at the output position
    /// </code>
    /// </example>
    public IDisposable PushPosition(
        int row, int column,
        [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        var scope = PushPosition(member, file, line);
        MoveTo(row, column);
        return scope;
    }

    /// <summary>Hides the cursor until the returned scope is disposed.</summary>
    public IDisposable HideCursor(
        [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) =>
        CursorVisibility(false, nameof(HideCursor), member, file, line);

    /// <summary>Shows the cursor until the returned scope is disposed.</summary>
    public IDisposable ShowCursor(
        [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) =>
        CursorVisibility(true, nameof(ShowCursor), member, file, line);

    /// <summary>
    /// Applies <paramref name="style"/> until the returned scope is disposed.
    /// Only the attributes the style sets change, and disposing restores only
    /// those, with targeted resets; attributes set by outer scopes survive.
    /// </summary>
    public IDisposable PushStyle(
        Style style,
        [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        ThrowIfEnded();
        var previous = State.Attributes;
        var next = style.ApplyTo(previous);
        Vt.SgrDiff(_buffer, previous, next);
        State.Attributes = next;
        return Open(nameof(PushStyle), member, file, line, () =>
        {
            Vt.SgrDiff(_buffer, State.Attributes, previous);
            State.Attributes = previous;
        });
    }

    /// <summary>
    /// Text written until the scope is disposed links to
    /// <paramref name="link"/> (OSC 8). Disposing restores the previous link,
    /// or none. Links are state like colours, so pushing a link inside a link
    /// switches to the inner one and switching back is exact.
    /// </summary>
    /// <remarks>
    /// Close the link before drawing anything that should not be part of it:
    /// moving the cursor does not end a link.
    /// </remarks>
    public IDisposable PushHyperlink(
        Hyperlink link,
        [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        ThrowIfEnded();
        ArgumentNullException.ThrowIfNull(link);
        var previous = State.Link;
        if (previous != link)
        {
            Vt.Hyperlink(_buffer, link.Uri, link.Id);
            State.Link = link;
        }

        return Open(nameof(PushHyperlink), member, file, line, () =>
        {
            if (State.Link != previous)
            {
                Vt.Hyperlink(_buffer, previous?.Uri, previous?.Id);
                State.Link = previous;
            }
        });
    }

    /// <summary>
    /// For the Surface renderer: a scope whose attributes and link can be set
    /// cell by cell with minimal diffs, restoring the values in effect when it
    /// was opened on dispose. Still a scope (closed LIFO, checked on dispose),
    /// but without a push/pop pair per cell, which would double the bytes.
    /// </summary>
    internal Pen OpenPen(
        [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        ThrowIfEnded();
        var attributes = State.Attributes;
        var link = State.Link;
        var pen = new Pen(this);
        pen.Scope = Open(nameof(OpenPen), member, file, line, () => pen.Apply(attributes, link));
        return pen;
    }

    /// <summary>
    /// For the Surface renderer: writes <paramref name="text"/> at the cursor
    /// with auto-wrap off, so it can only run to the right edge, never onto
    /// the next row. Its width is unknown, so afterwards the cursor position
    /// is unknown, and its colours are reset to the defaults (SGR 0: the text
    /// set attributes the model cannot follow; this is the one place outside
    /// session boundaries where a full reset is the intent). All in one
    /// call, so nothing can leave auto-wrap off.
    /// </summary>
    internal void WriteForeign(ForeignText text)
    {
        ThrowIfEnded();
        if (State.Link is not null)
        {
            Vt.Hyperlink(_buffer, null, null);
            State.Link = null;
        }

        Vt.AutoWrap(_buffer, false);
        _buffer.Append(text.Sequence);
        Vt.SgrResetAll(_buffer);
        Vt.AutoWrap(_buffer, true);
        State.Attributes = TextAttributes.Defaults;
        State.CursorKnown = false;
        State.PendingWrap = false;
    }

    /// <summary>
    /// Draws a picture as a Sixel image, its top-left pixel at the cell
    /// (<paramref name="row"/>, <paramref name="column"/>). Where the
    /// terminal leaves the cursor after it differs between terminals, so it
    /// is unknown afterwards. The picture must end above the screen's last
    /// row: a Sixel image reaching it scrolls the screen.
    /// </summary>
    /// <remarks>
    /// The scroll region is taken off while the picture is drawn, and put
    /// back after (user, 2026-10-29: the console "starts to move all the
    /// content up", again and again). A Sixel image moves the cursor down a
    /// line at a time; one ending on a region's bottom margin (a thumbnail
    /// in Info, beside a console whose prompt set the region to its rows)
    /// scrolled the region, so everything in those rows moved up.
    /// </remarks>
    public void DrawImage(int row, int column, TerminalImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        ThrowIfEnded();
        if (State.Link is not null)
        {
            Vt.Hyperlink(_buffer, null, null);
            State.Link = null;
        }

        var region = State.ScrollTop is not null || State.ScrollBottom is not null;
        if (region)
        {
            Vt.ScrollRegion(_buffer, null, null); // the whole screen (it homes the cursor: MoveTo comes after)
            State.CursorKnown = false;
        }

        MoveTo(row, column);
        _buffer.Append(image.Sixel);
        if (region)
        {
            Vt.ScrollRegion(_buffer, State.ScrollTop, State.ScrollBottom);
        }

        State.CursorKnown = false;
        State.PendingWrap = false;
    }

    /// <summary>
    /// Writes a terminal pane's program output (CLAUDE.md, "Terminal pane"):
    /// <paramref name="proxy"/> moves it into the pane, between its
    /// <see cref="ViewportProxy.Begin"/> and <see cref="ViewportProxy.End"/>,
    /// inside this transaction, so it never interleaves with the UI's own
    /// frames. Answers to the program's queries go to
    /// <paramref name="replies"/>. Afterwards the model is the UI's again:
    /// default rendition, the session's scroll region restored, and the
    /// cursor on the program's (shown as it wants) when
    /// <paramref name="focused"/>, else hidden.
    /// </summary>
    public void WritePane(ViewportProxy proxy, ReadOnlySpan<byte> output, IBufferWriter<byte> replies, bool focused)
    {
        ArgumentNullException.ThrowIfNull(proxy);
        ArgumentNullException.ThrowIfNull(replies);
        ThrowIfEnded();
        var bytes = new ArrayBufferWriter<byte>();
        proxy.Begin(bytes);
        proxy.Output(output, bytes, replies);
        proxy.End(bytes, focused);
        AppendPane(proxy, bytes, focused);
    }

    /// <summary>Erases a terminal pane's interior (before a program starts, after a resize), as <see cref="WritePane"/> would leave it.</summary>
    public void ClearPane(ViewportProxy proxy, bool focused)
    {
        ArgumentNullException.ThrowIfNull(proxy);
        ThrowIfEnded();
        var bytes = new ArrayBufferWriter<byte>();
        proxy.Begin(bytes);
        proxy.Clear(bytes);
        proxy.End(bytes, focused);
        AppendPane(proxy, bytes, focused);
    }

    private void AppendPane(ViewportProxy proxy, ArrayBufferWriter<byte> bytes, bool focused)
    {
        if (State.Link is not null)
        {
            Vt.Hyperlink(_buffer, null, null);
            State.Link = null;
        }

        // The proxy only emits whole characters (it holds back a split one).
        _buffer.Append(Encoding.UTF8.GetString(bytes.WrittenSpan));
        if (State.ScrollTop is not null || State.ScrollBottom is not null)
        {
            Vt.ScrollRegion(_buffer, State.ScrollTop, State.ScrollBottom); // End reset the margins to the whole screen
        }

        State.Attributes = TextAttributes.Defaults;
        State.PendingWrap = false;
        if (focused)
        {
            var (row, column) = proxy.TerminalCursor;
            MoveTo(row, column);
            State.CursorVisible = proxy.CursorVisible;
        }
        else
        {
            State.CursorKnown = false;
            State.CursorVisible = false;
        }
    }

    /// <summary>A character was written in the last column and the next one will wrap.</summary>
    internal bool PendingWrap => State.PendingWrap;

    /// <summary>The model's cursor position is known to match the terminal.</summary>
    internal bool CursorKnown => State.CursorKnown;

    internal sealed class Pen(WriteTransaction tx) : IDisposable
    {
        public IDisposable? Scope { get; set; }

        public bool PendingWrap => tx.State.PendingWrap;

        public void Set(TextAttributes attributes, Hyperlink? link) => Apply(attributes, link);

        public void Apply(TextAttributes attributes, Hyperlink? link)
        {
            if (tx.State.Link != link)
            {
                Vt.Hyperlink(tx._buffer, link?.Uri, link?.Id);
                tx.State.Link = link;
            }

            Vt.SgrDiff(tx._buffer, tx.State.Attributes, attributes);
            tx.State.Attributes = attributes;
        }

        public void Dispose() => Scope?.Dispose();
    }

    // --- one attribute at a time ------------------------------------------
    // Shortcuts for PushStyle with a single attribute: the same scope, the
    // same targeted restore of only that attribute when disposed.

    /// <summary>Sets the foreground colour until the scope is disposed (restored with SGR 39 or the previous colour).</summary>
    public IDisposable PushForeground(Color color, [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) =>
        PushStyle(new Style { Foreground = color }, member, file, line);

    /// <summary>Sets the background colour until the scope is disposed (restored with SGR 49 or the previous colour).</summary>
    public IDisposable PushBackground(Color color, [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) =>
        PushStyle(new Style { Background = color }, member, file, line);

    /// <summary>Sets foreground and background until the scope is disposed.</summary>
    public IDisposable PushColors(Color foreground, Color background, [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) =>
        PushStyle(new Style { Foreground = foreground, Background = background }, member, file, line);

    /// <summary>Sets the underline colour until the scope is disposed (restored with SGR 59 or the previous colour).</summary>
    public IDisposable PushUnderlineColor(Color color, [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) =>
        PushStyle(new Style { UnderlineColor = color }, member, file, line);

    /// <summary>Bold until the scope is disposed (SGR 1; restored with 22, keeping dim if it was on).</summary>
    public IDisposable PushBold(bool on = true, [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) =>
        PushStyle(new Style { Bold = on }, member, file, line);

    /// <summary>Dim until the scope is disposed (SGR 2; restored with 22, keeping bold if it was on).</summary>
    public IDisposable PushDim(bool on = true, [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) =>
        PushStyle(new Style { Dim = on }, member, file, line);

    /// <summary>Italic until the scope is disposed (SGR 3 / 23).</summary>
    public IDisposable PushItalic(bool on = true, [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) =>
        PushStyle(new Style { Italic = on }, member, file, line);

    /// <summary>Underline until the scope is disposed (SGR 4 / 24).</summary>
    public IDisposable PushUnderline(bool on = true, [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) =>
        PushStyle(new Style { Underline = on }, member, file, line);

    /// <summary>Blink until the scope is disposed (SGR 5 / 25).</summary>
    public IDisposable PushBlink(bool on = true, [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) =>
        PushStyle(new Style { Blink = on }, member, file, line);

    /// <summary>Inverse video until the scope is disposed (SGR 7 / 27).</summary>
    public IDisposable PushInverse(bool on = true, [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) =>
        PushStyle(new Style { Inverse = on }, member, file, line);

    /// <summary>Hidden text until the scope is disposed (SGR 8 / 28).</summary>
    public IDisposable PushHidden(bool on = true, [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) =>
        PushStyle(new Style { Hidden = on }, member, file, line);

    /// <summary>Strikethrough until the scope is disposed (SGR 9 / 29).</summary>
    public IDisposable PushStrikethrough(bool on = true, [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) =>
        PushStyle(new Style { Strikethrough = on }, member, file, line);

    /// <summary>Overline until the scope is disposed (SGR 53 / 55).</summary>
    public IDisposable PushOverline(bool on = true, [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) =>
        PushStyle(new Style { Overline = on }, member, file, line);

    /// <summary>
    /// Sends the whole frame with a single write, makes it the terminal's
    /// state, and releases the terminal. Throws
    /// <see cref="UnclosedScopeException"/>, sending nothing, if any scope
    /// opened in this transaction is still open; the terminal is released
    /// either way, so a bug cannot also deadlock it.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            if (_scopes.Count > 0)
            {
                throw new UnclosedScopeException(_scopes.Select(s => s.Description).Reverse().ToList());
            }

            _terminal.SendFrame(this);
        }
        finally
        {
            _terminal.EndTransaction(this);
        }
    }

    internal void ThrowIfEnded() => ObjectDisposedException.ThrowIf(_disposed, this);

    private TransactionScope CursorVisibility(bool visible, string name, string member, string file, int line)
    {
        ThrowIfEnded();
        var previous = State.CursorVisible;
        if (previous != visible)
        {
            Vt.CursorVisible(_buffer, visible);
            State.CursorVisible = visible;
        }

        return Open(name, member, file, line, () =>
        {
            if (State.CursorVisible != previous)
            {
                Vt.CursorVisible(_buffer, previous);
                State.CursorVisible = previous;
            }
        });
    }

    private TransactionScope Open(string name, string member, string file, int line, Action close)
    {
        var scope = new TransactionScope(this, $"{name} opened in {member} at {Path.GetFileName(file)}:{line}", close);
        _scopes.Add(scope);
        return scope;
    }

    private void Close(TransactionScope scope)
    {
        if (_disposed)
        {
            throw new InvalidOperationException(
                $"Scope '{scope.Description}' was disposed after its transaction ended.");
        }

        if (_scopes.Count == 0 || !ReferenceEquals(_scopes[^1], scope))
        {
            throw new InvalidOperationException(
                $"Scopes must be closed in reverse order: '{scope.Description}' is not the innermost open scope" +
                (_scopes.Count > 0 ? $" ('{_scopes[^1].Description}' is)." : "."));
        }

        _scopes.RemoveAt(_scopes.Count - 1);
        scope.CloseAction();
    }

    private sealed class TransactionScope(WriteTransaction owner, string description, Action close) : IDisposable
    {
        private bool _closed;

        public string Description { get; } = description;

        public Action CloseAction { get; } = close;

        public void Dispose()
        {
            if (_closed)
            {
                return;
            }

            owner.Close(this);
            _closed = true;
        }
    }
}

/// <summary>
/// Thrown by <see cref="WriteTransaction.Dispose"/> when scopes opened in the
/// transaction are still open. Nothing is sent.
/// </summary>
public sealed class UnclosedScopeException : InvalidOperationException
{
    /// <summary>Creates the exception for the given open scopes, innermost first.</summary>
    public UnclosedScopeException(IReadOnlyList<string> openScopes)
        : base($"The transaction was disposed with {openScopes.Count} scope(s) still open; every scope must be closed first:"
            + string.Concat(openScopes.Select(s => $"{Environment.NewLine}  - {s}")))
    {
        OpenScopes = openScopes;
    }

    /// <summary>Descriptions of the scopes still open, innermost first, with where they were opened.</summary>
    public IReadOnlyList<string> OpenScopes { get; }
}
