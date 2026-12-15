using ShojiTty.Terminal;

namespace ShojiTty.Controls;

/// <summary>
/// The colours of every element, by role (user, 2026-10-26: "move to
/// themes", XTreeGold's look the default, with light and dark ones too).
/// An element draws with its <see cref="Element.Theme"/>, its own or its
/// parent's; a style an element was given explicitly wins over the theme.
/// The roles follow ZTW's colour settings (frames, directory, file window,
/// bar, tags, history and menus, viewer hits) plus what VTree adds
/// (windows, the taskbar, job states). Themes are data: the module reads
/// them from <c>Theme.psd1</c>; <see cref="Ansi"/> is the built-in one, the
/// widgets' own colours, which also fills any role a theme leaves out.
/// </summary>
public sealed record Theme
{
    /// <summary>The theme's name (<c>XTreeGold</c>, <c>Dark</c>...).</summary>
    public string Name { get; init; } = "Dark ANSI";

    /// <summary>What it is, for the theme picker.</summary>
    public string Description { get; init; } = "The terminal's 16 colours on black";

    /// <summary>How windows' title bars are laid out: macOS (lights on the left) or Windows (buttons on the right).</summary>
    public WindowChrome Chrome { get; init; } = WindowChrome.MacOS;

    /// <summary>What no element covers.</summary>
    public Style Background { get; init; } = Style.Colors(Color.BrightBlue, Color.Black);

    /// <summary>Frames, rules, labels, menu words and status text (ZTW's FRAMES).</summary>
    public Style Frame { get; init; } = Style.Colors(Color.BrightBlue, Color.Black);

    /// <summary>Values, keys in menus and typed text.</summary>
    public Style Value { get; init; } = Style.Colors(Color.BrightYellow, Color.Black);

    /// <summary>The tree's containers (ZTW's DIRECTORY).</summary>
    public Style Container { get; init; } = Style.Colors(Color.BrightCyan, Color.Black);

    /// <summary>The item list's items (ZTW's NORMAL).</summary>
    public Style Item { get; init; } = Style.Colors(Color.BrightYellow, Color.Black);

    /// <summary>The roles' former names (a theme written before 2026-10-28), each to its name now.</summary>
    public static IReadOnlyDictionary<string, string> RenamedRoles { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Folder"] = nameof(Container),
        ["File"] = nameof(Item),
    };

    /// <summary>The highlight bar (ZTW's BAR).</summary>
    public Style Bar { get; init; } = Style.Colors(Color.Black, Color.BrightCyan);

    /// <summary>Tag marks (ZTW's TAGN).</summary>
    public Style Tag { get; init; } = Style.Colors(Color.BrightMagenta, Color.Black);

    /// <summary>Errors, failed jobs.</summary>
    public Style Error { get; init; } = Style.Colors(Color.BrightRed, Color.Black);

    /// <summary>Warnings, jobs that finished with errors.</summary>
    public Style Warning { get; init; } = Style.Colors(Color.BrightYellow, Color.Black);

    /// <summary>Done: a job that succeeded.</summary>
    public Style Done { get; init; } = Style.Colors(Color.BrightGreen, Color.Black);

    /// <summary>Running: a job's progress on the status line and in windows.</summary>
    public Style Running { get; init; } = Style.Colors(Color.BrightCyan, Color.Black);

    /// <summary>A tree node changed since it was seen.</summary>
    public Style Changed { get; init; } = Style.Colors(Color.BrightWhite, Color.Black);

    /// <summary>A tree node a job is working on (the heavy path).</summary>
    public Style Busy { get; init; } = Style.Colors(Color.BrightYellow, Color.Black);

    /// <summary>Windows over the others: history, the application menu, Browse (ZTW's HISTORY, MENU, BROWSE).</summary>
    public Style Popup { get; init; } = Style.Colors(Color.Black, Color.Cyan);

    /// <summary>Keys and values in a <see cref="Popup"/>.</summary>
    public Style PopupKey { get; init; } = Style.Colors(Color.Blue, Color.Cyan);

    /// <summary>The highlight bar in a <see cref="Popup"/>.</summary>
    public Style PopupBar { get; init; } = Style.Colors(Color.BrightWhite, Color.Blue);

    /// <summary>A context menu's items.</summary>
    public Style Menu { get; init; } = Style.Colors(Color.BrightWhite, Color.Black);

    /// <summary>A context menu's items that cannot be chosen.</summary>
    public Style MenuDisabled { get; init; } = Style.Colors(Color.BrightBlack, Color.Black);

