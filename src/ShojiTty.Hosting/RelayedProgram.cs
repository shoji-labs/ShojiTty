using System.Diagnostics;
using System.Buffers;
using System.Text;
using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace ShojiTty.Hosting;

/// <summary>
/// What a <see cref="RelayedProgram"/>'s host does for it: the program's
/// console is held somewhere else (a server keeps it, and a copy of its
/// screen), and the host relays to it.
/// </summary>
public interface IProgramRelay
{
    /// <summary>Bytes for the program, as typed: keys, mouse reports, answers to its questions. On the UI thread.</summary>
    void Write(ReadOnlySpan<byte> input);

    /// <summary>The program's console is to be <paramref name="columns"/> by <paramref name="rows"/>. On the UI thread.</summary>
    void Resize(int columns, int rows);

    /// <summary>
    /// The program's screen now, as the escape sequences that draw it from
    /// a blank one (its modes included): what a pane shows when it starts
    /// showing the program, or after it moved. On the UI thread.
    /// </summary>
    ReadOnlyMemory<byte> Screen();
}

/// <summary>
/// A <see cref="IProgramRelay"/> whose host also keeps what scrolled off the
/// top of the program's screen: the mouse wheel over a pane showing the
/// program then scrolls back through it.
/// </summary>
public interface IProgramHistory
{
    /// <summary>
    /// The program's screen <paramref name="rowsBack"/> rows back in its
    /// history, as the escape sequences that draw it from a blank one (with
    /// whatever marks the position, if the host shows one). The host goes no
    /// further back than it has: <paramref name="shown"/> is how far it went.
    /// On the UI thread.
    /// </summary>
    ReadOnlyMemory<byte> ScreenBack(int rowsBack, out int shown);
}

/// <summary>
/// A <see cref="IProgramRelay"/> whose host can show part of the program's
/// screen as selected and say what text it holds: a left drag over a pane
/// showing the program then selects and copies it, unless the program asked
/// for mouse reports itself.
/// </summary>
public interface IProgramSelection
{
    /// <summary>
    /// The program's screen <paramref name="rowsBack"/> rows back in its
    /// history (0: as it is now) with <paramref name="selection"/> shown as
    /// selected, as the escape sequences that draw it from a blank one; the
    /// selection's cells are the program's, from its top left. Its text goes
    /// to <paramref name="text"/>. On the UI thread.
    /// </summary>
    ReadOnlyMemory<byte> ScreenSelected(int rowsBack, TextSelection selection, out string text);
}

/// <summary>
/// A program whose console is held elsewhere (by a server, beyond a pipe),
/// shown in a <see cref="TerminalPane"/> on any number of
/// <see cref="TerminalView"/>s, or on none. Its output is followed whether
/// or not it is shown: its questions to the terminal are answered once, its
/// title and progress are known.
/// </summary>
/// <remarks>
/// The output comes from any thread (<see cref="Output"/>); everything else
/// happens on the UI thread. The program's size is the host's to decide
/// (<see cref="Resize"/>): a pane shows the program at the pane's size.
/// Made with a history limit, it keeps the program's screen and history
/// itself (<see cref="Model"/>): the host then only relays bytes, and the
/// wheel and a left drag scroll and select in what is kept here.
/// </remarks>
public sealed class RelayedProgram
{
    private readonly UiThread _ui;
    private readonly IProgramRelay _relay;
    private readonly ViewportProxy _follower; // every byte, shown or not: modes, questions, title, progress
    private readonly List<Showing> _showings = [];

    /// <summary>A program of <paramref name="columns"/> by <paramref name="rows"/>, relayed by <paramref name="relay"/>.</summary>
    public RelayedProgram(UiThread ui, IProgramRelay relay, int columns, int rows)
    {
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _relay = relay ?? throw new ArgumentNullException(nameof(relay));
        _follower = new ViewportProxy(0, 0, Math.Max(1, rows), Math.Max(1, columns));
        _follower.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// A program of <paramref name="columns"/> by <paramref name="rows"/>,
    /// relayed by <paramref name="relay"/>, whose screen and last
    /// <paramref name="historyLimit"/> rows of history are kept here
    /// (<see cref="Model"/>): a pane is drawn from them, and the host's
    /// <see cref="IProgramRelay.Screen"/>, <see cref="IProgramHistory"/> and
    /// <see cref="IProgramSelection"/> are not asked.
    /// </summary>
    public RelayedProgram(UiThread ui, IProgramRelay relay, int columns, int rows, int historyLimit)
        : this(ui, relay, columns, rows)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(historyLimit);
        Model = new ScreenModel(Math.Max(1, rows), Math.Max(1, columns), historyLimit);
    }

    /// <summary>
    /// The program's screen and history, when kept here (made with a history
    /// limit): what a host reads to give the program's text, cells, cursor
    /// or modes. Read it on the UI thread.
    /// </summary>
    public ScreenModel? Model { get; }

