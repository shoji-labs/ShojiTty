using System.Text;

namespace ShojiTty.Terminal;

/// <summary>A rectangle of cells (0-based).</summary>
/// <param name="Row">Top row.</param>
/// <param name="Column">Left column.</param>
/// <param name="Height">Rows.</param>
/// <param name="Width">Columns.</param>
public readonly record struct Rect(int Row, int Column, int Height, int Width)
{
    /// <summary>One past the bottom row.</summary>
    public int Bottom => Row + Height;

    /// <summary>One past the right column.</summary>
    public int Right => Column + Width;

    /// <summary>Has no cells.</summary>
    public bool IsEmpty => Height <= 0 || Width <= 0;

    /// <summary>The overlap of two rectangles (empty if none).</summary>
    public Rect Intersect(Rect other)
    {
        var top = Math.Max(Row, other.Row);
        var left = Math.Max(Column, other.Column);
        var bottom = Math.Min(Bottom, other.Bottom);
        var right = Math.Min(Right, other.Right);
        return new Rect(top, left, Math.Max(0, bottom - top), Math.Max(0, right - left));
    }

    /// <summary>Whether the cell is inside.</summary>
    public bool Contains(int row, int column) =>
        row >= Row && row < Bottom && column >= Column && column < Right;
}

/// <summary>One character cell of a <see cref="Surface"/>.</summary>
internal struct Cell : IEquatable<Cell>
{
    /// <summary>The grapheme shown (a character plus any combining marks); "" for the right half of a wide character.</summary>
    public string Text;

    public TextAttributes Attributes;

    public Hyperlink? Link;

    /// <summary>The overlay drawn over this cell (1-based id), or 0. Any later write into the cell takes it back.</summary>
    public int Overlay;

    /// <summary>
    /// Written by someone else (a terminal pane's program, through its own
    /// transactions): the renderer never draws or diffs it, and repaints it
    /// once it stops being reserved.
    /// </summary>
    public bool Reserved;

    /// <summary>A rule's arms (<see cref="LineArms.None"/>: not a rule); any other write clears them.</summary>
    public LineArms Arms;

    /// <summary>The image drawn over this cell (1-based placement), or 0; it is also <see cref="Reserved"/>. Any later write into the cell takes it back.</summary>
    public int Image;

    /// <summary>The right half of a wide character drawn in the cell to its left.</summary>
    public readonly bool IsContinuation => Text.Length == 0;

    public static Cell Blank(TextAttributes attributes) => new() { Text = " ", Attributes = attributes };

    public readonly bool Equals(Cell other) =>
        Reserved == other.Reserved &&
        string.Equals(Text, other.Text, StringComparison.Ordinal) && Attributes == other.Attributes && Link == other.Link;

    public override readonly bool Equals(object? obj) => obj is Cell c && Equals(c);

    public override readonly int GetHashCode() => HashCode.Combine(Text, Attributes, Link);
}

/// <summary>Foreign text drawn over cells <see cref="Column"/>..<see cref="Right"/> of a row (surface coordinates).</summary>
internal readonly record struct Overlay(int Row, int Column, int Right, ForeignText Text);

/// <summary>A picture drawn over a rectangle of cells (surface coordinates); equal only for the same picture in the same place.</summary>
internal readonly record struct ImagePlacement(Rect Area, TerminalImage Image);

/// <summary>
/// An in-memory screen that widgets draw into. Nothing reaches the terminal
/// until a <see cref="SurfaceRenderer"/> renders it, sending only what changed.
/// </summary>
public sealed class Surface
{
    private readonly Cell[] _cells;
    private readonly List<Overlay> _overlays = [];
    private readonly List<ImagePlacement> _images = [];

