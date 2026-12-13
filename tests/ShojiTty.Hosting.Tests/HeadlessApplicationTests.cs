using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace ShojiTty.Hosting.Tests;

/// <summary>One UI thread with no console, serving several terminals that come and go.</summary>
public class HeadlessApplicationTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(10);
    private static readonly TimeSpan Answer = TimeSpan.FromMilliseconds(20); // nothing answers the capability queries
    private static readonly ApplicationOptions Options = new() { Name = "server", CapabilityTimeout = Answer };
    private const int OneCell = 1;

    /// <summary>DECRST 1049: what a view sends when it gives its terminal's screen back.</summary>
    private const string MainScreen = "\u001b[?1049l";

    [Fact]
    public async Task Each_terminal_gets_its_own_screen_at_its_own_size()
    {
        var wide = new TerminalSize(100, 30);
        var narrow = new TerminalSize(50, 12);
        const string first = "first", second = "second";
        using var app = new HeadlessApplication();
        app.Attached += (s, view) =>
        {
            var said = view.Size == wide ? first : second;
            view.Screen.Add(new Label(said) { Bounds = new Rect(0, 0, OneCell, said.Length) });
        };
        var (wideOutput, narrowOutput) = (new RecordingOutput(), new RecordingOutput());

        var wideView = await app.AttachAsync(wideOutput, new TypedInput(), wide, Options);
        var narrowView = await app.AttachAsync(narrowOutput, new TypedInput(), narrow, Options);

        Assert.Equal((wide.Width, wide.Height), await app.Ui.InvokeAsync(() => (wideView.Frame.Width, wideView.Frame.Height)));
        Assert.Equal((narrow.Width, narrow.Height), await app.Ui.InvokeAsync(() => (narrowView.Frame.Width, narrowView.Frame.Height)));
        Assert.Contains(first, wideOutput.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(second, wideOutput.Text, StringComparison.Ordinal);
        Assert.Contains(second, narrowOutput.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_reaches_the_screen_of_the_terminal_it_was_typed_on()
    {
        const char typed = 'k';
        var size = new TerminalSize(80, 24);
        var received = new TaskCompletionSource<TerminalView>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var app = new HeadlessApplication();
        app.Attached += (s, view) =>
        {
            var target = view.Screen.Add(new Element { Bounds = new Rect(0, 0, OneCell, OneCell), IsFocusable = true });
            view.Screen.Focus.Focus(target);
            target.KeyPressed += (sender, e) => received.TrySetResult(view);
        };
        var (typing, idle) = (new TypedInput(), new TypedInput());
        var typedOn = await app.AttachAsync(new RecordingOutput(), typing, size, Options);
        await app.AttachAsync(new RecordingOutput(), idle, size, Options);

        typing.Type(typed.ToString());

        Assert.Same(typedOn, await received.Task.WaitAsync(Patience));
    }

    [Fact]
    public async Task A_terminal_that_goes_away_is_detached_and_the_others_stay()
    {
        var size = new TerminalSize(80, 24);
        var detached = new TaskCompletionSource<TerminalView>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var app = new HeadlessApplication();
        app.Detached += (s, view) => detached.TrySetResult(view);
        var (leaving, staying) = (new TypedInput(), new TypedInput());
        var leavingOutput = new RecordingOutput();
        var gone = await app.AttachAsync(leavingOutput, leaving, size, Options);
        var kept = await app.AttachAsync(new RecordingOutput(), staying, size, Options);

        leaving.End();

        Assert.Same(gone, await detached.Task.WaitAsync(Patience));
        Assert.Equal([kept], await app.Ui.InvokeAsync(() => app.Views.ToList()));
        Assert.EndsWith(MainScreen, leavingOutput.Text.TrimEnd(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_new_size_from_the_host_resizes_the_screen_and_the_frame()
    {
        var size = new TerminalSize(80, 24);
        var grown = new TerminalSize(120, 40);
        using var app = new HeadlessApplication();
        var view = await app.AttachAsync(new RecordingOutput(), new TypedInput(), size, Options);

        await app.Ui.InvokeAsync(() => view.Resize(grown));

        Assert.Equal(new Rect(0, 0, grown.Height, grown.Width), await app.Ui.InvokeAsync(() => view.Screen.Bounds));
        Assert.Equal((grown.Width, grown.Height), await app.Ui.InvokeAsync(() => (view.Frame.Width, view.Frame.Height)));
    }

    [Fact]
    public async Task Exit_gives_every_terminal_its_screen_back()
    {
        var size = new TerminalSize(80, 24);
        var outputs = new[] { new RecordingOutput(), new RecordingOutput() };
        var app = new HeadlessApplication();
        foreach (var output in outputs)
        {
            await app.AttachAsync(output, new TypedInput(), size, Options);
        }

        app.Exit();
        await app.Ended.WaitAsync(Patience);
        app.Dispose();

        Assert.All(outputs, output => Assert.Contains(MainScreen, output.Text, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Work_posted_from_another_thread_is_drawn_in_the_next_frame()
    {
        const string posted = "posted";
        var size = new TerminalSize(80, 24);
        using var app = new HeadlessApplication();
        var output = new RecordingOutput();
        var view = await app.AttachAsync(output, new TypedInput(), size, Options);

        await Task.Run(() => app.Ui.Post(() => view.Screen.Add(new Label(posted) { Bounds = new Rect(0, 0, OneCell, posted.Length) })));

        var deadline = DateTime.UtcNow + Patience;
        while (!output.Text.Contains(posted, StringComparison.Ordinal))
        {
            Assert.True(DateTime.UtcNow < deadline, "the posted element was never drawn");
            await Task.Delay(Poll);
        }
    }

    private sealed class Label(string text) : Element
    {
        public override void Render(Canvas canvas) => canvas.Write(0, 0, text, Theme.Value);
    }
}
