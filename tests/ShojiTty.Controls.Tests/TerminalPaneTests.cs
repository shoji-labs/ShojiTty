using ShojiTty.Terminal;

namespace ShojiTty.Controls.Tests;

/// <summary>The terminal pane: a frame around a program, and the keys that leave it.</summary>
public class TerminalPaneTests
{
    private static (Screen Screen, TerminalPane Pane, TerminalPaneController Controller, List<InputEvent> Sent, List<PaneCommand> Commands) Create()
    {
        var screen = new Screen(10, 40, new UiThread());
        var pane = screen.Add(new TerminalPane { Bounds = new Rect(2, 0, 6, 40), Title = "vim README.md" });
        var controller = new TerminalPaneController(pane);
        var sent = new List<InputEvent>();
        var commands = new List<PaneCommand>();
        controller.ProgramInput += (_, e) => sent.Add(e.Input);
        controller.Command += (_, e) => commands.Add(e.Command);
        screen.Focus.Focus(pane);
        return (screen, pane, controller, sent, commands);
    }

    [Fact]
    public void The_frame_carries_the_title_and_focus_and_the_interior_is_left_to_the_program()
    {
        var (screen, pane, _, _, _) = Create();
        var surface = new Surface(10, 40);

        screen.Render(surface);

        Assert.Contains("vim README.md", surface.RowText(2), StringComparison.Ordinal);
        Assert.Contains("focused", surface.RowText(2), StringComparison.Ordinal);
        Assert.Equal(new Rect(3, 1, 4, 38), pane.ScreenInterior);
        Assert.StartsWith("│", surface.RowText(3), StringComparison.Ordinal);
        Assert.EndsWith("│", surface.RowText(3), StringComparison.Ordinal);
    }

    [Fact]
    public void Every_key_goes_to_the_program_even_Esc_and_arrows()
    {
        var (screen, _, _, sent, _) = Create();
        var navigated = false;
        screen.Navigate += (_, _) => navigated = true;

        screen.Dispatch(new KeyInput(KeyCode.Escape));
        screen.Dispatch(new KeyInput(KeyCode.Up));
        screen.Dispatch(new KeyInput(KeyCode.Character, 'q'));

        Assert.Equal([new KeyInput(KeyCode.Escape), new KeyInput(KeyCode.Up), new KeyInput(KeyCode.Character, 'q')], sent);
        Assert.False(navigated);
    }

    [Fact]
    public void The_prefix_then_a_key_is_a_pane_command_and_prefix_twice_sends_the_prefix()
    {
        var (screen, _, controller, sent, commands) = Create();

        screen.Dispatch(new KeyInput(KeyCode.F12));
        Assert.True(controller.IsPrefixPending);
        screen.Dispatch(new KeyInput(KeyCode.Escape));
        screen.Dispatch(new KeyInput(KeyCode.F12));
        screen.Dispatch(new KeyInput(KeyCode.Character, 'm'));
        screen.Dispatch(new KeyInput(KeyCode.F12));
        screen.Dispatch(new KeyInput(KeyCode.F12));

        Assert.Equal([PaneCommand.Leave, PaneCommand.Minimise, PaneCommand.SendPrefix], commands);
        Assert.Equal([new KeyInput(KeyCode.F12)], sent);
    }

    [Fact]
    public void Minimised_it_is_one_line_saying_how_to_restore()
    {
        var (screen, pane, _, _, _) = Create();
        pane.IsMinimised = true;
        pane.Bounds = new Rect(2, 0, 1, 40);
        var surface = new Surface(10, 40);

        screen.Render(surface);

        Assert.StartsWith("▸ vim README.md · running", surface.RowText(2), StringComparison.Ordinal);
        Assert.True(pane.Interior.IsEmpty);
    }

    [Fact]
    public void Its_menu_is_made_from_the_prefix_and_the_keymap_so_a_rebound_key_shows()
    {
        const char newKill = 'x';
        var (_, _, controller, _, _) = Create();
        string[] defaults = ["{F12} then:", "{Esc/Tab} Leave", "{m} Minimise", "{z} Maximise", "{f} Full screen", "{k} Kill", "{F12} Send F12"];
        Assert.Equal(defaults, controller.MenuLabels());

        controller.Keymap.Remove(new KeyInput(KeyCode.Character, 'k'));
        controller.Keymap[new KeyInput(KeyCode.Character, newKill)] = PaneCommand.Kill;

        Assert.Contains($"{{{newKill}}} Kill", controller.MenuLabels());
    }

    [Fact]
    public void Mouse_events_inside_the_interior_go_to_the_program()
    {
        var (screen, _, _, sent, _) = Create();

        screen.Dispatch(new MouseInput(MouseAction.Press, MouseButton.Left, Row: 4, Column: 5));
        screen.Dispatch(new MouseInput(MouseAction.Release, MouseButton.Left, Row: 4, Column: 5));

        Assert.Equal(2, sent.OfType<MouseInput>().Count());
    }
}