    /// <summary>Creates a blank surface.</summary>
    public Surface(int height, int width)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        Height = height;
        Width = width;
        _cells = new Cell[height * width];
        Clear();
    }

    /// <summary>Rows.</summary>
    public int Height { get; }

    /// <summary>Columns.</summary>
    public int Width { get; }

    /// <summary>The whole surface as a canvas.</summary>
    public Canvas Canvas => new(this, new Rect(0, 0, Height, Width), new Rect(0, 0, Height, Width));

    /// <summary>Fills every cell with a blank in the given style.</summary>
    public void Clear(Style style = default)
    {
        var attributes = style.ApplyTo(TextAttributes.Defaults);
        Array.Fill(_cells, Cell.Blank(attributes));
        _overlays.Clear();
        _images.Clear();
    }

    /// <summary>
    /// The pictures still whole: one partly covered by a later write (a menu
    /// above it) cannot be cut, so it is not drawn, and its other cells
    /// become the blanks they were given, which erase it from the screen.
    /// </summary>
    internal List<ImagePlacement> WholeImages()
    {
        var whole = new List<ImagePlacement>();
        for (var i = 0; i < _images.Count; i++)
        {
            if (IsWhole(i))
            {
                whole.Add(_images[i]);
                continue;
            }

            var area = _images[i].Area;
            for (var r = area.Row; r < area.Bottom; r++)
            {
                for (var c = area.Column; c < area.Right; c++)
                {
                    ref var cell = ref At(r, c);
                    if (cell.Image == i + 1)
                    {
                        cell.Image = 0;
                        cell.Reserved = false;
                    }
                }
            }
        }

        return whole;
    }

    // Every cell of the picture is still its own.
    private bool IsWhole(int index)
    {
        var area = _images[index].Area;
        for (var r = area.Row; r < area.Bottom; r++)
        {
            for (var c = area.Column; c < area.Right; c++)
            {
                if (Get(r, c).Image != index + 1)
                {
                    return false;
                }
            }
        }

        return true;
    }

    internal void AddImage(Rect area, TerminalImage image, TextAttributes blank)
    {
        _images.Add(new ImagePlacement(area, image));
        for (var r = area.Row; r < area.Bottom; r++)
        {
            for (var c = area.Column; c < area.Right; c++)
            {
                At(r, c) = new Cell { Text = " ", Attributes = blank, Reserved = true, Image = _images.Count };
            }
        }
    }

    /// <summary>The pictures placed, for tests and diagnostics: where, and which.</summary>
    public IReadOnlyList<(Rect Area, TerminalImage Image)> Images => _images.Select(i => (i.Area, i.Image)).ToList();

    /// <summary>The plain text of the overlays on a row, left to right (for tests and diagnostics).</summary>
    public IReadOnlyList<string> OverlayText(int row) => OverlaysOn(row).Select(o => o.Text.PlainText).ToList();

    /// <summary>
    /// The overlays on a row, left to right, each cut where a later write
    /// took its cells back (something drawn above it, e.g. a menu). Overlays
    /// left with no cells are gone.
    /// </summary>
    internal List<Overlay> OverlaysOn(int row)
    {
        var result = new List<Overlay>();
        for (var i = 0; i < _overlays.Count; i++)
        {
            var o = _overlays[i];
            if (o.Row != row)
            {
                continue;
            }

            var right = o.Column;
            while (right < o.Right && Get(row, right).Overlay == i + 1)
            {
                right++;
            }

            if (right > o.Column)
            {
                result.Add(o with { Right = right });
            }
        }

        result.Sort((a, b) => a.Column.CompareTo(b.Column));
        return result;
    }

    internal void AddOverlay(int row, int column, int right, ForeignText text)
    {
        _overlays.Add(new Overlay(row, column, right, text));
        for (var c = column; c < right; c++)
        {
            At(row, c).Overlay = _overlays.Count;
        }
    }

    /// <summary>The text of a row, for tests and diagnostics (continuation cells omitted).</summary>
    public string RowText(int row) =>
        string.Concat(Enumerable.Range(0, Width).Select(c => _cells[(row * Width) + c].Text));

    /// <summary>
    /// The text of the cells <paramref name="selection"/> chooses, rows joined
    /// by <paramref name="newLine"/>, each without its trailing blanks, as a
    /// terminal copies it. Cells drawn by others (a program's pane, a
    /// picture) are not known here, and count as blanks.
    /// </summary>
    public string TextOf(TextSelection selection, string newLine)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(newLine);
        var rows = new List<string>();
        var (start, end) = (selection.Start, selection.End);
        for (var r = Math.Max(0, start.Row); r <= Math.Min(Height - 1, end.Row); r++)
        {
            var (from, to) = selection.ColumnsOn(r, Width);
            var text = new System.Text.StringBuilder();
            for (var c = Math.Max(0, from); c < to; c++)
            {
                var cell = Get(r, c);
                text.Append(cell.Reserved ? " " : cell.Text);
            }

            rows.Add(text.ToString().TrimEnd());
        }

        return string.Join(newLine, rows);
    }

    /// <summary>Shows <paramref name="selection"/>: its cells drawn inverted (as they are, swapped), over whatever the frame drew there.</summary>
    public void Highlight(TextSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        for (var r = Math.Max(0, selection.Start.Row); r <= Math.Min(Height - 1, selection.End.Row); r++)
        {
            var (from, to) = selection.ColumnsOn(r, Width);
            for (var c = Math.Max(0, from); c < to; c++)
            {
                ref var cell = ref At(r, c);
                if (!cell.Reserved)
                {
                    cell.Attributes = cell.Attributes with { Inverse = !cell.Attributes.Inverse };
                }
            }
        }
    }

    /// <summary>The full style of a cell (every attribute set), for tests and diagnostics.</summary>
    public Style StyleAt(int row, int column)
    {
        var a = Get(row, column).Attributes;
        return new Style
        {
            Foreground = a.Foreground,
            Background = a.Background,
            UnderlineColor = a.UnderlineColor,
            Bold = a.Bold,
            Dim = a.Dim,
            Italic = a.Italic,
            Underline = a.Underline,
            Blink = a.Blink,
            Inverse = a.Inverse,
            Hidden = a.Hidden,
            Strikethrough = a.Strikethrough,
            Overline = a.Overline,
        };
    }

    /// <summary>The hyperlink of a cell, if any (for tests and diagnostics).</summary>
    public Hyperlink? LinkAt(int row, int column) => Get(row, column).Link;

    /// <summary>
    /// Joins the rules that meet: a rule cell gains an arm towards each
    /// neighbouring rule whose arm reaches it, and is drawn with the glyph for
    /// its arms. So a line ending at a border makes it <c>├</c> or <c>┤</c>,
    /// and a border ending at a line makes that <c>┬</c> or <c>┴</c>. Call once
    /// the frame is drawn.
    /// </summary>
    public void JoinRules()
    {
        var joined = new LineArms[_cells.Length];
        for (var r = 0; r < Height; r++)
        {
            for (var c = 0; c < Width; c++)
            {
                var arms = Get(r, c).Arms;
                if (arms == LineArms.None)
                {
                    continue;
                }

                foreach (var (arm, nr, nc) in new[] { (LineArms.Up, r - 1, c), (LineArms.Right, r, c + 1), (LineArms.Down, r + 1, c), (LineArms.Left, r, c - 1) })
                {
                    if (nr >= 0 && nr < Height && nc >= 0 && nc < Width && (Get(nr, nc).Arms & LineGlyphs.Opposite(arm)) != 0)
                    {
                        arms |= arm;
                    }
                }

                joined[(r * Width) + c] = arms;
            }
        }

        for (var i = 0; i < _cells.Length; i++)
        {
            if (joined[i] != LineArms.None)
            {
                _cells[i].Arms = joined[i];
                _cells[i].Text = LineGlyphs.For(joined[i]);
            }
        }
    }

    internal ref Cell At(int row, int column) => ref _cells[(row * Width) + column];

    internal Cell Get(int row, int column) => _cells[(row * Width) + column];

    /// <summary>A copy of this surface (the renderer keeps the previous frame).</summary>
    public Surface Clone()
    {
        var copy = new Surface(Height, Width);
        Array.Copy(_cells, copy._cells, _cells.Length);
        copy._overlays.AddRange(_overlays);
        copy._images.AddRange(_images);
        return copy;
    }
}