    /// <summary>
    /// The look of the position shown at the top right of a pane scrolled
    /// back through the <see cref="Model"/>'s history, as
    /// <c>[rows back/history rows]</c>.
    /// </summary>
    public Style ScrollPositionStyle { get; set; } = new() { Inverse = true };

    /// <summary>The title the program gave itself (OSC 0/2), if any.</summary>
    public string? Title => _follower.Title is { Length: > 0 } title ? title : null;

    /// <summary>Its progress (OSC 9;4).</summary>
    public ProgressState Progress => _follower.Progress;

    /// <summary>Its progress in percent, when known.</summary>
    public int ProgressPercent => _follower.ProgressPercent;

    /// <summary>Its columns.</summary>
    public int Columns => _follower.Columns;

    /// <summary>Its rows.</summary>
    public int Rows => _follower.Rows;

    /// <summary>
    /// Rows one notch of the mouse wheel scrolls back through the history,
    /// when one is kept (<see cref="Model"/>, or the host's <see cref="IProgramHistory"/>).
    /// </summary>
    public int WheelRows { get; set; } = 3;

    /// <summary>
    /// Whether a left drag over a pane showing the program selects and
    /// copies its text, and the right button pastes the terminal's
    /// clipboard into it, when a selection can be shown (<see cref="Model"/>,
    /// or the host's <see cref="IProgramSelection"/>) and the program has not asked for
    /// mouse reports. Off unless the host turns it on: the mouse then goes to
    /// the program only, as it always did.
    /// </summary>
    public bool MouseSelection { get; set; }

    /// <summary>
    /// The host's entries of the menu a right click opens over a pane
    /// showing the program (tmux's pane menu), labelled as a command
    /// menu's (<c>&amp;Zoom</c>): after the menu's own <c>&amp;Paste</c> when the
    /// terminal's clipboard holds text. Asked each time the menu opens, on
    /// the UI thread. Null, the right button pastes at once, as it always
    /// did. Needs <see cref="MouseSelection"/>.
    /// </summary>
    public Func<IReadOnlyList<MenuItem>>? MenuItems { get; set; }

    /// <summary>The title or progress changed, on the UI thread.</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Text was copied from a pane showing the program, by a mouse selection
    /// or in copy mode, on the UI thread: a host keeps it as tmux keeps its
    /// paste buffers, to <see cref="Paste(string)"/> later.
    /// </summary>
    public event EventHandler<string>? Copied;

    /// <summary>
    /// The program wrote <paramref name="output"/>; from any thread. It is
    /// drawn wherever it is shown, in order: at once on the UI thread, so a
    /// host that updates its copy of the screen there keeps the two in step.
    /// </summary>
    public void Output(ReadOnlySpan<byte> output)
    {
        var chunk = output.ToArray();
        if (_ui.CheckAccess())
        {
            Write(chunk);
            return;
        }

        _ui.Post(() => Write(chunk));
    }

    /// <summary>The program's console is now <paramref name="columns"/> by <paramref name="rows"/>; the host is told.</summary>
    public void Resize(int columns, int rows)
    {
        _ui.VerifyAccess();
        columns = Math.Max(1, columns);
        rows = Math.Max(1, rows);
        if (columns == _follower.Columns && rows == _follower.Rows)
        {
            return;
        }

        _follower.Move(0, 0, rows, columns);
        Model?.Resize(rows, columns);
        _relay.Resize(columns, rows);
    }

