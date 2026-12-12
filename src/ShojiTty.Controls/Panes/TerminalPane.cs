using ShojiTty.Terminal;

namespace ShojiTty.Controls;

/// <summary>
/// A program running inside the UI (CLAUDE.md, "Terminal pane"): a frame
/// with the program's title, focus and progress on its border, and an
/// interior the program draws itself. The View only draws the frame and
/// reserves the interior (<see cref="Canvas.Reserve"/>), so the renderer
/// never writes there; the program's output reaches the terminal through
/// the host's <c>WriteTransaction.WritePane</c>.
/// </summary>
/// <remarks>Minimised, it is one line: a strip saying what runs and how to get it back.</remarks>
public sealed class TerminalPane : Element
{
    /// <summary>A pane; focusable, so the program gets the keys.</summary>
    public TerminalPane() => IsFocusable = true;

    /// <summary>What runs (the program's own title when it sets one).</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>The program's progress (OSC 9;4).</summary>
    public ProgressState Progress { get; set; }

    /// <summary>The percent of <see cref="Progress"/>.</summary>
    public int ProgressPercent { get; set; }

    /// <summary>One line: the program keeps running, its screen is hidden.</summary>
    public bool IsMinimised { get; set; }

    /// <summary>
    /// What surrounds the program: <see cref="PaneChrome.Frame"/> (the
    /// default), <see cref="PaneChrome.TitleBar"/> (a console's full-width
    /// interior), <see cref="PaneChrome.None"/> (inside a <see cref="Window"/>,
    /// or full screen), a <see cref="FrameChrome"/> with other glyphs or
    /// labels, or a chrome of the application's own.
    /// </summary>
    public PaneChrome Chrome { get; set; } = PaneChrome.Frame;

    /// <summary>The key that starts a pane command (shown on the frame).</summary>
    public string PrefixLabel { get; set; } = "F12";

    /// <summary>Frame and labels.</summary>
    public Style FrameStyle { get => _frameStyle ?? Theme.Frame; set => _frameStyle = value; }

    private Style? _frameStyle;

    /// <summary>The title.</summary>
    public Style TitleStyle { get => _titleStyle ?? Theme.PaneTitle; set => _titleStyle = value; }

    private Style? _titleStyle;

    /// <summary>The focus label and a running progress.</summary>
    public Style ActiveStyle { get => _activeStyle ?? Theme.On(Theme.Done, Theme.Frame); set => _activeStyle = value; }

    private Style? _activeStyle;

    /// <summary>A failed or failing progress.</summary>
    public Style ErrorStyle { get => _errorStyle ?? Theme.On(Theme.Error, Theme.Frame); set => _errorStyle = value; }

    private Style? _errorStyle;

    /// <summary>A progress with warnings.</summary>
    public Style WarningStyle { get => _warningStyle ?? Theme.On(Theme.Warning, Theme.Frame); set => _warningStyle = value; }

    private Style? _warningStyle;

    /// <summary>Where the program draws, relative to the pane: inside its chrome. Empty when minimised.</summary>
    public Rect Interior => IsMinimised ? default : Chrome.InteriorOf(new Size(Bounds.Width, Bounds.Height));

    /// <summary><see cref="Interior"/> in screen coordinates: the viewport to give the program.</summary>
    public Rect ScreenInterior
    {
        get
        {
            var screen = ScreenBounds;
            var interior = Interior;
            return new Rect(screen.Row + interior.Row, screen.Column + interior.Column, interior.Height, interior.Width);
        }
    }

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        if (canvas.Height == 0 || canvas.Width == 0)
        {
            return;
        }

        if (IsMinimised)
        {
            Chrome.RenderMinimised(canvas, this);
            return;
        }

        Chrome.Render(canvas, this);
        if (!Interior.IsEmpty)
        {
            canvas.Reserve(Interior); // the program draws there, never the renderer
        }
    }
}

/// <summary>What the pane's prefix key can be followed by.</summary>
public enum PaneCommand
{
    /// <summary>Focus leaves the pane; the program keeps running.</summary>
    Leave,

    /// <summary>Collapse to a one-line strip, or restore.</summary>
    Minimise,

    /// <summary>Take the whole UI area, or restore.</summary>
    Maximise,

    /// <summary>The whole terminal, without a frame, or restore.</summary>
    FullScreen,

    /// <summary>End the program.</summary>
    Kill,

    /// <summary>Send the prefix key itself to the program.</summary>
    SendPrefix,
}

/// <summary>A key or mouse event for the program in a pane (mouse in screen coordinates).</summary>
public sealed class PaneInputEventArgs(InputEvent input) : EventArgs
{
    /// <summary>The key or mouse event.</summary>
    public InputEvent Input { get; } = input;
}

/// <summary>A prefix command chosen in a pane.</summary>
public sealed class PaneCommandEventArgs(PaneCommand command) : EventArgs
{
    /// <summary>The command.</summary>
    public PaneCommand Command { get; } = command;
}

/// <summary>
/// The pane's Controller: while the pane has focus, every key and mouse
/// event goes to the program (<see cref="ProgramInput"/>), except the
/// prefix key (default F12, which neither vim nor Claude Code binds), which
/// takes the next key as a pane command from <see cref="Keymap"/>.
/// </summary>
public sealed class TerminalPaneController
{
    private bool _prefixPending;