/// <summary>
/// A clipped, translated view of a <see cref="Surface"/>: a widget draws in
/// its own coordinates (0,0 is its top-left) and can never draw outside its
/// bounds.
/// </summary>
public readonly struct Canvas
{
    private readonly Surface _surface;
    private readonly Rect _bounds; // in surface coordinates
    private readonly Rect _clip;   // in surface coordinates, inside _bounds

    internal Canvas(Surface surface, Rect bounds, Rect clip)
    {
        _surface = surface;
        _bounds = bounds;
        _clip = clip;
    }

    /// <summary>Rows of this canvas.</summary>
    public int Height => _bounds.Height;

    /// <summary>Columns of this canvas.</summary>
    public int Width => _bounds.Width;

    /// <summary>A canvas for a rectangle of this one (in this canvas's coordinates), clipped to it.</summary>
    public Canvas Sub(Rect area)
    {
        var bounds = new Rect(_bounds.Row + area.Row, _bounds.Column + area.Column, area.Height, area.Width);
        return new Canvas(_surface, bounds, bounds.Intersect(_clip));
    }

    /// <summary>Fills a rectangle (this canvas's coordinates) with a character in a style.</summary>
    public void Fill(Rect area, char c = ' ', Style style = default, Hyperlink? link = null)
    {
        var target = new Rect(_bounds.Row + area.Row, _bounds.Column + area.Column, area.Height, area.Width).Intersect(_clip);
        var attributes = style.ApplyTo(TextAttributes.Defaults);
        var text = c.ToString();
        for (var r = target.Row; r < target.Bottom; r++)
        {
            for (var col = target.Column; col < target.Right; col++)
            {
                ref var cell = ref _surface.At(r, col);
                cell = new Cell { Text = text, Attributes = attributes, Link = link };
            }
        }
    }

    /// <summary>Fills the whole canvas.</summary>
    public void Clear(Style style = default) => Fill(new Rect(0, 0, Height, Width), ' ', style);

    /// <summary>
    /// A horizontal line from (row, column), <paramref name="width"/> cells
    /// long. Its ends reach past it, so a border it touches becomes a junction
    /// (<see cref="Surface.JoinRules"/>).
    /// </summary>
    public void HorizontalRule(int row, int column, int width, Style style = default) =>
        Rule(new Rect(row, column, 1, width), LineArms.Left | LineArms.Right, style);

    /// <summary>A vertical line from (row, column), <paramref name="height"/> cells long (see <see cref="HorizontalRule"/>).</summary>
    public void VerticalRule(int row, int column, int height, Style style = default) =>
        Rule(new Rect(row, column, height, 1), LineArms.Up | LineArms.Down, style);

    /// <summary>One cell of line with only <paramref name="arms"/> (a corner: <c>Up | Left</c> is <c>┘</c>); <see cref="Surface.JoinRules"/> adds the arms of the rules reaching it.</summary>
    public void Junction(int row, int column, LineArms arms, Style style = default) =>
        Rule(new Rect(row, column, 1, 1), arms, style);

    private void Rule(Rect area, LineArms arms, Style style)
    {
        var target = new Rect(_bounds.Row + area.Row, _bounds.Column + area.Column, area.Height, area.Width).Intersect(_clip);
        var attributes = style.ApplyTo(TextAttributes.Defaults);
        for (var r = target.Row; r < target.Bottom; r++)
        {
            for (var col = target.Column; col < target.Right; col++)
            {
                ref var cell = ref _surface.At(r, col);
                var crossing = cell.Arms | arms; // two rules drawn over each other cross
                cell = new Cell { Text = LineGlyphs.For(crossing), Attributes = attributes, Arms = crossing };
            }
        }
    }

    /// <summary>
    /// Draws foreign text (a prompt's output) from a position to the right
    /// edge of this canvas, without measuring it: the renderer writes it with
    /// auto-wrap off and repaints everything from the clip edge on, so it is
    /// cut there whatever its width. The cells keep what is drawn in them
    /// (shown where the text is shorter); anything drawn into them later
    /// (a menu above) takes them back from the overlay.
    /// </summary>
    public void Overlay(int row, int column, ForeignText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var sr = _bounds.Row + row;
        var sc = _bounds.Column + column;
        if (text.IsBlank || sr < _clip.Row || sr >= _clip.Bottom || sc < _clip.Column || sc >= _clip.Right)
        {
            return;
        }

        _surface.AddOverlay(sr, sc, _clip.Right, text);
    }

    /// <summary>
    /// Hands a rectangle (this canvas's coordinates, clipped) to another
    /// writer: a terminal pane whose program draws there itself. The
    /// renderer leaves those cells alone, and repaints them from the
    /// surface in the first frame that no longer reserves them.
    /// </summary>
    public void Reserve(Rect area)
    {
        var target = new Rect(_bounds.Row + area.Row, _bounds.Column + area.Column, area.Height, area.Width).Intersect(_clip);
        for (var r = target.Row; r < target.Bottom; r++)
        {
            for (var col = target.Column; col < target.Right; col++)
            {
                _surface.At(r, col) = new Cell { Text = " ", Attributes = TextAttributes.Defaults, Reserved = true };
            }
        }
    }

    /// <summary>
    /// Shows a picture over a rectangle (this canvas's coordinates), its
    /// top-left pixel at the rectangle's: the terminal draws it (Sixel), so
    /// the renderer sends it only when it is new there, and leaves its cells
    /// alone. It must fit inside this canvas, or nothing is drawn: a picture
    /// cannot be cut. Cells written into it later (a menu) cover it; then it
    /// is not drawn at all, and its cells are blanks in <paramref name="blank"/>.
    /// </summary>
    public void Image(Rect area, TerminalImage image, Style blank = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        var target = new Rect(_bounds.Row + area.Row, _bounds.Column + area.Column, area.Height, area.Width);
        if (target.IsEmpty || target.Intersect(_clip) != target)
        {
            return;
        }

        _surface.AddImage(target, image, blank.ApplyTo(TextAttributes.Defaults));
    }

    /// <summary>
    /// Writes text at a position (this canvas's coordinates), clipped. Wide
    /// characters take two cells; combining marks join the previous cell.
    /// Control characters are not allowed. Returns the column after the text.
    /// </summary>
    public int Write(int row, int column, string text, Style style = default, Hyperlink? link = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var attributes = style.ApplyTo(TextAttributes.Defaults);
        var sr = _bounds.Row + row;
        var sc = _bounds.Column + column;
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsControl(rune))
            {
                throw new ArgumentException($"Control character U+{rune.Value:X4} in text.", nameof(text));
            }

            var cells = CellWidth.Of(rune);
            if (cells == 0)
            {
                // Combining mark: append to the previous cell if it is ours to draw.
                if (sc - 1 >= _clip.Column && _clip.Contains(sr, sc - 1))
                {
                    ref var prev = ref _surface.At(sr, sc - 1);
                    prev.Text += rune.ToString();
                }

                continue;
            }

            if (_clip.Contains(sr, sc) && (cells == 1 || _clip.Contains(sr, sc + 1)))
            {
                ref var cell = ref _surface.At(sr, sc);
                cell = new Cell { Text = rune.ToString(), Attributes = attributes, Link = link };
                if (cells == 2)
                {
                    ref var right = ref _surface.At(sr, sc + 1);
                    right = new Cell { Text = string.Empty, Attributes = attributes, Link = link };
                }
            }
            else if (cells == 2 && _clip.Contains(sr, sc))
            {
                // Half of a wide character would be clipped: show a blank instead.
                ref var cell = ref _surface.At(sr, sc);
                cell = new Cell { Text = " ", Attributes = attributes, Link = link };
            }

            sc += cells;
        }

        return sc - _bounds.Column;
    }
}

