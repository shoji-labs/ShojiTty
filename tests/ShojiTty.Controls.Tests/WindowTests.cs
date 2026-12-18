using ShojiTty.Terminal;

namespace ShojiTty.Controls.Tests;

/// <summary>Windows (macOS-style title bars), tiled by split containers, and the taskbar.</summary>
public class WindowTests
{
    private static Screen NewScreen(int height = 20, int width = 60) => new(height, width, new UiThread());

    private static void Click(Screen screen, int row, int column)
    {
        screen.Dispatch(new MouseInput(MouseAction.Press, MouseButton.Left, row, column));
        screen.Dispatch(new MouseInput(MouseAction.Release, MouseButton.Left, row, column));
    }

    [Fact]
    public void A_window_has_three_lights_on_the_left_and_its_title_centred()
    {
        var screen = NewScreen();
        var window = screen.Add(new Window(new Element { IsFocusable = true }, "Tree") { Bounds = new Rect(0, 0, 10, 40) });
        var surface = new Surface(20, 60);

        screen.Render(surface);

        var bar = surface.RowText(0);
        Assert.Equal('●', bar[1]);
        Assert.Equal('●', bar[3]);
        Assert.Equal('●', bar[5]);
        Assert.Equal(18, bar.IndexOf("Tree", StringComparison.Ordinal));
        Assert.Equal(new Rect(1, 0, 9, 40), window.Content.Bounds);
    }

    [Fact]
    public void Borders_are_one_line_and_meet_in_junctions()
    {
        // The session's layout: Directory (tree over files) and Info side by
        // side, a footer under them. Every border is one line, and lines that
        // meet join (ZTW's ├ ┤ ┴), whichever element drew them.
        const int screenRows = 12, screenColumns = 30;
        const int fillRest = 0;            // a split child sized 0 takes what is left
        const int fileRows = 3, infoColumns = 10, footerRows = 2;
        const int taskBarRows = 1, titleBarRows = 1;
        const string vertical = "│", horizontal = "─";
        var screen = NewScreen(screenRows, screenColumns);
        var directory = new SplitContainer(SplitOrientation.Rows);
        directory.Add(new Element(), fillRest);
        directory.Add(new Element(), fileRows);
        var panel = new RuledPanel("FILE *");
        var upper = new SplitContainer(SplitOrientation.Columns);
        upper.Add(new Window(directory, "Directory"), fillRest);
        upper.Add(new Window(panel, "Info"), infoColumns);
        var root = new SplitContainer(SplitOrientation.Rows);
        root.Add(upper, fillRest);
        screen.Add(new Desktop(root) { Bounds = new Rect(0, 0, screenRows, screenColumns), Footer = new Element(), FooterRows = footerRows });
        var surface = new Surface(screenRows, screenColumns);

        screen.Render(surface);

        var contentTop = taskBarRows + titleBarRows;
        var footerLine = screenRows - footerRows - 1;
        var border = screenColumns - infoColumns - 1;    // the column between Directory and Info
        var infoRuleRow = contentTop + 1;                // the panel's rule, after "FILE *"
        var dividerRow = footerLine - fileRows - 1;      // between the tree and the files
        string Cells(int row, int from, int to) => surface.RowText(row)[from..to];
        Assert.Equal(vertical, Cells(contentTop, border, border + 1));
        Assert.Equal("├" + string.Concat(Enumerable.Repeat(horizontal, infoColumns)), Cells(infoRuleRow, border, screenColumns)); // Info's rule joins the border on its left
        Assert.Equal(horizontal + "┤", Cells(dividerRow, border - 1, border + 1));                // the tree/files divider joins it too
        Assert.Equal(horizontal + "┴" + horizontal, Cells(footerLine, border - 1, border + 2));   // the border ends on the footer's line
        Assert.Equal(string.Concat(Enumerable.Repeat(horizontal, border)), Cells(footerLine, 0, border));
    }

