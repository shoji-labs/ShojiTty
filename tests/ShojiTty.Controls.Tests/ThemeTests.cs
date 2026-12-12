using ShojiTty.Terminal;

namespace ShojiTty.Controls.Tests;

/// <summary>Elements draw with their theme, inherited from their parent; windows follow its chrome.</summary>
public class ThemeTests
{
    private const int Height = 6;
    private const int Width = 40;
    private const string Title = "Directory";
    private static readonly Style Container = Style.Colors(Color.BrightYellow, Color.Blue);
    private static readonly Style Bar = Style.Colors(Color.Black, Color.White);
    private static readonly Style Background = Style.Colors(Color.BrightCyan, Color.Blue);

    private static Theme Blue => Theme.Ansi with { Name = "Blue", Container = Container, Bar = Bar, Background = Background };

    [Fact]
    public void Without_a_theme_elements_keep_the_built_in_colours_and_the_screen_is_not_cleared()
    {
        var screen = new Screen(Height, Width, new UiThread());
        var surface = new Surface(Height, Width);

        screen.Render(surface);

        Assert.Equal(Theme.Ansi, screen.Theme);
        Assert.NotEqual(Background.Background, surface.StyleAt(0, 0).Background);
    }

    [Fact]
    public void What_no_element_covers_takes_the_themes_background()
    {
        var screen = new Screen(Height, Width, new UiThread()) { Theme = Blue };
        var surface = new Surface(Height, Width);

        screen.Render(surface);

        Assert.Equal(Background.Background, surface.StyleAt(Height - 1, Width - 1).Background);
    }

    [Fact]
    public void A_state_is_a_label_with_text_that_reads_on_its_colour()
    {
        var running = Theme.Label(Style.Colors(Color.BrightCyan));
        var failed = Theme.Label(Style.Colors(Color.FromRgb(0x80, 0, 0)));

        Assert.Equal(Color.BrightCyan, running.Background);
        Assert.Equal(Color.FromRgb(0, 0, 0), running.Foreground);          // black on a light colour
        Assert.Equal(Color.FromRgb(0xFF, 0xFF, 0xFF), failed.Foreground);  // white on a dark one
    }

    [Fact]
    public void A_narrow_window_keeps_its_title_and_drops_its_status()
    {
        const int narrow = 24;
        const string title = "Demo:\\src\\alpha", status = "1/61 · n 1500 1/1500";
        var screen = new Screen(Height, narrow, new UiThread());
        screen.Add(new Window(new Element(), title) { Status = status, Bounds = new Rect(0, 0, Height, narrow) });
        var surface = new Surface(Height, narrow);

        screen.Render(surface);

        Assert.Contains(title, surface.RowText(0), StringComparison.Ordinal);
        Assert.DoesNotContain("1500", surface.RowText(0), StringComparison.Ordinal);
    }

    [Fact]
    public void Windows_chrome_puts_the_title_left_and_minimise_full_screen_close_on_the_right()
    {
        var screen = new Screen(Height, Width, new UiThread()) { Theme = Theme.Ansi with { Chrome = WindowChrome.Windows } };
        var window = screen.Add(new Window(new Element(), Title) { Bounds = new Rect(0, 0, Height, Width) });
        var surface = new Surface(Height, Width);

        screen.Render(surface);
        var bar = surface.RowText(0);

        Assert.StartsWith(" " + Title, bar, StringComparison.Ordinal);
        Assert.EndsWith("─ □ × ", bar, StringComparison.Ordinal);
        Assert.Equal(WindowCommand.Close, window.ButtonAt(Width - 2));
        Assert.Equal(WindowCommand.FullScreen, window.ButtonAt(Width - 4));
        Assert.Equal(WindowCommand.Minimise, window.ButtonAt(Width - 6));
        Assert.Null(window.ButtonAt(1)); // where the macOS lights would be: the title
    }
}