/// <summary>
/// Renders a <see cref="Surface"/> to the terminal, sending only the cells
/// that changed since the last render, in one transaction.
/// </summary>
public sealed class SurfaceRenderer
{
    private readonly Terminal _terminal;
    private Surface? _previous;
    private List<ImagePlacement> _shown = []; // the pictures on screen, as last sent

    /// <summary>Creates a renderer for <paramref name="terminal"/>.</summary>
    public SurfaceRenderer(Terminal terminal)
    {
        _terminal = terminal ?? throw new ArgumentNullException(nameof(terminal));
        _terminal.Invalidated += (_, _) => Invalidate();
    }

    /// <summary>Forget what is on screen: the next render sends every cell and every picture (after a repair, resize or a foreign program).</summary>
    public void Invalidate()
    {
        _previous = null;
        _shown = [];
    }

    /// <summary>
    /// Forget the cells on screen, not the pictures: the next render sends
    /// every cell, and only the pictures that are new in their place. A
    /// picture's cells are never written, so one still there stays as it is.
    /// </summary>
    public void InvalidateCells() => _previous = null;

    /// <summary>
    /// The last render took a picture off the screen (its cells written over).
    /// Windows Terminal was seen not to show that frame until more output
    /// came: the host sends the cells again a moment later
    /// (<see cref="InvalidateCells"/>; user, 2026-10-29: the full repaint
    /// sent the thumbnail just drawn a second time, about 60 KB).
    /// </summary>
    public bool PictureRemoved { get; private set; }