    [Fact]
    public void A_border_carries_a_label_at_its_far_end_joined_into_the_line()
    {
        var (rows, columns, sort) = (7, 30, "n");
        var split = new SplitContainer(SplitOrientation.Rows) { Bounds = new Rect(0, 0, rows, columns) };
        split.Add(new Element(), 0);
        var list = split.Add(new Element(), 3);
        split.SetBorderLabel(list, sort);
        var screen = new Screen(rows, columns, new UiThread());
        screen.Add(split);
        screen.UpdateLayout();
        var surface = new Surface(rows, columns);

        screen.Render(surface);

        var border = list.Bounds.Row - 1;
        Assert.EndsWith($"┤{sort}├─", surface.RowText(border), StringComparison.Ordinal); // ZTW's ──┤n W├─
    }

    [Fact]
    public void A_new_footer_replaces_the_old_one_and_takes_the_focus_at_once()
    {
        const int screenRows = 12, screenColumns = 30, footerRows = 3;
        var screen = NewScreen(screenRows, screenColumns);
        var menu = new Element();
        var desktop = screen.Add(new Desktop(new SplitContainer(SplitOrientation.Rows)) { Bounds = new Rect(0, 0, screenRows, screenColumns), Footer = menu, FooterRows = footerRows });
        screen.Render(new Surface(screenRows, screenColumns));
        var prompt = new Element { IsFocusable = true };

        desktop.Footer = prompt;   // a prompt in the menu's place
        screen.Focus.Focus(prompt); // before any frame is drawn

        Assert.Same(prompt, screen.Focus.Focused);
        Assert.Null(menu.Parent);
        desktop.Footer = menu;
        Assert.Null(prompt.Parent);
        Assert.Same(desktop, menu.Parent);
    }

    [Fact]
    public void The_lights_are_coloured_only_on_the_active_window()
    {
        var screen = NewScreen();
        var content = new Element { IsFocusable = true };
        var window = screen.Add(new Window(content, "Tree") { Bounds = new Rect(0, 0, 10, 40) });
        var surface = new Surface(20, 60);

        screen.Render(surface);
        Assert.Equal(window.BarStyle.Foreground, surface.StyleAt(0, 1).Foreground);   // grey: the bar's own text colour

        screen.Focus.Focus(content);
        screen.Render(surface);
        Assert.Equal(window.Lights.Close, surface.StyleAt(0, 1).Foreground);
        Assert.Equal(window.Lights.Minimise, surface.StyleAt(0, 3).Foreground);
        Assert.Equal(window.Lights.FullScreen, surface.StyleAt(0, 5).Foreground);
    }

    [Fact]
    public void Clicking_a_light_asks_for_its_command()
    {
        var screen = NewScreen();
        var window = screen.Add(new Window(new Element(), "Tree") { Bounds = new Rect(2, 0, 10, 40) });
        var asked = new List<WindowCommand>();
        window.Command += (_, e) => asked.Add(e.Command);
        screen.Render(new Surface(20, 60));

        Click(screen, 2, 1);
        Click(screen, 2, 3);
        Click(screen, 2, 5);
        Click(screen, 2, 20);   // the title: nothing

        Assert.Equal([WindowCommand.Close, WindowCommand.Minimise, WindowCommand.FullScreen], asked);
    }

    [Fact]
    public void A_split_tiles_its_children_with_a_border_between_and_a_hidden_one_gives_its_space()
    {
        var screen = NewScreen();
        var split = screen.Add(new SplitContainer(SplitOrientation.Columns) { Bounds = new Rect(0, 0, 10, 41) });
        var left = split.Add(new Element(), 0);
        var right = split.Add(new Element(), 15);
        var surface = new Surface(20, 60);

        screen.Render(surface);
        Assert.Equal(new Rect(0, 0, 10, 25), left.Bounds);
        Assert.Equal(new Rect(0, 26, 10, 15), right.Bounds);
        Assert.Equal('│', surface.RowText(3)[25]);

        right.IsVisible = false;
        screen.Render(surface);
        Assert.Equal(new Rect(0, 0, 10, 41), left.Bounds);
    }