    /// <summary>Controls <paramref name="pane"/>.</summary>
    public TerminalPaneController(TerminalPane pane)
    {
        Pane = pane ?? throw new ArgumentNullException(nameof(pane));
        pane.KeyPressed += OnKey;
        pane.Mouse += OnMouse;
        pane.Wheel += OnWheel;
    }

    /// <summary>The pane.</summary>
    public TerminalPane Pane { get; }

    /// <summary>The key that starts a pane command.</summary>
    public KeyInput Prefix { get; set; } = new(KeyCode.F12);

    /// <summary>The key after the prefix → the command; data, so rebindable.</summary>
    public Dictionary<KeyInput, PaneCommand> Keymap { get; } = new()
    {
        [new KeyInput(KeyCode.Escape)] = PaneCommand.Leave,
        [new KeyInput(KeyCode.Tab)] = PaneCommand.Leave,
        [new KeyInput(KeyCode.Character, 'm')] = PaneCommand.Minimise,
        [new KeyInput(KeyCode.Character, 'z')] = PaneCommand.Maximise,
        [new KeyInput(KeyCode.Character, 'f')] = PaneCommand.FullScreen,
        [new KeyInput(KeyCode.Character, 'k')] = PaneCommand.Kill,
        [new KeyInput(KeyCode.F12)] = PaneCommand.SendPrefix,
    };

    /// <summary>Whether the prefix was pressed and the next key is a command.</summary>
    public bool IsPrefixPending => _prefixPending;

    /// <summary>
    /// The pane's commands as a command menu writes them, from <see cref="Prefix"/>
    /// and <see cref="Keymap"/> (so a rebound key shows as bound): the prefix,
    /// then each command with its keys (<c>{F12} then:</c>, <c>{Esc/Tab} Leave</c>, <c>{m} Minimise</c>).
    /// </summary>
    public IReadOnlyList<string> MenuLabels()
    {
        var labels = new List<string> { $"{{{KeyLabel(Prefix)}}} then:" };
        foreach (var command in Enum.GetValues<PaneCommand>())
        {
            var keys = Keymap.Where(binding => binding.Value == command).Select(binding => KeyLabel(binding.Key)).ToList();
            if (keys.Count > 0)
            {
                labels.Add($"{{{string.Join("/", keys)}}} {TextOf(command)}");
            }
        }

        return labels;
    }

    /// <summary>What a pane command is called on a menu.</summary>
    public string TextOf(PaneCommand command) => command switch
    {
        PaneCommand.Leave => "Leave",
        PaneCommand.Minimise => "Minimise",
        PaneCommand.Maximise => "Maximise",
        PaneCommand.FullScreen => "Full screen",
        PaneCommand.Kill => "Kill",
        PaneCommand.SendPrefix => "Send " + KeyLabel(Prefix),
        _ => command.ToString(),
    };

    // A key after the prefix is typed as it is (m, not M); any other as people write it.
    private static string KeyLabel(KeyInput key) =>
        key is { Key: KeyCode.Character, Modifiers: KeyModifiers.None } ? key.Character.ToString() : RoutedCommand.KeyText(key);

    /// <summary>A key or mouse event for the program.</summary>
    public event EventHandler<PaneInputEventArgs>? ProgramInput;

    /// <summary>A pane command. <see cref="PaneCommand.SendPrefix"/> has already sent the prefix key.</summary>
    public event EventHandler<PaneCommandEventArgs>? Command;

    /// <summary>The prefix was pressed, or the command after it chosen (to show a hint).</summary>
    public event EventHandler? PrefixChanged;

    private void OnKey(object? sender, KeyEventArgs e)
    {
        e.Handled = true; // everything is the program's or ours: nothing becomes navigation
        if (_prefixPending)
        {
            _prefixPending = false;
            PrefixChanged?.Invoke(this, EventArgs.Empty);
            if (Keymap.TryGetValue(e.Key, out var command))
            {
                if (command == PaneCommand.SendPrefix)
                {
                    ProgramInput?.Invoke(this, new PaneInputEventArgs(Prefix));
                }

                Command?.Invoke(this, new PaneCommandEventArgs(command));
            }

            return;
        }

        if (e.Key == Prefix)
        {
            _prefixPending = true;
            PrefixChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (Pane.IsMinimised)
        {
            return;
        }

        ProgramInput?.Invoke(this, new PaneInputEventArgs(e.Key));
    }

    private void OnMouse(object? sender, MouseEventArgs e)
    {
        if (!Pane.IsMinimised && Pane.ScreenInterior.Contains(e.Row, e.Column))
        {
            ProgramInput?.Invoke(this, new PaneInputEventArgs(e.Input));
            e.Handled = true;
        }
    }

    private void OnWheel(object? sender, WheelEventArgs e)
    {
        if (!Pane.IsMinimised && Pane.ScreenInterior.Contains(e.Row, e.Column))
        {
            var action = e.Delta > 0 ? MouseAction.WheelUp : MouseAction.WheelDown;
            for (var i = 0; i < Math.Abs(e.Delta); i++)
            {
                ProgramInput?.Invoke(this, new PaneInputEventArgs(new MouseInput(action, MouseButton.None, e.Row, e.Column, e.Modifiers)));
            }

            e.Handled = true;
        }
    }
}
