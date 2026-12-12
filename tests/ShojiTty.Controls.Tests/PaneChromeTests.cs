using ShojiTty.Terminal;

namespace ShojiTty.Controls.Tests;

/// <summary>What surrounds a program in a pane: the built-in chromes, their options, and one of an application's own.</summary>
public class PaneChromeTests
{
    private const int ScreenRows = 10;
    private const int ScreenColumns = 40;
    private const int PaneRow = 2;
    private const int PaneRows = 6;
    private const string Title = "tasks";
    private const string Focused = "focused";

    private static (Screen Screen, TerminalPane Pane, Surface Surface) Draw(PaneChrome chrome)
    {
        var screen = new Screen(ScreenRows, ScreenColumns, new UiThread());
        var pane = screen.Add(new TerminalPane { Bounds = new Rect(PaneRow, 0, PaneRows, ScreenColumns), Title = Title, Chrome = chrome });
        screen.Focus.Focus(pane);
        var surface = new Surface(ScreenRows, ScreenColumns);
        screen.Render(surface);
        return (screen, pane, surface);
    }

    [Fact]
    public void A_title_bar_leaves_the_program_the_full_width_below_it()
    {
        const int titleBarRows = 1;

        var (_, pane, surface) = Draw(PaneChrome.TitleBar);

        Assert.Equal(new Rect(PaneRow + titleBarRows, 0, PaneRows - titleBarRows, ScreenColumns), pane.ScreenInterior);
        Assert.Contains(Title, surface.RowText(PaneRow), StringComparison.Ordinal);
        Assert.Contains(Focused, surface.RowText(PaneRow), StringComparison.Ordinal);
    }

    [Fact]
    public void No_chrome_gives_the_program_all_of_the_pane_and_draws_nothing()
    {
        var (_, pane, surface) = Draw(PaneChrome.None);

        Assert.Equal(new Rect(PaneRow, 0, PaneRows, ScreenColumns), pane.ScreenInterior);
        Assert.DoesNotContain(Title, surface.RowText(PaneRow), StringComparison.Ordinal);
    }

    [Fact]
    public void A_frame_takes_other_glyphs_and_only_the_labels_asked_for()
    {
        const string topLeft = "╭";
        const string bottomRight = "╯";
        var chrome = new FrameChrome { Glyphs = FrameGlyphs.Rounded, Labels = PaneLabels.Title };

        var (_, _, surface) = Draw(chrome);

        var top = surface.RowText(PaneRow);
        Assert.StartsWith(topLeft, top, StringComparison.Ordinal);
        Assert.EndsWith(bottomRight, surface.RowText(PaneRow + PaneRows - 1), StringComparison.Ordinal);
        Assert.Contains(Title, top, StringComparison.Ordinal);
        Assert.DoesNotContain(Focused, top, StringComparison.Ordinal);
    }

    [Fact]
    public void A_running_progress_shows_on_the_frame_as_its_percent()
    {
        const int percent = 40;
        var (screen, pane, surface) = Draw(PaneChrome.Frame);

        pane.Progress = ProgressState.Normal;
        pane.ProgressPercent = percent;
        screen.Render(surface);

        Assert.Contains($"{percent}%", surface.RowText(PaneRow), StringComparison.Ordinal);
    }

    [Fact]
    public void An_application_can_bring_a_chrome_of_its_own()
    {
        const string footer = "[ esc: back ]";
        var chrome = new FooterChrome(footer);

        var (_, pane, surface) = Draw(chrome);

        Assert.Equal(new Rect(PaneRow, 0, PaneRows - 1, ScreenColumns), pane.ScreenInterior); // the program above, the footer below
        Assert.StartsWith(footer, surface.RowText(PaneRow + PaneRows - 1), StringComparison.Ordinal);
    }

    // A chrome of an application's own: one line at the bottom.
    private sealed class FooterChrome(string text) : PaneChrome
    {
        public override Rect InteriorOf(Size size) => size.Height < 2 ? default : new Rect(0, 0, size.Height - 1, size.Width);

        public override void Render(Canvas canvas, TerminalPane pane) => canvas.Write(canvas.Height - 1, 0, text, pane.FrameStyle);
    }
}
