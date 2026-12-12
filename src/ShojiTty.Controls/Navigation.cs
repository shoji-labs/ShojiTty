using ShojiTty.Terminal;

namespace ShojiTty.Controls;

/// <summary>
/// What the user wants, independent of the device: arrow keys, Tab and
/// Enter/Esc map to it, and so can a gamepad's D-pad, bumpers and A/B.
/// </summary>
public enum NavigationAction
{
    /// <summary>Move up.</summary>
    Up,

    /// <summary>Move down.</summary>
    Down,

    /// <summary>Move left.</summary>
    Left,

    /// <summary>Move right.</summary>
    Right,

    /// <summary>The next element in focus order (Tab, right bumper).</summary>
    Next,

    /// <summary>The previous element in focus order (Shift+Tab, left bumper).</summary>
    Previous,

    /// <summary>Activate (Enter, gamepad A).</summary>
    Accept,

    /// <summary>
    /// Back (Esc, gamepad B): leave the current context, e.g. close a dialog,
    /// return from the prompt to browsing, go to the parent container. No
    /// default action: the focused element or an ancestor decides.
    /// </summary>
    Back,
}

/// <summary>
/// A navigation intent from a non-keyboard source (e.g. a gamepad), posted
/// to the UI thread and dispatched like any input.
/// </summary>
/// <param name="Action">The intent.</param>
public sealed record NavigationInput(NavigationAction Action) : InputEvent;

/// <summary>A routed navigation intent.</summary>
public sealed class NavigateEventArgs(NavigationAction action, InputEvent origin, Element target) : RoutedEventArgs(target)
{
    /// <summary>The intent.</summary>
    public NavigationAction Action { get; } = action;

    /// <summary>What produced it: a <see cref="KeyInput"/> or a <see cref="NavigationInput"/>.</summary>
    public InputEvent Origin { get; } = origin;
}

/// <summary>
/// Explicit directional neighbours of an element. Where one is set, it wins
/// over the automatic (geometric) choice for that direction.
/// </summary>
public sealed class DirectionalTargets
{
    /// <summary>The element Up moves focus to.</summary>
    public Element? Up { get; set; }

    /// <summary>The element Down moves focus to.</summary>
    public Element? Down { get; set; }

    /// <summary>The element Left moves focus to.</summary>
    public Element? Left { get; set; }

    /// <summary>The element Right moves focus to.</summary>
    public Element? Right { get; set; }

    internal Element? For(NavigationAction action) => action switch
    {
        NavigationAction.Up => Up,
        NavigationAction.Down => Down,
        NavigationAction.Left => Left,
        NavigationAction.Right => Right,
        _ => null,
    };
}

/// <summary>
/// Picks the element to focus in a direction from the screen geometry:
/// candidates must lie beyond the focused element in that direction; those
/// overlapping it across the axis (in line with it) come first, then the
/// nearest, then the least offset, then document order.
/// </summary>
internal static class DirectionalSearch
{
    public static Element? Find(Element from, IEnumerable<Element> candidates, NavigationAction direction)
    {
        var origin = from.VisibleBounds;
        return candidates
            .Where(c => c != from && !c.IsDescendantOf(from) && !from.IsDescendantOf(c))
            .Select((c, order) => (Element: c, Order: order, Score: Score(origin, c.VisibleBounds, direction)))
            .Where(x => x.Score is not null)
            .OrderBy(x => x.Score!.Value.Offset > 0)
            .ThenBy(x => x.Score!.Value.Gap)
            .ThenBy(x => x.Score!.Value.Offset)
            .ThenBy(x => x.Order)
            .Select(x => x.Element)
            .FirstOrDefault();
    }

    /// <summary>
    /// Gap along the direction and offset across it (0 when the two overlap
    /// across the axis), or null when <paramref name="c"/> is not in that direction.
    /// Elements may share an edge row or column (frames do), so "beyond" means
    /// both edges are further along, not that they are disjoint.
    /// </summary>
    private static (int Gap, int Offset)? Score(Rect o, Rect c, NavigationAction direction)
    {
        if (c.IsEmpty)
        {
            return null;
        }

        return direction switch
        {
            NavigationAction.Down when c.Row > o.Row && c.Bottom > o.Bottom
                => (Math.Max(0, c.Row - o.Bottom), Offset(o.Column, o.Right, c.Column, c.Right)),
            NavigationAction.Up when c.Row < o.Row && c.Bottom < o.Bottom
                => (Math.Max(0, o.Row - c.Bottom), Offset(o.Column, o.Right, c.Column, c.Right)),
            NavigationAction.Right when c.Column > o.Column && c.Right > o.Right
                => (Math.Max(0, c.Column - o.Right), Offset(o.Row, o.Bottom, c.Row, c.Bottom)),
            NavigationAction.Left when c.Column < o.Column && c.Right < o.Right
                => (Math.Max(0, o.Column - c.Right), Offset(o.Row, o.Bottom, c.Row, c.Bottom)),
            _ => null,
        };
    }

    /// <summary>0 when [a1,a2) and [b1,b2) overlap; otherwise how far apart they are (1 when they only touch).</summary>
    private static int Offset(int a1, int a2, int b1, int b2)
    {
        var overlap = Math.Min(a2, b2) - Math.Max(a1, b1);
        return overlap > 0 ? 0 : 1 - overlap;
    }
}
