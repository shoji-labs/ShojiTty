using ShojiTty.Terminal;

namespace ShojiTty.Controls.Tests;

/// <summary>The UI thread owns the element tree; other threads post to it.</summary>
public class UiThreadTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public void The_creating_thread_has_access_and_others_do_not()
    {
        var ui = new UiThread();
        Assert.True(ui.CheckAccess());
        var other = OnOtherThread(ui.CheckAccess);
        Assert.False(other);
    }

    [Fact]
    public void Touching_the_tree_from_another_thread_throws()
    {
        var screen = new Screen(24, 80, new UiThread());
        var tree = screen.Add(new Element { Bounds = new Rect(0, 0, 5, 5), IsFocusable = true });

        Assert.Throws<InvalidOperationException>(() => OnOtherThread(() => screen.Add(new Element())));
        Assert.Throws<InvalidOperationException>(() => OnOtherThread(() => screen.Remove(tree)));
        Assert.Throws<InvalidOperationException>(() => OnOtherThread(() => tree.IsVisible = false));
        Assert.Throws<InvalidOperationException>(() => OnOtherThread(() => screen.Focus.Focus(tree)));
        Assert.Throws<InvalidOperationException>(() => OnOtherThread(() => screen.Dispatch(new KeyInput(KeyCode.Enter))));
        Assert.Throws<InvalidOperationException>(() => OnOtherThread(() => screen.Render(new Surface(1, 1))));
    }

    [Fact]
    public async Task RunUntil_keeps_the_ui_alive_while_ui_work_waits()
    {
        var ui = UiThread.Start();
        var program = new TaskCompletionSource<int>();

        // Work on the UI thread blocks until a "program" ends, as `ef` does;
        // meanwhile other posted work still runs on the UI thread.
        var blocked = ui.InvokeAsync(() =>
        {
            ui.RunUntil(program.Task);
            return program.Task.Result;
        });
        var other = await ui.InvokeAsync(ui.CheckAccess).WaitAsync(Timeout);
        program.SetResult(7);

        Assert.True(other);
        Assert.Equal(7, await blocked.WaitAsync(Timeout));
    }
    [Fact]
    public void Detached_elements_can_be_built_on_any_thread()
    {
        var built = OnOtherThread(() =>
        {
            var panel = new Element();
            panel.Add(new Element());
            return panel;
        });

        var screen = new Screen(24, 80, new UiThread());
        screen.Add(built);
        Assert.Single(built.Children);
    }

    [Fact]
    public async Task Posted_work_runs_on_the_ui_thread_and_idle_fires_once_per_batch()
    {
        var ui = UiThread.Start();
        var idles = 0;
        var ran = new List<bool>();
        await ui.InvokeAsync(() => ui.Idle += (_, _) => Interlocked.Increment(ref idles)).WaitAsync(Timeout);

        // Queue a batch atomically from the UI thread itself, so it drains in one pass.
        var idlesBefore = await ui.InvokeAsync(() =>
        {
            for (var i = 0; i < 5; i++)
            {
                ui.Post(() => ran.Add(ui.CheckAccess()));
            }

            return Volatile.Read(ref idles);
        }).WaitAsync(Timeout);

        await ui.InvokeAsync(() => { }).WaitAsync(Timeout);
        Assert.Equal([true, true, true, true, true], ran);
        // The batch (the InvokeAsync plus its five posts) was drained before one Idle.
        Assert.InRange(Volatile.Read(ref idles) - idlesBefore, 1, 2);
        ui.Exit();
    }

    [Fact]
    public async Task InvokeAsync_returns_results_and_exceptions()
    {
        var ui = UiThread.Start();
        Assert.Equal(42, await ui.InvokeAsync(() => 42).WaitAsync(Timeout));
        await Assert.ThrowsAsync<FormatException>(() => ui.InvokeAsync(() => throw new FormatException()).WaitAsync(Timeout));
        ui.Exit();
    }

    [Fact]
    public async Task Await_on_the_ui_thread_resumes_on_the_ui_thread()
    {
        var ui = UiThread.Start();
        var resumedOnUi = await ui.InvokeAsync(async () =>
        {
            await Task.Delay(10);   // completes on the thread pool
            return ui.CheckAccess(); // ...but the continuation came back here
        }).Unwrap().WaitAsync(Timeout);

        Assert.True(resumedOnUi);
        ui.Exit();
    }

    [Fact]
    public async Task Input_from_a_reader_thread_is_dispatched_on_the_ui_thread()
    {
        var ui = UiThread.Start();
        var screen = await ui.InvokeAsync(() => new Screen(24, 80, ui)).WaitAsync(Timeout);
        var handledOnUi = new TaskCompletionSource<bool>();
        await ui.InvokeAsync(() => screen.KeyPressed += (_, _) => handledOnUi.TrySetResult(ui.CheckAccess())).WaitAsync(Timeout);

        // The bridge: the input reader posts every event.
        await Task.Run(() => ui.Post(() => screen.Dispatch(new KeyInput(KeyCode.Down))));

        Assert.True(await handledOnUi.Task.WaitAsync(Timeout));
        ui.Exit();
    }

    [Fact]
    public void Exit_returns_from_run_and_restores_the_synchronization_context()
    {
        var ui = new UiThread();
        var before = SynchronizationContext.Current;
        SynchronizationContext? during = null;
        ui.Post(() => during = SynchronizationContext.Current);
        ui.Exit();
        ui.Run();

        Assert.NotNull(during);
        Assert.NotSame(before, during);
        Assert.Same(before, SynchronizationContext.Current);
    }

    [Fact]
    public void An_exception_in_posted_work_ends_run_and_surfaces()
    {
        var ui = new UiThread();
        ui.Post(() => throw new InvalidDataException("boom"));
        Assert.Throws<InvalidDataException>(() => ui.Run());
    }

    [Fact]
    public void Run_on_another_thread_throws()
    {
        var ui = new UiThread();
        Assert.Throws<InvalidOperationException>(() => OnOtherThread(() => ui.Run()));
    }

    /// <summary>Runs on a fresh thread (synchronously, so the test keeps its own thread as the UI thread).</summary>
    private static T OnOtherThread<T>(Func<T> func)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = func();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.Start();
        thread.Join();
        if (error is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
        }

        return result;
    }

    private static void OnOtherThread(Action action) => OnOtherThread(() =>
    {
        action();
        return true;
    });
}