    [Fact]
    public void In_a_smaller_window_a_sized_child_gives_way_and_gets_its_size_back()
    {
        var screen = NewScreen();
        var split = screen.Add(new SplitContainer(SplitOrientation.Columns) { Bounds = new Rect(0, 0, 10, 41) });
        var left = split.Add(new Element(), 0);
        var right = split.Add(new Element(), 15);
        var surface = new Surface(20, 60);

        split.Bounds = new Rect(0, 0, 10, 12); // the terminal shrank
        screen.Render(surface);
        Assert.Equal(new Rect(0, 0, 10, 3), left.Bounds); // the minimum, not squeezed out
        Assert.Equal(new Rect(0, 4, 10, 8), right.Bounds);

        split.Bounds = new Rect(0, 0, 10, 41); // and grew again
        screen.Render(surface);
        Assert.Equal(new Rect(0, 26, 10, 15), right.Bounds);
    }

    [Fact]
    public void Dragging_a_border_resizes_the_two_windows_beside_it()
    {
        var screen = NewScreen();
        var split = screen.Add(new SplitContainer(SplitOrientation.Rows) { Bounds = new Rect(0, 0, 21, 40) });
        var top = split.Add(new Element(), 0);
        var bottom = split.Add(new Element(), 0);
        screen.Render(new Surface(21, 40));
        Assert.Equal(10, top.Bounds.Height);   // 20 rows shared, the border on row 10

        screen.Dispatch(new MouseInput(MouseAction.Press, MouseButton.Left, 10, 5));
        screen.Dispatch(new MouseInput(MouseAction.Move, MouseButton.Left, 14, 5));
        screen.Dispatch(new MouseInput(MouseAction.Release, MouseButton.Left, 14, 5));
        screen.Render(new Surface(21, 40));

        Assert.Equal(14, top.Bounds.Height);
        Assert.Equal(6, bottom.Bounds.Height);
        Assert.Equal(15, bottom.Bounds.Row);
    }

    [Fact]
    public void A_dragged_border_reports_the_new_sizes_of_the_children_beside_it()
    {
        const int rows = 21, columns = 40, anyColumn = 5, dragRows = 4;
        const int shared = (rows - 1) / 2;   // two children share the rows the border leaves
        var screen = NewScreen();
        var split = screen.Add(new SplitContainer(SplitOrientation.Rows) { Bounds = new Rect(0, 0, rows, columns) });
        var top = split.Add(new Element(), 0);
        var bottom = split.Add(new Element(), 0);
        var moved = new List<SplitBorderMovedEventArgs>();
        split.BorderMoved += Record;
        void Record(object? sender, SplitBorderMovedEventArgs e) => moved.Add(e);
        screen.Render(new Surface(rows, columns));
        var border = shared;   // the row after the top child

        screen.Dispatch(new MouseInput(MouseAction.Press, MouseButton.Left, border, anyColumn));
        Assert.Empty(moved);   // a press alone moves nothing
        screen.Dispatch(new MouseInput(MouseAction.Move, MouseButton.Left, border + dragRows, anyColumn));

        var report = Assert.Single(moved);
        Assert.Same(top, report.Before);
        Assert.Same(bottom, report.After);
        Assert.Equal(shared + dragRows, report.BeforeSize);
        Assert.Equal(shared - dragRows, report.AfterSize);
    }

    // A look of the host's own: a rule in one colour, whatever the theme says.
    private sealed class RedBorders : SplitBorderTemplate
    {
        public static readonly Style Red = new() { Foreground = Color.Red };

        public List<SplitBorder> Drawn { get; } = [];

        public override void Render(Canvas canvas, SplitContainer container, SplitBorder border)
        {
            Drawn.Add(border);
            canvas.VerticalRule(0, border.Position, canvas.Height, Red);
        }
    }

    [Fact]
    public void A_border_template_decides_how_the_borders_look()
    {
        const int rows = 10, columns = 41, rightColumns = 15, anyRow = 3;
        const int border = columns - rightColumns - 1;   // the column between the two
        var screen = NewScreen();
        var template = new RedBorders();
        var split = screen.Add(new SplitContainer(SplitOrientation.Columns) { Bounds = new Rect(0, 0, rows, columns), BorderTemplate = template });
        var left = split.Add(new Element(), 0);
        var right = split.Add(new Element(), rightColumns);
        var surface = new Surface(rows, columns);

        screen.Render(surface);

        Assert.Equal(new SplitBorder(SplitOrientation.Columns, border, left, right, IsDragged: false), template.Drawn[^1]);
        Assert.Equal('│', surface.RowText(anyRow)[border]);
        Assert.Equal(RedBorders.Red.Foreground, surface.StyleAt(anyRow, border).Foreground);
    }

