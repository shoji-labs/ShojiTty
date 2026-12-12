using ShojiTty.Terminal;

namespace ShojiTty.Controls.Tests;

/// <summary>
/// The turning ring tied to an asynchronous action: visible and turning (by
/// its own timer, on the UI thread) only while the action runs, gone when it
/// completes or faults, the fault kept and raised.
/// </summary>
public sealed class BusyRingTests
{
    private const int Rows = 1;
    private const int Columns = 20;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    // Pumps the UI thread until the condition holds (the ring's ticks and ends are posted to it).
    private static void PumpUntil(UiThread ui, Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (!condition() && DateTime.UtcNow < deadline)
        {
            ui.Pump();
            Thread.Sleep(BusyRing.Step / 2);
        }

        Assert.True(condition(), "the UI thread never got there");
    }

    private static (Screen Screen, Surface Surface) OnScreen(Element element)
    {
        var screen = new Screen(Rows, Columns, new UiThread());
        screen.Add(element);
        screen.UpdateLayout();
        return (screen, new Surface(Rows, Columns));
    }

    [Fact]
    public void It_is_visible_and_turns_on_the_ui_thread_only_while_its_action_runs()
    {
        var reading = "Reading…";
        var work = new TaskCompletionSource();
        var ring = new BusyRing { Bounds = new Rect(0, 0, Rows, Columns), Text = reading };
        var (screen, surface) = OnScreen(ring);
        Assert.False(ring.IsVisible); // no action yet

        ring.Work = work.Task;
        screen.Render(surface);
        Assert.True(ring.IsVisible);
        Assert.True(ring.IsTurning);
        Assert.Equal($"{BusyRing.Ring[0]} {reading}", surface.RowText(0).TrimEnd());
        PumpUntil(screen.UiThread, () => ring.Frame > 0);
        screen.Render(surface);
        Assert.Equal(BusyRing.Ring[ring.Frame % BusyRing.Ring.Count], surface.RowText(0)[..1]);

        work.SetResult();
        PumpUntil(screen.UiThread, () => !ring.IsTurning);
        Assert.False(ring.IsVisible);
        Assert.Null(ring.Error);
    }

    [Fact]
    public void A_faulted_action_hides_it_and_its_error_is_kept_and_raised()
    {
        var why = "access denied";
        var work = new TaskCompletionSource();
        var ring = new BusyRing { Bounds = new Rect(0, 0, Rows, Columns) };
        var (screen, surface) = OnScreen(ring);
        Exception? raised = null;
        ring.Failed += (s, e) => raised = e;
        ring.Work = work.Task;
        screen.Render(surface);

        work.SetException(new UnauthorizedAccessException(why));
        PumpUntil(screen.UiThread, () => !ring.IsVisible);

        Assert.Equal(why, ring.Error?.Message);
        Assert.Same(ring.Error, raised);
        Assert.False(ring.IsTurning);
    }

    [Fact]
    public void Drawn_inline_by_a_view_it_shows_only_for_an_action_still_running()
    {
        var owner = new Blank { Bounds = new Rect(0, 0, Rows, Columns) };
        var (_, surface) = OnScreen(owner);
        var ring = new BusyRing(owner);
        var running = new TaskCompletionSource().Task;
        var failed = Task.FromException(new InvalidOperationException());
        var after = 7;

        var end = ring.DrawAt(surface.Canvas, 0, 0, running, "Reading 3 of 40 folders…");
        var nothing = ring.DrawAt(surface.Canvas, 0, after, failed, "never shown");

        Assert.StartsWith(BusyRing.Ring[0] + " Reading", surface.RowText(0), StringComparison.Ordinal);
        Assert.Equal(Columns, end); // cut at the canvas's edge
        Assert.Equal(after, nothing);
        Assert.True(ring.IsTurning); // following the running one
    }

    private sealed class Blank : Element
    {
        public override void Render(Canvas canvas)
        {
        }
    }
}