    /// <summary>
    /// Sends the changes in <paramref name="surface"/> (placed at
    /// <paramref name="origin"/>) since the last render, then puts the cursor
    /// back where it was. The surface must fit on the screen.
    /// </summary>
    public void Render(Surface surface, CellPosition origin = default)
    {
        ArgumentNullException.ThrowIfNull(surface);
        if (origin.Row + surface.Height > _terminal.Size.Height || origin.Column + surface.Width > _terminal.Size.Width)
        {
            throw new ArgumentException($"A {surface.Height}x{surface.Width} surface at {origin} does not fit a {_terminal.Size.Height}x{_terminal.Size.Width} screen.", nameof(surface));
        }

        var previous = _previous is { } p && p.Height == surface.Height && p.Width == surface.Width ? p : null;
        if (_previous is not null && previous is null)
        {
            _shown = []; // another size: nothing known of the screen
        }

        var images = surface.WholeImages();
        var shown = _shown;
        // Another picture in the same place (a video's next frame, a picture
        // moved over) is not a removal: it is drawn there in this frame.
        PictureRemoved = shown.Any(i => !images.Contains(i) && !images.Any(n => n.Area == i.Area));
        if (previous is not null && images.SequenceEqual(shown) && Enumerable.Range(0, surface.Height).All(r => SameRow(surface, previous, r) && surface.OverlaysOn(r).SequenceEqual(previous.OverlaysOn(r))))
        {
            return; // nothing changed: nothing to send, not even the cursor hidden and shown
        }

        using (var tx = _terminal.BeginWrite())
        using (tx.PushPosition())
        using (tx.HideCursor())
        using (var pen = tx.OpenPen())
        {
            for (var r = 0; r < surface.Height; r++)
            {
                var overlays = surface.OverlaysOn(r);
                var before = previous?.OverlaysOn(r);
                if (overlays.Count > 0 || before is { Count: > 0 })
                {
                    if (previous is null || !overlays.SequenceEqual(before!) || !SameRow(surface, previous, r))
                    {
                        RenderOverlaidRow(tx, pen, surface, r, origin, overlays);
                    }

                    continue;
                }

                var c = 0;
                while (c < surface.Width)
                {
                    var cell = surface.Get(r, c);
                    if (cell.Reserved)
                    {
                        c++; // another writer's cell
                        continue;
                    }

                    var changed = previous is null || !cell.Equals(previous.Get(r, c)) ||
                                  (c + 1 < surface.Width && surface.Get(r, c + 1).IsContinuation && !surface.Get(r, c + 1).Equals(previous.Get(r, c + 1)));
                    if (!changed || cell.IsContinuation)
                    {
                        c++;
                        continue;
                    }

                    // A run of changed cells: one move, then text with only
                    // the attribute changes between cells.
                    var cursor = tx.Cursor;
                    if (!tx.CursorKnown || cursor.Row != origin.Row + r || cursor.Column != origin.Column + c || pen.PendingWrap)
                    {
                        tx.MoveTo(origin.Row + r, origin.Column + c);
                    }

                    while (c < surface.Width)
                    {
                        var run = surface.Get(r, c);
                        if (run.Reserved)
                        {
                            break;
                        }

                        var runChanged = previous is null || !run.Equals(previous.Get(r, c)) ||
                                         (c + 1 < surface.Width && surface.Get(r, c + 1).IsContinuation && !surface.Get(r, c + 1).Equals(previous.Get(r, c + 1)));
                        if (!runChanged && !run.IsContinuation)
                        {
                            break;
                        }

                        if (!run.IsContinuation)
                        {
                            pen.Set(run.Attributes, run.Link);
                            tx.Write(run.Text);
                        }

                        c++;
                    }
                }
            }

            // Pictures new in their place: the terminal draws each over its
            // cells (one already there in the last frame is left alone).
            foreach (var image in images.Where(i => !shown.Contains(i)))
            {
                tx.DrawImage(origin.Row + image.Area.Row, origin.Column + image.Area.Column, image.Image);
            }
        }

        _previous = surface.Clone();
        _shown = images;
    }

