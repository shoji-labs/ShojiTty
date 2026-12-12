using ShojiTty.Terminal;

namespace ShojiTty.Controls.Tests;

/// <summary>Commands: keys from the label's access key, routing to the nearest binding.</summary>
public class RoutedCommandTests
{
    private const string RenameLabel = "&Rename";
    private const string HelpLabel = "{F1} Help";
    private const string QuitLabel = "&Quit";
    private const string CopyLabel = "&Copy";
    private const char RenameLower = 'r';
    private const char RenameUpper = 'R';

    private static KeyInput Letter(char letter) => new(KeyCode.Character, letter);

    private static Screen NewScreen() => new(24, 80, new UiThread());

    [Fact]
    public void The_access_key_runs_it_in_either_case_and_more_keys_can_be_given()
    {
        var ctrlR = new KeyInput(KeyCode.Character, RenameLower, KeyModifiers.Control);
        var rename = new RoutedCommand(RenameLabel, null, ctrlR);

        Assert.Equal(RenameUpper, rename.AccessKey);
        Assert.True(rename.Takes(Letter(RenameLower)));
        Assert.True(rename.Takes(Letter(RenameUpper)));
        Assert.True(rename.Takes(ctrlR));
        Assert.Equal(CommandPlacement.Letters, rename.Placement);
        const string keysText = "R / Ctrl+R";
        Assert.Equal(keysText, rename.KeysText);
    }

    [Fact]
    public void A_command_that_is_not_either_case_takes_only_the_lower_case()
    {
        const char lower = 'x';
        const char upper = 'X';
        var execute = new RoutedCommand("e&Xecute") { EitherCase = false };

        Assert.True(execute.Takes(Letter(lower)));
        Assert.False(execute.Takes(Letter(upper)));
    }

    [Fact]
    public void A_braced_label_goes_on_the_key_line_with_the_keys_given()
    {
        var help = new RoutedCommand(HelpLabel, null, new KeyInput(KeyCode.F1));

        Assert.Equal(CommandPlacement.Keys, help.Placement);
        Assert.Null(help.AccessKey);
        Assert.True(help.Takes(new KeyInput(KeyCode.F1)));
    }

    [Fact]
    public void An_unhandled_key_runs_the_binding_nearest_the_focus()
    {
        var screen = NewScreen();
        var window = screen.Add(new Element { Bounds = new Rect(0, 0, 10, 10) });
        var list = window.Add(new Element { Bounds = new Rect(0, 0, 5, 5), IsFocusable = true });
        screen.Focus.Focus(list);
        var rename = new RoutedCommand(RenameLabel);
        var ran = string.Empty;
        const string near = "list";
        const string far = "screen";
        screen.CommandBindings.Add(new CommandBinding(rename, () => ran = far));
        list.CommandBindings.Add(new CommandBinding(rename, () => ran = near));

        Assert.True(screen.Dispatch(Letter(RenameLower)));
        Assert.Equal(near, ran);
    }

    [Fact]
    public void A_binding_that_cannot_run_lets_a_farther_one_run_and_a_handled_key_runs_none()
    {
        var screen = NewScreen();
        var list = screen.Add(new Element { Bounds = new Rect(0, 0, 5, 5), IsFocusable = true });
        screen.Focus.Focus(list);
        var rename = new RoutedCommand(RenameLabel);
        var runs = 0;
        list.CommandBindings.Add(new CommandBinding(rename, () => throw new InvalidOperationException(), () => false));
        screen.CommandBindings.Add(new CommandBinding(rename, () => runs++));

        Assert.True(screen.Dispatch(Letter(RenameLower)));
        Assert.Equal(1, runs);

        list.KeyPressed += (_, e) => e.Handled = true;
        screen.Dispatch(Letter(RenameLower));
        Assert.Equal(1, runs);
    }

    [Fact]
    public void Reachable_commands_are_nearest_first_one_each_and_only_those_that_can_run()
    {
        var screen = NewScreen();
        var list = screen.Add(new Element { Bounds = new Rect(0, 0, 5, 5) });
        var rename = new RoutedCommand(RenameLabel);
        var copy = new RoutedCommand(CopyLabel);
        var quit = new RoutedCommand(QuitLabel);
        var nearRename = new CommandBinding(rename, () => { });
        list.CommandBindings.Add(nearRename);
        list.CommandBindings.Add(new CommandBinding(copy, () => { }, () => false));
        screen.CommandBindings.Add(new CommandBinding(rename, () => { }));
        screen.CommandBindings.Add(new CommandBinding(quit, () => { }));

        var reachable = list.ReachableCommands();

        Assert.Equal([rename, quit], reachable.Select(b => b.Command));
        Assert.Same(nearRename, reachable[0]);
    }

    [Fact]
    public void A_label_is_split_into_its_keys_and_words()
    {
        const string label = "cli&Pboard {F1} Help";
        (string, bool)[] runs = [("cli", false), ("P", true), ("board ", false), ("F1", true), (" Help", false)];

        Assert.Equal(runs, RoutedCommand.LabelRuns(label));
    }

    [Fact]
    public void A_lower_case_only_access_key_is_listed_as_typed()
    {
        const string executeKeys = "x";
        var execute = new RoutedCommand("e&Xecute") { EitherCase = false };

        Assert.Equal(executeKeys, execute.KeysText);
    }
}