    // A window side by side with a column divided in two: left | (top / bottom).
    private static (Screen Screen, SplitContainer Outer, Element Left, Element Top, Element Bottom) Divided(int rows, int columns, int rightColumns, int bottomRows, ActiveBorderTemplate template)
    {
        var screen = NewScreen(rows, columns);
        var outer = screen.Add(new SplitContainer(SplitOrientation.Columns) { Bounds = new Rect(0, 0, rows, columns), BorderTemplate = template });
        var left = outer.Add(new Element { IsFocusable = true }, 0);
        var column = outer.Add(new SplitContainer(SplitOrientation.Rows) { BorderTemplate = template }, rightColumns);
        var top = column.Add(new Element { IsFocusable = true }, 0);
        var bottom = column.Add(new Element { IsFocusable = true }, bottomRows);
        return (screen, outer, left, top, bottom);
    }

    [Fact]
    public void The_borders_beside_the_active_element_light_up_across_nested_splits()
    {
        const int rows = 20, columns = 41, rightColumns = 20, bottomRows = 9;
        const int divider = columns - rightColumns - 1;      // the column between left and the right column
        const int middle = rows - bottomRows - 1;            // the row between top and bottom
        const int besideTop = middle / 2, besideBottom = middle + 3, inTheRightColumn = divider + 5;
        var template = new ActiveBorderTemplate();
        var (screen, _, _, _, bottom) = Divided(rows, columns, rightColumns, bottomRows, template);
        var surface = new Surface(rows, columns);
        template.Active = bottom;

        screen.Render(surface);

        var lit = screen.Theme.ActiveBorder.Foreground;
        Assert.Equal(lit, surface.StyleAt(besideBottom, divider).Foreground);       // the outer border, beside it
        Assert.NotEqual(lit, surface.StyleAt(besideTop, divider).Foreground);       // and not beside the pane above it
        Assert.Equal(lit, surface.StyleAt(middle, inTheRightColumn).Foreground);    // the inner border above it
    }

    [Fact]
    public void With_no_active_element_the_focused_one_lights_its_borders()
    {
        const int rows = 20, columns = 41, rightColumns = 20, bottomRows = 9;
        const int divider = columns - rightColumns - 1;
        const int middle = rows - bottomRows - 1;
        const int anyRow = 3, inTheRightColumn = divider + 5;
        var template = new ActiveBorderTemplate();
        var (screen, _, left, _, _) = Divided(rows, columns, rightColumns, bottomRows, template);
        var surface = new Surface(rows, columns);
        Assert.True(screen.Focus.Focus(left));

        screen.Render(surface);

        var lit = screen.Theme.ActiveBorder.Foreground;
        Assert.Equal(lit, surface.StyleAt(anyRow, divider).Foreground);
        Assert.NotEqual(lit, surface.StyleAt(middle, inTheRightColumn).Foreground); // not beside it
    }

    [Fact]
    public void A_border_cannot_squeeze_a_window_below_the_minimum()
    {
        var screen = NewScreen();
        var split = screen.Add(new SplitContainer(SplitOrientation.Rows) { Bounds = new Rect(0, 0, 21, 40) });
        var top = split.Add(new Element(), 0);
        split.Add(new Element(), 0);
        screen.Render(new Surface(21, 40));

        screen.Dispatch(new MouseInput(MouseAction.Press, MouseButton.Left, 10, 5));
        screen.Dispatch(new MouseInput(MouseAction.Move, MouseButton.Left, 0, 5));
        screen.Render(new Surface(21, 40));

        Assert.Equal(split.MinimumSize, top.Bounds.Height);
    }

    [Fact]
    public void A_window_stacked_below_uses_its_title_bar_as_the_border_and_spends_no_row_on_a_line()
    {
        var screen = NewScreen();
        var split = screen.Add(new SplitContainer(SplitOrientation.Rows) { Bounds = new Rect(0, 0, 20, 40) });
        var top = split.Add(new Element(), 0);
        var window = split.Add(new Window(new Element(), "eXecute"), 8);
        var surface = new Surface(20, 60);

        screen.Render(surface);

        Assert.Equal(12, top.Bounds.Height);
        Assert.Equal(12, window.Bounds.Row);   // right under the content above: no "───" row
        Assert.DoesNotContain('─', surface.RowText(11) + surface.RowText(12));
    }