    /// <summary>The lines between windows.</summary>
    public Style Border { get; init; } = Style.Colors(Color.BrightBlack, Color.Black);

    /// <summary>A border while it is dragged.</summary>
    public Style Drag { get; init; } = Style.Colors(Color.BrightCyan, Color.Black);

    /// <summary>The part of a border beside the active element (<see cref="ActiveBorderTemplate"/>).</summary>
    public Style ActiveBorder { get; init; } = Style.Colors(Color.Green, Color.Black);

    /// <summary>A window's title bar.</summary>
    public Style TitleBar { get; init; } = Style.Colors(Color.White, Color.BrightBlack);

    /// <summary>The title bar of the window with the focus.</summary>
    public Style ActiveTitleBar { get; init; } = Style.Colors(Color.Black, Color.White);

    /// <summary>The taskbar.</summary>
    public Style TaskBar { get; init; } = Style.Colors(Color.White, Color.BrightBlack);

    /// <summary>A minimised window's entry on the taskbar.</summary>
    public Style TaskBarDim { get; init; } = Style.Colors(Color.Black, Color.BrightBlack);

    /// <summary>A terminal pane's title.</summary>
    public Style PaneTitle { get; init; } = Style.Colors(Color.BrightWhite, Color.Black);

    /// <summary>A file's text in the viewer, a grid's cells.</summary>
    public Style Text { get; init; } = Style.Colors(Color.White, Color.Black);

    /// <summary>A grid's column names.</summary>
    public Style Heading { get; init; } = new() { Foreground = Color.BrightYellow, Background = Color.Black, Bold = true };

    /// <summary>The search hit in the viewer (ZTW's VHITC).</summary>
    public Style Hit { get; init; } = Style.Colors(Color.BrightWhite, Color.Cyan);

    /// <summary>Other matches on the viewer's page (ZTW's VHITO).</summary>
    public Style OtherHit { get; init; } = Style.Colors(Color.Black, Color.White);

    /// <summary>The cursor of a line being typed.</summary>
    public Style Cursor { get; init; } = Style.Colors(Color.Black, Color.BrightYellow);

    // Source code's colours (SyntaxRole): foreground only, drawn on Text's background,
    // so a theme that leaves them out still colours code on its own background.

    /// <summary>Comments in source code.</summary>
    public Style Comment { get; init; } = new() { Foreground = Color.BrightBlack, Italic = true };

    /// <summary>Keywords in source code.</summary>
    public Style Keyword { get; init; } = new() { Foreground = Color.BrightBlue };

    /// <summary>Strings in source code.</summary>
    public Style StringLiteral { get; init; } = new() { Foreground = Color.Yellow };

    /// <summary>Numbers in source code.</summary>
    public Style NumberLiteral { get; init; } = new() { Foreground = Color.BrightGreen };

    /// <summary>Language constants in source code (<c>true</c>, <c>null</c>).</summary>
    public Style Constant { get; init; } = new() { Foreground = Color.BrightBlue };

    /// <summary>Type names in source code.</summary>
    public Style TypeName { get; init; } = new() { Foreground = Color.BrightCyan };

    /// <summary>Function names in source code.</summary>
    public Style FunctionName { get; init; } = new() { Foreground = Color.BrightYellow };

    /// <summary>Variables in source code.</summary>
    public Style VariableName { get; init; } = new() { Foreground = Color.Cyan };

    /// <summary>Markup tags.</summary>
    public Style TagName { get; init; } = new() { Foreground = Color.BrightBlue };

    /// <summary>Markup attributes.</summary>
    public Style AttributeName { get; init; } = new() { Foreground = Color.BrightCyan };

    /// <summary>
    /// <paramref name="role"/>'s style for source code: its foreground (and
    /// bold, italic) on <see cref="Text"/>'s background; plain text for <see cref="SyntaxRole.None"/>.
    /// </summary>
    public Style Syntax(SyntaxRole role) => role switch
    {
        SyntaxRole.None => Text,
        SyntaxRole.Heading => Text with { Foreground = Heading.Foreground ?? Text.Foreground, Bold = true },
        _ => this[role.ToString()] with { Background = Text.Background },
    };

    /// <summary>The built-in theme: the terminal's 16 colours on black, the widgets' own.</summary>
    public static Theme Ansi { get; } = new();

    /// <summary>The roles by name, for themes read as data.</summary>
    public static IReadOnlyList<string> Roles { get; } =
        typeof(Theme).GetProperties().Where(p => p.PropertyType == typeof(Style) && p.GetIndexParameters().Length == 0).Select(p => p.Name).ToList();