    /// <summary>
    /// Shows the program in <paramref name="pane"/> of <paramref name="view"/>
    /// from now on, drawn first from the host's copy of its screen; the pane's
    /// keys and mouse go to the program. Dispose the result to stop showing it.
    /// </summary>
    public IDisposable Show(TerminalView view, TerminalPaneController pane)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(pane);
        _ui.VerifyAccess();
        var showing = new Showing(this, view, pane);
        _showings.Add(showing);
        showing.Redraw();
        return showing;
    }

    /// <summary>
    /// tmux's copy mode, from the keyboard, in the pane of <paramref name="view"/>
    /// showing the program: a cursor moves over the screen and back through
    /// the history (<see cref="CopyModeCommands"/>), a selection stretches
    /// from where it started to the cursor, and copying puts its text on the
    /// terminal's clipboard. The program's output is kept meanwhile and shown
    /// when copy mode ends. Needs the history kept here (<see cref="Model"/>);
    /// false when it is not, or the program is not shown on the view.
    /// </summary>
    public bool CopyMode(TerminalView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        _ui.VerifyAccess();
        return _showings.FirstOrDefault(showing => showing.IsOn(view)) is { } showing && showing.StartCopying();
    }

    /// <summary>
    /// Pastes <paramref name="text"/> into the program as the pane of
    /// <paramref name="view"/> showing it would (bracketed when the program
    /// asked for it), back at the bottom of the history; false when the
    /// program is not shown on the view.
    /// </summary>
    public bool Paste(TerminalView view, string text)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(text);
        _ui.VerifyAccess();
        if (_showings.FirstOrDefault(showing => showing.IsOn(view)) is not { } showing)
        {
            return false;
        }

        showing.Paste(text);
        return true;
    }

    /// <summary>
    /// Pastes <paramref name="text"/> into the program, shown or not: bracketed
    /// when the program asked for it, as a pane showing it would paste
    /// (tmux's paste-buffer for a pane no client shows).
    /// </summary>
    public void Paste(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        _ui.VerifyAccess();
        foreach (var showing in _showings)
        {
            showing.BackToTheProgram(); // where the paste lands, as a pane's own paste does
        }

        var program = new ArrayBufferWriter<byte>();
        _follower.Paste(text, program);
        if (program.WrittenCount > 0)
        {
            _relay.Write(program.WrittenSpan);
        }
    }

    /// <summary>Whether the pane of <paramref name="view"/> showing the program is in copy mode.</summary>
    public bool IsCopying(TerminalView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        return _showings.Any(showing => showing.IsOn(view) && showing.IsCopying);
    }

    // A history to scroll through: kept here, or by the host.
    private bool KeptHistory => Model is not null || _relay is IProgramHistory;

    private void Write(byte[] chunk)
    {
        Model?.Write(chunk);
        var replies = new ArrayBufferWriter<byte>();
        _follower.Output(chunk, new ArrayBufferWriter<byte>(), replies);
        if (replies.WrittenCount > 0)
        {
            _relay.Write(replies.WrittenSpan); // answered once, however many panes show it
        }

        foreach (var showing in _showings)
        {
            showing.Draw(chunk);
        }
    }

    // The program in one pane of one view: a proxy at the pane's place on
    // that view's terminal.
    private sealed class Showing : IDisposable
    {
        private readonly RelayedProgram _program;
        private readonly TerminalView _view;
        private readonly TerminalPaneController _controller;
        private readonly ViewportProxy _proxy;
        private bool _closed;
        private int _rowsBack; // how far back in the history the pane is scrolled; 0 shows the program now
        private CellPosition? _selectFrom; // where the left button went down, in the program's cells, while it is held
        private bool _selectBlock;
        private bool _rightHeld; // the right button asked for a paste and is still down
        private bool _pasting; // the terminal was asked for its clipboard, and has not answered
        private (int Row, int Column)? _menuAt; // where a right click opens the menu, once the clipboard answers
        private TextSelection? _selection; // what the drag has chosen so far
        private string _selectedText = string.Empty;
        private bool _redrawQueued; // a burst is drawn from the kept screen, at most once a frame
        private long _frameStarted; // when the frame output is counted in began (Stopwatch ticks)
        private int _frameBytes; // output drawn as it came in this frame
        private bool _copying; // in copy mode: keys move the cursor and select
        private CellPosition _copyCursor; // in the program's screen as shown
        private (int Line, int Column)? _copyAnchor; // where the selection started, as a line of the history and screen together
        private bool _copyBlock;
        private int _copySeenHistory; // the history's rows when last drawn, so new output keeps the shown rows in place
        private string? _searchTyped; // the search being typed in copy mode; null when none is
        private bool _searchTypedUp;
        private (string Text, bool Up)? _lastSearch;

        public Showing(RelayedProgram program, TerminalView view, TerminalPaneController controller)
        {
            _program = program;
            _view = view;
            _controller = controller;
            var area = Pane.ScreenInterior;
            _proxy = new ViewportProxy(Math.Max(0, area.Row), Math.Max(0, area.Column), Math.Max(1, area.Height), Math.Max(1, area.Width));
            controller.ProgramInput += OnInput;
            Pane.GotFocus += OnFocused;
            Pane.LostFocus += OnUnfocused;
            view.Arranged += OnArranged;
            view.Repainted += OnRepainted;
            view.Disposed += OnViewDisposed;
            view.ClipboardAnswered += OnClipboardAnswered;
        }

        private TerminalPane Pane => _controller.Pane;

        public bool IsOn(TerminalView view) => ReferenceEquals(_view, view);

        public bool IsCopying => _copying;

        public bool StartCopying()
        {
            if (_program.Model is not { } model || _closed)
            {
                return false;
            }

            if (!_copying)
            {
                _copying = true;
                _copySeenHistory = model.HistoryCount;
                _copyCursor = _rowsBack == 0
                    ? new CellPosition(Math.Clamp(model.Cursor.Row, 0, model.Rows - 1), Math.Clamp(model.Cursor.Column, 0, model.Columns - 1))
                    : new CellPosition(0, 0);
                (_copyAnchor, _copyBlock) = (null, false);
                Redraw();
            }

            return true;
        }

        private void StopCopying()
        {
            (_copying, _copyAnchor, _selectedText) = (false, null, string.Empty);
            _rowsBack = 0;
            Redraw();
        }

        // Whether the pane can be drawn where the proxy thinks it is.
        private bool Drawable =>
            !_closed && !Pane.IsMinimised && Pane.IsEffectivelyVisible
            && _proxy.Top + _proxy.Rows <= _view.Size.Height && _proxy.Left + _proxy.Columns <= _view.Size.Width;

        public void Draw(byte[] chunk)
        {
            if (_rowsBack > 0 || _selection is not null || _copying)
            {
                return; // scrolled back or selecting: the pane keeps what it shows, and is drawn anew when it returns
            }

            if (_redrawQueued)
            {
                return; // the redraw on its way draws this too
            }

            if (_program.Model is not null)
            {
                // Output is drawn as it comes up to a screenful a frame; what
                // comes past that within the frame (a build log, a cat) is
                // drawn from the kept screen as it ends up, at the frame's
                // end, rather than every line that scrolls past, as tmux
                // does. Less to send, and the terminal keeps up; a keystroke's
                // echo or a full-screen program's redraw is drawn at once.
                var now = Stopwatch.GetTimestamp();
                var since = Stopwatch.GetElapsedTime(_frameStarted, now);
                if (since >= BurstFrame)
                {
                    (_frameStarted, _frameBytes, since) = (now, 0, TimeSpan.Zero);
                }

                _frameBytes += chunk.Length;
                if (_frameBytes > _proxy.Rows * _proxy.Columns)
                {
                    _redrawQueued = true;
                    _ = Task.Delay(BurstFrame - since).ContinueWith(_ => _program._ui.Post(DrawBurst), TaskScheduler.Default);
                    return;
                }
            }

            if (!Drawable)
            {
                _proxy.Output(chunk, new ArrayBufferWriter<byte>(), new ArrayBufferWriter<byte>()); // followed, not shown
                return;
            }

            using var tx = _view.Terminal.BeginWrite();
            tx.WritePane(_proxy, chunk, new ArrayBufferWriter<byte>(), Pane.IsFocused);
        }

        // How often a burst is drawn: a frame of a 60 Hz display.
        private static readonly TimeSpan BurstFrame = TimeSpan.FromSeconds(1.0 / 60);

    // How long a right click's menu waits for the terminal's clipboard.
    private static readonly TimeSpan ClipboardWait = TimeSpan.FromMilliseconds(300);

        // The frame after a burst: the pane as the burst left it.
        private void DrawBurst()
        {
            _redrawQueued = false;
            (_frameStarted, _frameBytes) = (Stopwatch.GetTimestamp(), 0);
            if (!_closed && _rowsBack == 0 && _selection is null && !_copying)
            {
                Redraw();
            }
        }

        // The pane cleared and drawn from the host's copy of the screen (as it
        // was, when scrolled back), from a fresh state.
        public void Redraw()
        {
            var area = Pane.ScreenInterior;
            _proxy.Move(Math.Max(0, area.Row), Math.Max(0, area.Column), Math.Max(1, area.Height), Math.Max(1, area.Width));
            _proxy.HorizontalMargins = area.Column > 0 || area.Width < _view.Size.Width;
            _proxy.ResetState();
            var screen = HostScreen();
            if (!Drawable)
            {
                _proxy.Output(screen.Span, new ArrayBufferWriter<byte>(), new ArrayBufferWriter<byte>());
                return;
            }

            using var tx = _view.Terminal.BeginWrite();
            tx.ClearPane(_proxy, Pane.IsFocused);
            tx.WritePane(_proxy, screen.Span, new ArrayBufferWriter<byte>(), Pane.IsFocused);
        }

        private ReadOnlyMemory<byte> HostScreen()
        {
            if (_program.Model is { } model)
            {
                return KeptScreen(model);
            }

            if (_selection is { } selection && _program._relay is IProgramSelection selecting)
            {
                return selecting.ScreenSelected(_rowsBack, selection, out _selectedText);
            }

            if (_rowsBack > 0 && _program._relay is IProgramHistory history)
            {
                var screen = history.ScreenBack(_rowsBack, out var shown);
                _rowsBack = Math.Max(0, shown);
                return screen;
            }

            _rowsBack = 0;
            return _program._relay.Screen();
        }

        // The screen kept here: as it is now, or scrolled back with its
        // position at the top right, with the selection shown.
        private ReadOnlyMemory<byte> KeptScreen(ScreenModel model)
        {
            if (_copying)
            {
                return CopyScreen(model);
            }

            _rowsBack = Math.Min(_rowsBack, model.HistoryCount);
            if (_selection is { } selection)
            {
                _selectedText = model.TextOf(_rowsBack, selection, SelectionNewLine);
            }

            if (_rowsBack == 0 && _selection is null)
            {
                return Encoding.UTF8.GetBytes(model.FormattedWithModes());
            }

            var position = _rowsBack > 0 ? $"[{_rowsBack}/{model.HistoryCount}]" : null;
            return Encoding.UTF8.GetBytes(model.FormattedBack(_rowsBack, _selection, position, _program.ScrollPositionStyle));
        }

        private const string SelectionNewLine = "\r\n"; // copied lines end as Windows ends them

        // Copy mode's screen: the rows shown kept in place as output comes,
        // the selection (or the cursor's cell) inverted, the position at the top right.
        private ReadOnlyMemory<byte> CopyScreen(ScreenModel model)
        {
            _rowsBack = Math.Clamp(_rowsBack + model.HistoryCount - _copySeenHistory, 0, model.HistoryCount);
            _copySeenHistory = model.HistoryCount;
            var shown = CopySelection(model);
            _selectedText = _copyAnchor is null ? string.Empty : model.TextOf(_rowsBack, shown, SelectionNewLine);
            var position = _searchTyped is { } typed
                ? $"{(_searchTypedUp ? "Search up" : "Search down")}: {typed}"
                : $"[{_rowsBack}/{model.HistoryCount}]";
            return Encoding.UTF8.GetBytes(model.FormattedBack(_rowsBack, shown, position, _program.ScrollPositionStyle));
        }

        private TextSelection CopySelection(ScreenModel model)
        {
            if (_copyAnchor is not { } anchor)
            {
                return new TextSelection(_copyCursor, _copyCursor, IsBlock: false);
            }

            var top = model.HistoryCount - _rowsBack;
            return new TextSelection(new CellPosition(anchor.Line - top, anchor.Column), _copyCursor, _copyBlock);
        }

        // A copy-mode key: the cursor moves (scrolling at the edges), a
        // selection starts or is copied, or copy mode ends. Others do nothing.
        private void CopyKey(KeyInput key)
        {
            var model = _program.Model!;
            var (row, column) = (_copyCursor.Row, _copyCursor.Column);
            var history = model.HistoryCount;
            if (_searchTyped is not null)
            {
                SearchKey(model, key);
                return;
            }

            if (CopyMoves(model, key))
            {
                return;
            }

            if (CopyModeCommands.Copy.Takes(key))
            {
                Copy(_selectedText);
                StopCopying();
                return;
            }

            if (CopyModeCommands.ClearSelection.Takes(key) && _copyAnchor is not null)
            {
                _copyAnchor = null;
            }
            else if (CopyModeCommands.Leave.Takes(key))
            {
                StopCopying();
                return;
            }
            else if (CopyModeCommands.Up.Takes(key))
            {
                if (row > 0)
                {
                    row--;
                }
                else
                {
                    _rowsBack = Math.Min(history, _rowsBack + 1);
                }
            }
            else if (CopyModeCommands.Down.Takes(key))
            {
                if (row < model.Rows - 1)
                {
                    row++;
                }
                else
                {
                    _rowsBack = Math.Max(0, _rowsBack - 1);
                }
            }
            else if (CopyModeCommands.Left.Takes(key))
            {
                column = Math.Max(0, column - 1);
            }
            else if (CopyModeCommands.Right.Takes(key))
            {
                column = Math.Min(model.Columns - 1, column + 1);
            }
            else if (CopyModeCommands.LineStart.Takes(key))
            {
                column = 0;
            }
            else if (CopyModeCommands.LineEnd.Takes(key))
            {
                var line = model.TextOf(_rowsBack, new TextSelection(new CellPosition(row, 0), new CellPosition(row, model.Columns - 1), IsBlock: false), SelectionNewLine);
                column = Math.Clamp(TextCells.Width(line) - 1, 0, model.Columns - 1);
            }
            else if (CopyModeCommands.PageUp.Takes(key))
            {
                _rowsBack = Math.Min(history, _rowsBack + model.Rows);
            }
            else if (CopyModeCommands.PageDown.Takes(key))
            {
                _rowsBack = Math.Max(0, _rowsBack - model.Rows);
            }
            else if (CopyModeCommands.Top.Takes(key))
            {
                (_rowsBack, row, column) = (history, 0, 0);
            }
            else if (CopyModeCommands.Bottom.Takes(key))
            {
                (_rowsBack, row) = (0, model.Rows - 1);
            }
            else if (CopyModeCommands.Select.Takes(key))
            {
                _copyAnchor = (history - _rowsBack + row, column);
            }
            else if (CopyModeCommands.Rectangle.Takes(key))
            {
                _copyBlock = !_copyBlock;
            }
            else
            {
                return;
            }

            _copyCursor = new CellPosition(row, column);
            Redraw();
        }

        // Copy mode's word motions and search, which move the cursor through
        // the history and the screen as lines of text. False for other keys.
        private bool CopyMoves(ScreenModel model, KeyInput key)
        {
            var line = model.HistoryCount - _rowsBack + _copyCursor.Row;
            var text = LineText(model, line);
            var at = CharAt(text, _copyCursor.Column);
            (int Line, int Index)? to;
            if (CopyModeCommands.WordNext.Takes(key))
            {
                to = WordNext(model, line, at);
            }
            else if (CopyModeCommands.WordBack.Takes(key))
            {
                to = WordBack(model, line, at);
            }
            else if (CopyModeCommands.WordEnd.Takes(key))
            {
                to = WordEnd(model, line, at);
            }
            else if (CopyModeCommands.SearchDown.Takes(key) || CopyModeCommands.SearchUp.Takes(key))
            {
                _searchTyped = string.Empty;
                _searchTypedUp = CopyModeCommands.SearchUp.Takes(key);
                Redraw();
                return true;
            }
            else if (CopyModeCommands.SearchAgain.Takes(key) && _lastSearch is { } again)
            {
                to = Find(model, line, at, again.Text, again.Up);
            }
            else if (CopyModeCommands.SearchReverse.Takes(key) && _lastSearch is { } reverse)
            {
                to = Find(model, line, at, reverse.Text, !reverse.Up);
            }
            else
            {
                return false;
            }

            if (to is { } found)
            {
                MoveTo(model, found.Line, TextCells.Width(LineText(model, found.Line)[..found.Index]));
            }

            Redraw();
            return true;
        }

        // A key while a search is typed: text, Backspace, Enter to search, Esc to give up.
        private void SearchKey(ScreenModel model, KeyInput key)
        {
            switch (key.Key)
            {
                case KeyCode.Enter:
                    var typed = _searchTyped!;
                    _searchTyped = null;
                    if (typed.Length > 0)
                    {
                        _lastSearch = (typed, _searchTypedUp);
                        var line = model.HistoryCount - _rowsBack + _copyCursor.Row;
                        var at = CharAt(LineText(model, line), _copyCursor.Column);
                        if (Find(model, line, at, typed, _searchTypedUp) is { } found)
                        {
                            MoveTo(model, found.Line, TextCells.Width(LineText(model, found.Line)[..found.Index]));
                        }
                    }

                    break;
                case KeyCode.Escape:
                    _searchTyped = null;
                    break;
                case KeyCode.Backspace:
                    _searchTyped = _searchTyped!.Length > 0 ? _searchTyped[..^1] : null;
                    break;
                case KeyCode.Character when key.Modifiers is KeyModifiers.None or KeyModifiers.Shift:
                    _searchTyped += key.Character;
                    break;
                default:
                    return;
            }

            Redraw();
        }

        // The text of a line of the history and screen together (0 is the
        // oldest row of the history).
        private static string LineText(ScreenModel model, int line)
        {
            var history = model.HistoryCount;
            var back = Math.Clamp(history - line, 0, history);
            var row = line - history + back;
            var whole = new TextSelection(new CellPosition(row, 0), new CellPosition(row, model.Columns - 1), IsBlock: false);
            return model.TextOf(back, whole, SelectionNewLine);
        }

        // The index of the character at a column of a line's text.
        private static int CharAt(string text, int column)
        {
            var index = 0;
            while (index < text.Length && TextCells.Width(text[..(index + 1)]) <= column)
            {
                index++;
            }

            return index;
        }

        // The cursor to a line and column, scrolled into the pane when it is not shown.
        private void MoveTo(ScreenModel model, int line, int column)
        {
            var history = model.HistoryCount;
            var top = history - _rowsBack;
            if (line < top || line >= top + model.Rows)
            {
                _rowsBack = Math.Clamp(history - line + (model.Rows / 2), 0, history);
                top = history - _rowsBack;
            }

            _copyCursor = new CellPosition(line - top, Math.Clamp(column, 0, model.Columns - 1));
        }

        // vi's word classes: blanks, letters and digits, and the rest.
        private static int WordClass(char c) => char.IsWhiteSpace(c) ? 0 : char.IsLetterOrDigit(c) || c == '_' ? 1 : 2;

        private static int LineCount(ScreenModel model) => model.HistoryCount + model.Rows;

        // vi's w: past this word and the blanks after it, on to the next lines.
        private static (int Line, int Index)? WordNext(ScreenModel model, int line, int index)
        {
            var text = LineText(model, line);
            if (index < text.Length && WordClass(text[index]) is var start and not 0)
            {
                while (index < text.Length && WordClass(text[index]) == start)
                {
                    index++;
                }
            }

            while (true)
            {
                while (index < text.Length && WordClass(text[index]) == 0)
                {
                    index++;
                }

                if (index < text.Length)
                {
                    return (line, index);
                }

                if (++line >= LineCount(model))
                {
                    return null;
                }

                (text, index) = (LineText(model, line), 0);
                if (text.Length == 0)
                {
                    return (line, 0); // vi stops at an empty line
                }
            }
        }

        // vi's b: back over blanks (to the lines before), then to the word's start.
        private static (int Line, int Index)? WordBack(ScreenModel model, int line, int index)
        {
            var text = LineText(model, line);
            index--;
            while (true)
            {
                while (index >= 0 && WordClass(text[index]) == 0)
                {
                    index--;
                }

                if (index >= 0)
                {
                    break;
                }

                if (--line < 0)
                {
                    return null;
                }

                text = LineText(model, line);
                index = text.Length - 1;
            }

            var kind = WordClass(text[index]);
            while (index > 0 && WordClass(text[index - 1]) == kind)
            {
                index--;
            }

            return (line, index);
        }

        // vi's e: on past blanks (to the lines after), then to the word's end.
        private static (int Line, int Index)? WordEnd(ScreenModel model, int line, int index)
        {
            var text = LineText(model, line);
            index++;
            while (true)
            {
                while (index < text.Length && WordClass(text[index]) == 0)
                {
                    index++;
                }

                if (index < text.Length)
                {
                    break;
                }

                if (++line >= LineCount(model))
                {
                    return null;
                }

                (text, index) = (LineText(model, line), 0);
            }

            var kind = WordClass(text[index]);
            while (index < text.Length - 1 && WordClass(text[index + 1]) == kind)
            {
                index++;
            }

            return (line, index);
        }

        // Where `search` appears next after (or, up, last before) a line and
        // character, round past the end; in any case unless it has a capital.
        private static (int Line, int Index)? Find(ScreenModel model, int line, int index, string search, bool up)
        {
            var comparison = search.Any(char.IsUpper) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            var lines = LineCount(model);
            for (var step = 0; step <= lines; step++)
            {
                var at = ((up ? line - step : line + step) % lines + lines) % lines;
                var text = LineText(model, at);
                int found;
                if (up)
                {
                    var before = step == 0 ? index - 1 : text.Length - 1;
                    found = before < 0 ? -1 : text.LastIndexOf(search, Math.Min(before, text.Length - 1), comparison);
                }
                else
                {
                    var after = step == 0 ? index + 1 : 0;
                    found = after > text.Length ? -1 : text.IndexOf(search, after, comparison);
                }

                if (found >= 0)
                {
                    return (at, found);
                }
            }

            return null;
        }

        // The wheel the program did not take scrolls through the history.
        private void Scroll(int rows)
        {
            var wanted = Math.Max(0, _rowsBack + rows);
            if (_program.KeptHistory && wanted != _rowsBack)
            {
                _rowsBack = wanted;
                Redraw();
            }
        }

        public void Dispose()
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            _program._showings.Remove(this);
            _controller.ProgramInput -= OnInput;
            Pane.GotFocus -= OnFocused;
            Pane.LostFocus -= OnUnfocused;
            _view.Arranged -= OnArranged;
            _view.Repainted -= OnRepainted;
            _view.Disposed -= OnViewDisposed;
            _view.ClipboardAnswered -= OnClipboardAnswered;
        }

        // The terminal was detached: nothing is drawn on it any more.
        private void OnViewDisposed(object? sender, EventArgs e) => Dispose();

        // Laid out anew (moved, resized, shown again): drawn again in its new place.
        private void OnArranged(object? sender, EventArgs e)
        {
            var area = Pane.ScreenInterior;
            if (Pane.IsMinimised || !Pane.IsEffectivelyVisible || area.IsEmpty
                || (area.Row == _proxy.Top && area.Column == _proxy.Left && area.Height == _proxy.Rows && area.Width == _proxy.Columns))
            {
                return;
            }

            Redraw();
        }

        private void OnRepainted(object? sender, EventArgs e) => Redraw();

        private void OnInput(object? sender, PaneInputEventArgs e)
        {
            var program = new ArrayBufferWriter<byte>();
            switch (e.Input)
            {
                case KeyInput key when _copying:
                    CopyKey(key);
                    break;
                case KeyInput key:
                    Scroll(-_rowsBack); // typing returns to the program as it is now, as in a terminal
                    _proxy.Key(key, program);
                    break;
                case MouseInput { Action: MouseAction.WheelUp or MouseAction.WheelDown } wheel:
                    if (_rowsBack > 0 || !_proxy.Wheel(wheel, program))
                    {
                        Scroll(wheel.Action == MouseAction.WheelUp ? _program.WheelRows : -_program.WheelRows);
                    }

                    break;
                case MouseInput mouse:
                    if (!Select(mouse))
                    {
                        _proxy.Mouse(mouse, program);
                    }

                    break;
            }

            if (program.WrittenCount > 0)
            {
                _program._relay.Write(program.WrittenSpan);
            }
        }

        // A left drag the program did not ask to hear of chooses text, as in
        // a terminal: lines, or with Ctrl or Alt a rectangle, copied when the
        // button is let go. True when the event was the selection's.
        private bool Select(MouseInput mouse)
        {
            switch (mouse.Action)
            {
                case MouseAction.Press when mouse.Button == MouseButton.Right && CanSelect && Drawable:
                    _rightHeld = true;
                    _pasting = true;
                    using (var tx = _view.Terminal.BeginWrite())
                    {
                        tx.RequestClipboard();
                    }

                    if (_program.MenuItems is not null)
                    {
                        // A terminal that never answers still gets the menu, without Paste.
                        var at = (mouse.Row, mouse.Column);
                        _menuAt = at;
                        _ = Task.Delay(ClipboardWait).ContinueWith(_ => _program._ui.Post(() => OpenMenu(at, string.Empty)), TaskScheduler.Default);
                    }

                    return true;
                case MouseAction.Release when _rightHeld:
                    _rightHeld = false;
                    return true;
                case MouseAction.Press when mouse.Button == MouseButton.Left && CanSelect:
                    _selectFrom = InProgram(mouse);
                    _selectBlock = (mouse.Modifiers & (KeyModifiers.Control | KeyModifiers.Alt)) != 0;
                    return true;
                case MouseAction.Move when _selectFrom is { } from:
                    var to = InProgram(mouse);
                    if (_selection is not null || to != from)
                    {
                        _selection = new TextSelection(from, to, _selectBlock);
                        Redraw();
                    }

                    return true;
                case MouseAction.Release when _selectFrom is not null:
                    var chosen = _selection is not null;
                    _selectFrom = null;
                    _selection = null;
                    if (chosen)
                    {
                        Copy(_selectedText);
                        (_rowsBack, _copying, _copyAnchor) = (0, false, null); // and back to the program as it is now
                        Redraw();
                    }

                    return true;
                default:
                    return false;
            }
        }

        // The host can show a selection, and the program has not asked for the mouse itself.
        private bool CanSelect => _program.MouseSelection && (_program.Model is not null || _program._relay is IProgramSelection) && !_program._follower.WantsMouse;

        // The pointer's cell in the program's screen, kept inside it.
        private CellPosition InProgram(MouseInput mouse) => new(
            Math.Clamp(mouse.Row - _proxy.Top, 0, _proxy.Rows - 1),
            Math.Clamp(mouse.Column - _proxy.Left, 0, _proxy.Columns - 1));

        // The clipboard this pane's right button asked for, pasted into the program.
        private void OnClipboardAnswered(object? sender, ClipboardInput clipboard)
        {
            if (!_pasting)
            {
                return; // another pane's, or nobody's
            }

            _pasting = false;
            if (_menuAt is { } at)
            {
                OpenMenu(at, clipboard.Text);
                return;
            }

            Paste(clipboard.Text);
        }

        public void Paste(string text)
        {
            BackToTheProgram();
            var program = new ArrayBufferWriter<byte>();
            _proxy.Paste(text, program);
            if (program.WrittenCount > 0)
            {
                _program._relay.Write(program.WrittenSpan);
            }
        }

        // Out of copy mode and the history, to the program's screen.
        public void BackToTheProgram()
        {
            if (_copying)
            {
                StopCopying();
            }

            Scroll(-_rowsBack);
        }

        // The right click's menu at the pointer: Paste when the clipboard
        // holds text, then the host's entries. Once, when the clipboard
        // answers or the wait for it ends.
        private void OpenMenu((int Row, int Column) at, string clipboard)
        {
            if (_menuAt != at || _closed)
            {
                return;
            }

            _menuAt = null;
            _pasting = false;
            List<MenuItem> items = [];
            if (clipboard.Length > 0)
            {
                items.Add(new MenuItem("&Paste", () => Paste(clipboard)));
            }

            if (_program.MenuItems?.Invoke() is { Count: > 0 } host)
            {
                if (items.Count > 0)
                {
                    items.Add(MenuItem.Separator);
                }

                items.AddRange(host);
            }

            if (items.Count == 0)
            {
                return;
            }

            var menu = new ContextMenu(items) { LabelsMarkKeys = true };
            // The pane under it is the program's, not the screen's: a repaint
            // has the program draw what the menu covered.
            menu.Closed += (_, _) => _view.Repaint();
            menu.Show(_view.Screen, at.Row, at.Column);
            _view.DrawFrame();
        }

        // Copy on select, as Windows Terminal does; OSC 52 reaches the desktop over SSH too.
        private void Copy(string text)
        {
            if (text.Length == 0)
            {
                return;
            }

            if (Drawable)
            {
                using var tx = _view.Terminal.BeginWrite();
                tx.SetClipboard(text);
            }

            _program.Copied?.Invoke(_program, text);
        }

        private void OnFocused(object? sender, EventArgs e) => FocusChanged(true);

        private void OnUnfocused(object? sender, EventArgs e) => FocusChanged(false);

        private void FocusChanged(bool focused)
        {
            var program = new ArrayBufferWriter<byte>();
            _proxy.Focus(focused, program);
            if (program.WrittenCount > 0)
            {
                _program._relay.Write(program.WrittenSpan);
            }

            if (Drawable)
            {
                // The cursor handed over: on the program's when focused, hidden otherwise.
                using var tx = _view.Terminal.BeginWrite();
                tx.WritePane(_proxy, ReadOnlySpan<byte>.Empty, new ArrayBufferWriter<byte>(), focused);
            }
        }
    }
}