    [Fact]
    public void Dragging_a_title_bar_resizes_but_its_lights_stay_buttons()
    {
        var screen = NewScreen();
        var split = screen.Add(new SplitContainer(SplitOrientation.Rows) { Bounds = new Rect(0, 0, 20, 40) });
        var top = split.Add(new Element(), 0);
        var window = split.Add(new Window(new Element(), "eXecute"), 8);
        var asked = new List<WindowCommand>();
        window.Command += (_, e) => asked.Add(e.Command);
        screen.Render(new Surface(20, 60));

        screen.Dispatch(new MouseInput(MouseAction.Press, MouseButton.Left, 12, 20));
        screen.Dispatch(new MouseInput(MouseAction.Move, MouseButton.Left, 6, 20));
        screen.Dispatch(new MouseInput(MouseAction.Release, MouseButton.Left, 6, 20));
        screen.Render(new Surface(20, 60));
        Assert.Equal(6, top.Bounds.Height);
        Assert.Equal(6, window.Bounds.Row);
        Assert.Equal(14, window.Bounds.Height);

        Click(screen, 6, 3);   // the yellow light: still a button, not a drag
        Assert.Equal([WindowCommand.Minimise], asked);
        Assert.Equal(6, window.Bounds.Row);
    }
    [Fact]
    public void A_click_on_the_title_bar_focuses_the_client_area_where_it_was_last()
    {
        var screen = NewScreen();
        var split = screen.Add(new SplitContainer(SplitOrientation.Columns) { Bounds = new Rect(0, 0, 20, 60) });
        var list = new Element { IsFocusable = true };
        var second = new Element { IsFocusable = true };
        var inner = new SplitContainer(SplitOrientation.Rows);
        inner.Add(list, 0);
        inner.Add(second, 0);
        var left = split.Add(new Window(inner, "Directory"), 0);
        var other = new Element { IsFocusable = true };
        var right = split.Add(new Window(other, "Info"), 0);
        screen.Render(new Surface(20, 60));

        Click(screen, 0, 20);              // Directory's title bar: its first focusable element
        Assert.Same(list, screen.Focus.Focused);

        screen.Focus.Focus(second);
        Click(screen, 0, right.Bounds.Column + 15);   // Info's title bar
        Assert.Same(other, screen.Focus.Focused);

        Click(screen, 0, 20);              // back: where it was, not the first
        Assert.Same(second, screen.Focus.Focused);
        Assert.True(left.IsFocusWithin);
    }
    [Theory]
    [InlineData(TaskBarPosition.Top, 0)]
    [InlineData(TaskBarPosition.BottomRight, -1)]
    [InlineData(TaskBarPosition.BottomCenter, -2)]
    [InlineData(TaskBarPosition.BottomLeft, 0)]
    public void The_taskbar_aligns_its_entries_by_position(TaskBarPosition position, int expected)
    {
        var screen = NewScreen();
        var bar = screen.Add(new TaskBar { Position = position, Bounds = new Rect(0, 0, 1, 60) });
        bar.Entries.Add(new TaskBarEntry("Tree"));
        var surface = new Surface(20, 60);

        screen.Render(surface);

        var start = surface.RowText(0).IndexOf('●', StringComparison.Ordinal) - 1;
        var width = TextCells.Width(TaskBar.TextOf(bar.Entries[0]));
        Assert.Equal(expected switch { 0 => 0, -1 => 60 - width, _ => (60 - width) / 2 }, start);
    }

    [Fact]
    public void The_left_label_comes_before_the_entries()
    {
        const int width = 60;
        const string label = "[work] ";
        var screen = NewScreen(width: width);
        var bar = screen.Add(new TaskBar { Position = TaskBarPosition.BottomLeft, Left = label, Right = "09:05", Bounds = new Rect(0, 0, 1, width) });
        bar.Entries.Add(new TaskBarEntry("0:pwsh*"));
        var surface = new Surface(20, width);

        screen.Render(surface);

        var row = surface.RowText(0);
        Assert.StartsWith(label + TaskBar.TextOf(bar.Entries[0]), row, StringComparison.Ordinal);
        Assert.EndsWith(" 09:05 ", row, StringComparison.Ordinal);
    }