    private static bool SameRow(Surface a, Surface b, int row)
    {
        for (var c = 0; c < a.Width; c++)
        {
            if (!a.Get(row, c).Equals(b.Get(row, c)))
            {
                return false;
            }
        }

        return true;
    }

    // What foreign text left on screen is unknown, so a row with overlays
    // (now or in the last frame) is rewritten whole: its cells, then each
    // overlay, then the cells from the overlay's clip edge to the end of the
    // row, which covers whatever ran past it. One transaction, one write:
    // the overflow is never seen.
    private static void RenderOverlaidRow(WriteTransaction tx, WriteTransaction.Pen pen, Surface surface, int r, CellPosition origin, List<Overlay> overlays)
    {
        WriteCells(tx, pen, surface, r, 0, origin);
        foreach (var o in overlays)
        {
            pen.Set(TextAttributes.Defaults, null);
            tx.MoveTo(origin.Row + r, origin.Column + o.Column);
            tx.WriteForeign(o.Text);
            if (o.Right < surface.Width)
            {
                WriteCells(tx, pen, surface, r, o.Right, origin);
            }
        }
    }

    private static void WriteCells(WriteTransaction tx, WriteTransaction.Pen pen, Surface surface, int r, int from, CellPosition origin)
    {
        // A continuation cell cannot start a run: back up to its wide character.
        while (from > 0 && surface.Get(r, from).IsContinuation)
        {
            from--;
        }

        tx.MoveTo(origin.Row + r, origin.Column + from);
        for (var c = from; c < surface.Width; c++)
        {
            var cell = surface.Get(r, c);
            if (cell.Reserved)
            {
                continue; // another writer's cell: skip it, and move past it before the next one
            }

            if (c > from && surface.Get(r, c - 1).Reserved)
            {
                tx.MoveTo(origin.Row + r, origin.Column + c);
            }

            if (!cell.IsContinuation)
            {
                pen.Set(cell.Attributes, cell.Link);
                tx.Write(cell.Text);
            }
        }
    }
}