    /// <summary>A role's style by name (see <see cref="Roles"/>).</summary>
    [System.Runtime.CompilerServices.IndexerName("Role")] // Item is a role
    public Style this[string role] =>
        typeof(Theme).GetProperty(role) is { } property && property.PropertyType == typeof(Style)
            ? (Style)property.GetValue(this)!
            : throw new ArgumentException($"'{role}' is not a theme role: {string.Join(", ", Roles)}.", nameof(role));

    /// <summary>This theme with <paramref name="role"/> set to <paramref name="style"/>.</summary>
    public Theme With(string role, Style style)
    {
        var property = typeof(Theme).GetProperty(role);
        if (property is null || property.PropertyType != typeof(Style))
        {
            throw new ArgumentException($"'{role}' is not a theme role: {string.Join(", ", Roles)}.", nameof(role));
        }

        var copy = this with { };
        property.SetValue(copy, style); // an init accessor, on a copy no one has seen yet
        return copy;
    }

    /// <summary><paramref name="style"/>'s foreground on <paramref name="over"/>'s background (a mark drawn on a role's background).</summary>
    public static Style On(Style style, Style over) => style with { Background = over.Background };

    /// <summary>
    /// A state as a label: its colour as the background, black or white text
    /// whichever reads better on it (a window's "working" on its title bar:
    /// cyan text on a grey bar could not be read).
    /// </summary>
    public static Style Label(Style state)
    {
        var colour = state.Foreground ?? Color.White;
        return new Style { Foreground = IsLight(colour) ? Color.FromRgb(0, 0, 0) : Color.FromRgb(0xFF, 0xFF, 0xFF), Background = colour };
    }

    // Light or dark by luminance: RGB as it is, the 16 by their usual (VGA) values.
    private static bool IsLight(Color colour)
    {
        var (r, g, b) = colour.Kind == ColorKind.Rgb ? (colour.R, colour.G, colour.B) : Vga(colour.Index);
        return (0.299 * r) + (0.587 * g) + (0.114 * b) > 140;
    }

    /// <summary>
    /// A colour as RGB (a picture is laid on a background that must be one):
    /// RGB as it is, the 16 by their usual (VGA) values, the 256-colour
    /// palette's cube and greys by their xterm values; the terminal's default
    /// as black, since its real value is unknown.
    /// </summary>
    public static Color AsRgb(Color colour) => colour.Kind switch
    {
        ColorKind.Rgb => colour,
        ColorKind.Basic => FromTuple(Vga(colour.Index)),
        ColorKind.Indexed when colour.Index < 16 => FromTuple(Vga(colour.Index)),
        ColorKind.Indexed when colour.Index < 232 => Cube(colour.Index - 16),
        ColorKind.Indexed => Grey(colour.Index - 232),
        _ => Color.FromRgb(0, 0, 0),
    };

    private static Color FromTuple((byte R, byte G, byte B) rgb) => Color.FromRgb(rgb.R, rgb.G, rgb.B);

    // xterm's 6x6x6 cube: levels 0, 95, 135, 175, 215, 255.
    private static Color Cube(int index) => Color.FromRgb(Level(index / 36), Level(index / 6 % 6), Level(index % 6));

    private static byte Level(int step) => (byte)(step == 0 ? 0 : 55 + (step * 40));

    private static Color Grey(int step) => Color.FromRgb((byte)(8 + (step * 10)), (byte)(8 + (step * 10)), (byte)(8 + (step * 10)));

    private static (byte R, byte G, byte B) Vga(int index) => index switch
    {
        0 => (0x00, 0x00, 0x00), 1 => (0xAA, 0x00, 0x00), 2 => (0x00, 0xAA, 0x00), 3 => (0xAA, 0x55, 0x00),
        4 => (0x00, 0x00, 0xAA), 5 => (0xAA, 0x00, 0xAA), 6 => (0x00, 0xAA, 0xAA), 7 => (0xAA, 0xAA, 0xAA),
        8 => (0x55, 0x55, 0x55), 9 => (0xFF, 0x55, 0x55), 10 => (0x55, 0xFF, 0x55), 11 => (0xFF, 0xFF, 0x55),
        12 => (0x55, 0x55, 0xFF), 13 => (0xFF, 0x55, 0xFF), 14 => (0x55, 0xFF, 0xFF), _ => (0xFF, 0xFF, 0xFF),
    };
}