    [Fact]
    public void A_message_takes_the_whole_bar_until_it_is_cleared()
    {
        const int width = 60;
        const string label = "[work] ", message = "copied 12 lines";
        var screen = NewScreen(width: width);
        var bar = screen.Add(new TaskBar { Position = TaskBarPosition.BottomLeft, Left = label, Bounds = new Rect(0, 0, 1, width) });
        bar.Entries.Add(new TaskBarEntry("0:pwsh*"));
        var surface = new Surface(20, width);

        bar.Message = message;
        screen.Render(surface);
        var shown = surface.RowText(0);
        var lastColumn = width - 1;
        var messageBackground = surface.StyleAt(0, lastColumn).Background;

        bar.Message = null;
        screen.Render(surface);

        Assert.Equal(message, shown.TrimEnd());
        Assert.Equal(bar.MessageStyle.Background, messageBackground);
        Assert.StartsWith(label, surface.RowText(0), StringComparison.Ordinal);
    }

    [Fact]
    public void A_failed_job_is_red_a_running_one_shows_its_progress()
    {
        var bar = new TaskBar();
        var failed = new TaskBarEntry("cmake") { State = ProgressState.Error, IsFinished = true };
        var running = new TaskBarEntry("copy") { State = ProgressState.Normal, Percent = 50 };

        Assert.Equal(bar.ErrorLight, bar.LightOf(failed));
        Assert.Equal(bar.RunningLight, bar.LightOf(running));
        Assert.Contains("copy ▄", TaskBar.TextOf(running), StringComparison.Ordinal);
    }

    [Fact]
    public void Clicking_an_entry_activates_it_or_opens_its_menu_of_jobs()
    {
        var screen = NewScreen();
        var bar = screen.Add(new TaskBar { Bounds = new Rect(0, 0, 1, 60) });
        var window = new TaskBarEntry("Tree");
        var drive = new TaskBarEntry("C:")
        {
            Menu = () => [new MenuItem("cmake --build") { Light = Color.BrightRed, Detail = "failed" }],
        };
        bar.Entries.Add(window);
        bar.Entries.Add(drive);
        TaskBarEntry? activated = null;
        bar.Activated += (_, e) => activated = e.Entry;
        screen.Render(new Surface(20, 60));

        Click(screen, 0, 2);
        Assert.Same(window, activated);

        Click(screen, 0, TextCells.Width(TaskBar.TextOf(window)) + 2);
        var menu = Assert.IsType<ContextMenu>(screen.Focus.Focused);
        var surface = new Surface(20, 60);
        screen.Render(surface);
        Assert.Contains("cmake --build", surface.RowText(2), StringComparison.Ordinal);
        Assert.Contains("failed", surface.RowText(2), StringComparison.Ordinal);
        Assert.Equal(Color.BrightRed, surface.StyleAt(2, menu.Bounds.Column + 2).Foreground);
    }

    private static (Screen Screen, Desktop Desktop, Window Tree, Window Files) NewDesktop(TaskBarPosition position = TaskBarPosition.Top)
    {
        var screen = NewScreen(20, 60);
        var root = new SplitContainer(SplitOrientation.Rows);
        var tree = root.Add(new Window(new Element { IsFocusable = true }, "Tree"), 0);
        var files = root.Add(new Window(new Element { IsFocusable = true }, "Files"), 0);
        var desktop = screen.Add(new Desktop(root) { Bounds = new Rect(0, 0, 20, 60), BarPosition = position });
        desktop.Track(tree);
        desktop.Track(files);
        screen.Render(new Surface(20, 60));
        return (screen, desktop, tree, files);
    }

    [Fact]
    public void The_desktop_puts_the_taskbar_on_top_and_tiles_the_windows_under_it()
    {
        var (_, desktop, tree, files) = NewDesktop();

        Assert.Equal(0, desktop.TaskBar.Bounds.Row);
        Assert.Equal(1, desktop.Root.Bounds.Row);
        Assert.Equal(["Tree", "Files"], desktop.TaskBar.Entries.Select(e => e.Title));
        Assert.True(files.Bounds.Row > tree.Bounds.Row);
    }

