using System.Text;
using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace ShojiTty.Hosting.Tests;

/// <summary>The application host: frames, input, the window's size, the end of the terminal.</summary>
public class ApplicationTests
{
    private static readonly TerminalSize WindowSize = new(80, 24);
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(10);
    private const int OneCell = 1;

    [Fact]
    public async Task Run_draws_the_screens_elements_until_exit()
    {
        const string greeting = "hello";
        await using var host = await TestHost.StartAsync(app => app.Screen.Add(new Label(greeting) { Bounds = new Rect(0, 0, OneCell, greeting.Length) }));

        await host.UntilAsync(app => app.Frame.RowText(0).StartsWith(greeting, StringComparison.Ordinal));

        Assert.Contains(greeting, host.Output.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_typed_reaches_the_focused_element_on_the_ui_thread()
    {
        const char typed = 'a';
        var received = new TaskCompletionSource<(KeyInput Key, bool OnUiThread)>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await TestHost.StartAsync(app =>
        {
            var target = app.Screen.Add(new Element { Bounds = new Rect(0, 0, OneCell, OneCell), IsFocusable = true });
            app.Screen.Focus.Focus(target);
            target.KeyPressed += (s, e) => received.TrySetResult((e.Key, app.Ui.CheckAccess()));
        });

        host.Input.Type(typed.ToString());
        var (key, onUiThread) = await received.Task.WaitAsync(Patience);

        Assert.Equal(new KeyInput(KeyCode.Character, typed), key);
        Assert.True(onUiThread);
    }

    [Fact]
    public async Task An_input_handler_sees_each_event_first()
    {
        const char typed = 'q';
        var handled = new TaskCompletionSource<InputEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await TestHost.StartAsync(app => app.InputHandler = input =>
        {
            handled.TrySetResult(input);
            return Task.CompletedTask;
        });

        host.Input.Type(typed.ToString());

        Assert.Equal(new KeyInput(KeyCode.Character, typed), await handled.Task.WaitAsync(Patience));
    }

    [Fact]
    public async Task The_application_ends_when_the_terminal_goes_away()
    {
        await using var host = await TestHost.StartAsync(_ => { });

        host.Input.End();

        await host.Ended.WaitAsync(Patience);
    }

    [Fact]
    public async Task A_new_window_size_resizes_the_screen_and_the_frame()
    {
        var grown = new TerminalSize(100, 30);
        var resized = new TaskCompletionSource<TerminalSize>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await TestHost.StartAsync(app => app.Resized += (s, size) => resized.TrySetResult(size));

        host.Size = grown;

        Assert.Equal(grown, await resized.Task.WaitAsync(Patience));
        await host.UntilAsync(app => app.Frame.Width == grown.Width && app.Frame.Height == grown.Height);
        Assert.Equal(new Rect(0, 0, grown.Height, grown.Width), await host.App.Ui.InvokeAsync(() => host.App.Screen.Bounds));
    }

    [Fact]
    public async Task Too_small_a_window_says_how_big_it_must_be()
    {
        var small = new TerminalSize(30, 5);
        var minimum = new TerminalSize(40, 10);
        const string name = "Tasks";
        var rendering = 0;
        await using var host = await TestHost.StartAsync(app => app.Rendering += (s, e) => rendering++, small, new ApplicationOptions { Name = name, MinimumSize = minimum });

        await host.UntilAsync(app => app.Frame.RowText(0).StartsWith($"{name} needs {minimum.Width}x{minimum.Height}", StringComparison.Ordinal));

        const int none = 0;
        Assert.Equal(none, await host.App.Ui.InvokeAsync(() => rendering)); // nothing is laid out
    }

    [Fact]
    public async Task The_cursor_shows_and_hides_on_the_ui_thread()
    {
        await using var host = await TestHost.StartAsync(_ => { });

        var shown = await host.App.Ui.InvokeAsync(() =>
        {
            host.App.CursorVisible = true;
            var visible = host.App.CursorVisible;
            host.App.CursorVisible = false;
            return visible && !host.App.CursorVisible;
        });

        Assert.True(shown);
    }

    [Fact]
    public void Given_streams_need_no_console()
    {
        var options = new ApplicationOptions { Output = new RecordingOutput(), Input = new TypedInput() };

        Assert.Null(Application.MissingConsole(options));
    }

    [Fact]
    public async Task A_console_program_runs_in_a_pane_and_its_output_lands_there()
    {
        const string said = "hosted-program";
        const int success = 0;
        var (program, arguments) = OperatingSystem.IsWindows()
            ? ("cmd.exe", new[] { "/c", $"echo {said}" })
            : ("/bin/sh", new[] { "-c", $"echo {said}" });
        await using var host = await TestHost.StartAsync(_ => { });
        var session = await host.App.Ui.InvokeAsync(() =>
        {
            var pane = host.App.Screen.Add(new TerminalPane { Bounds = new Rect(0, 0, WindowSize.Height, WindowSize.Width), Chrome = PaneChrome.TitleBar });
            return new PaneSession(host.App, new TerminalPaneController(pane));
        });

        var exit = await Task.Run(() => session.Run(program, arguments, workingDirectory: null)); // a command's own thread: the UI draws meanwhile

        Assert.Equal(success, exit);
        Assert.Contains(said, await host.App.Ui.InvokeAsync(() => session.RecentText()), StringComparison.Ordinal);
        Assert.Contains(said, host.Output.Text, StringComparison.Ordinal); // drawn on the terminal, inside the pane
        await host.App.Ui.InvokeAsync(session.Dispose);
    }

    private sealed class Label(string text) : Element
    {
        public override void Render(Canvas canvas) => canvas.Write(0, 0, text, Theme.Value);
    }

    // An application on its own thread (the UI thread is the one that made
    // it), on a recorded output and typed input, its window's size settable.
    private sealed class TestHost : IAsyncDisposable
    {
        private static readonly TimeSpan Answer = TimeSpan.FromMilliseconds(20); // nothing answers the capability queries
        private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile object _size;

        private TestHost(TerminalSize size) => _size = size;

        public RecordingOutput Output { get; } = new();

        public TypedInput Input { get; } = new();

        public Application App { get; private set; } = null!;

        public Task Ended => _ended.Task;

        public TerminalSize Size
        {
            get => (TerminalSize)_size;
            set => _size = value;
        }

        public static async Task<TestHost> StartAsync(Action<Application> setup, TerminalSize? size = null, ApplicationOptions? options = null)
        {
            var host = new TestHost(size ?? WindowSize);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                using var app = new Application((options ?? new ApplicationOptions()) with
                {
                    Output = host.Output,
                    Input = host.Input,
                    WindowSize = () => host.Size,
                    CapabilityTimeout = Answer,
                    SizePollInterval = Poll,
                });
                host.App = app;
                setup(app);
                app.Ui.Post(started.SetResult);
                app.Run();
                host._ended.SetResult();
            }) { IsBackground = true, Name = "Application test UI" };
            thread.Start();
            await started.Task.WaitAsync(Patience);
            return host;
        }

        // Waits for a frame in which the condition holds (read on the UI thread).
        public async Task UntilAsync(Func<Application, bool> condition)
        {
            var deadline = DateTime.UtcNow + Patience;
            while (!await App.Ui.InvokeAsync(() => condition(App)))
            {
                Assert.True(DateTime.UtcNow < deadline, "the condition never held");
                await Task.Delay(Poll);
            }
        }

        public async ValueTask DisposeAsync()
        {
            App.Exit();
            await Ended.WaitAsync(Patience);
        }
    }

    private sealed class RecordingOutput : ITerminalOutput
    {
        private readonly StringBuilder _written = new();

        public string Text
        {
            get
            {
                lock (_written)
                {
                    return _written.ToString();
                }
            }
        }

        public void Write(ReadOnlySpan<byte> frame)
        {
            lock (_written)
            {
                _written.Append(Encoding.UTF8.GetString(frame));
            }
        }
    }

    private sealed class TypedInput : ITerminalInput
    {
        private ITerminalInputSink? _sink;

        public void Start(ITerminalInputSink sink) => _sink = sink;

        public void Type(string text) => _sink!.OnInput(text);

        public void End() => _sink!.OnEnded();

        public void Pause()
        {
        }

        public void Unpause()
        {
        }

        public void Dispose()
        {
        }
    }
}
