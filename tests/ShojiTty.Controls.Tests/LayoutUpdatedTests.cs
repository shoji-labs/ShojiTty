using ShojiTty.Terminal;

namespace ShojiTty.Controls.Tests;

public class LayoutUpdatedTests
{
    private static readonly Rect WindowPlace = new(2, 0, 10, 40);
    private static readonly Rect ContentPlace = new(1, 0, 9, 40);

    private static (Element Window, Element Content) WindowWithContent()
    {
        var window = new Element();
        var content = new Element { Bounds = ContentPlace };
        window.Add(content);
        return (window, content);
    }

    [Fact]
    public void Arranging_in_the_same_place_again_raises_nothing()
    {
        var (window, content) = WindowWithContent();
        window.Arrange(WindowPlace);
        var raised = 0;
        content.LayoutUpdated += (_, _) => raised++;
        window.Arrange(WindowPlace);
        Assert.Equal(0, raised);
    }

    [Fact]
    public void Content_shown_again_in_the_same_place_is_laid_out_anew()
    {
        // A minimised window restored: what was drawn there meanwhile must go.
        var (window, content) = WindowWithContent();
        window.Arrange(WindowPlace);
        var raised = 0;
        content.LayoutUpdated += (_, _) => raised++;
        window.IsVisible = false;
        window.IsVisible = true;
        window.Arrange(WindowPlace);
        Assert.Equal(1, raised);
    }
}