    [Fact]
    public void A_right_border_frames_the_edge_and_meets_the_footers_line_in_a_corner()
    {
        const int height = 20, width = 60, footerRows = 2;
        var screen = NewScreen(height, width);
        var root = new SplitContainer(SplitOrientation.Rows);
        root.Add(new Window(new Element { IsFocusable = true }, "Tree"), 0);
        var footer = new Element(); // takes the footer's rows
        var desktop = screen.Add(new Desktop(root) { Bounds = new Rect(0, 0, height, width), Footer = footer, FooterRows = footerRows, RightBorder = true });
        var surface = new Surface(height, width);

        screen.Render(surface);
        var last = width - 1;
        var ruleRow = footer.Bounds.Row - 1;

        Assert.Equal(width - 1, desktop.Root.Bounds.Width);       // the windows stop before the border
        Assert.Equal("│", surface.RowText(ruleRow - 1)[last..]);
        Assert.Equal("┘", surface.RowText(ruleRow)[last..]);
    }

    [Fact]
    public void At_the_bottom_the_taskbar_takes_the_last_row()
    {
        var (_, desktop, _, _) = NewDesktop(TaskBarPosition.BottomRight);

        Assert.Equal(19, desktop.TaskBar.Bounds.Row);
        Assert.Equal(0, desktop.Root.Bounds.Row);
    }

    [Fact]
    public void The_yellow_light_minimises_to_the_taskbar_and_the_entry_restores()
    {
        var (screen, desktop, tree, files) = NewDesktop();
        var surface = new Surface(20, 60);

        Click(screen, files.ScreenBounds.Row, 3);
        screen.Render(surface);
        Assert.False(files.IsVisible);
        Assert.True(desktop.TaskBar.Entries[1].IsMinimised);
        Assert.Equal(19, tree.Bounds.Height);   // the space went to the Tree

        Click(screen, 0, TextCells.Width(TaskBar.TextOf(desktop.TaskBar.Entries[0])) + 2);
        screen.Render(surface);
        Assert.True(files.IsVisible);
        Assert.True(files.IsFocusWithin);
    }

    [Fact]
    public void Restoring_a_window_from_the_taskbar_tells_the_host_which_window()
    {
        var (screen, desktop, _, files) = NewDesktop();
        var restored = new List<object?>();
        desktop.Restored += (s, _) => restored.Add(s);
        Click(screen, files.ScreenBounds.Row, 3); // minimised
        screen.Render(new Surface(20, 60));

        Click(screen, 0, TextCells.Width(TaskBar.TextOf(desktop.TaskBar.Entries[0])) + 2);

        Assert.Equal([files], restored);
    }

    [Fact]
    public void The_green_light_makes_a_window_full_screen_and_back_into_its_tile()
    {
        var (screen, desktop, tree, files) = NewDesktop();
        screen.Focus.Focus(files.Content);

        Click(screen, files.ScreenBounds.Row, 5);
        screen.Render(new Surface(20, 60));
        Assert.Equal(new Rect(0, 0, 20, 60), files.Bounds);
        Assert.True(files.IsFocusWithin);

        Click(screen, 0, 5);
        screen.Render(new Surface(20, 60));
        Assert.Same(desktop.Root, files.Parent);
        Assert.Equal([tree, files], desktop.Root.Children);
        Assert.False(files.IsFullScreen);
    }

    [Fact]
    public void The_red_light_asks_the_host()
    {
        var (screen, desktop, tree, _) = NewDesktop();
        Window? closing = null;
        desktop.CloseRequested += (s, _) => closing = (Window)s!;

        Click(screen, tree.ScreenBounds.Row, 1);

        Assert.Same(tree, closing);
        Assert.True(tree.IsVisible);
    }

    // A panel with a heading, then a rule across it (as a statistics panel has).
    private sealed class RuledPanel(string heading) : Element
    {
        public override void Render(Canvas canvas)
        {
            const int headingRow = 0, ruleRow = 1, left = 0;
            canvas.Write(headingRow, left, heading, default);
            canvas.HorizontalRule(ruleRow, left, canvas.Width);
        }
    }
}