using System.Text;
using ShojiTty.Terminal;

namespace ShojiTty.Controls;

/// <summary>Where a <see cref="RoutedCommand"/> shows in a command menu.</summary>
public enum CommandPlacement
{
    /// <summary>Only in F1's list (a Ctrl or Alt variant: a terminal cannot show it while the key is held).</summary>
    HelpOnly,

    /// <summary>On the menu's letter lines, alphabetically, its access key marked (<c>&amp;Rename</c>).</summary>
    Letters,

    /// <summary>On the menu's key line (<c>{F1} Help</c>).</summary>
    Keys,
}

/// <summary>
/// A command, as WPF's <c>RoutedCommand</c>: a name and the keys that run
/// it, with nothing of what it does. What it does is a
/// <see cref="CommandBinding"/> on an element; a key no element handled
/// travels from the focused element to the root, and the first binding of a
/// command that takes the key, and can run, runs (<see cref="Screen"/>).
/// The command menu and F1's list are made from the bindings within reach
/// of the focus, so they show the commands that work there and only those.
/// </summary>
/// <remarks>
/// The label carries the command's access key (user, 2026-10-28: "key
/// binding are automatic using &amp;Rename"): <c>&amp;Rename</c> runs on
/// <c>r</c> and <c>R</c>, <c>cli&amp;Pboard</c> on <c>p</c> and <c>P</c>.
/// More keys are given when it is made (<c>Ctrl+R</c>, <c>Del</c>, <c>F3</c>).
/// A label written <c>{F1} Help</c> names its key for the menu's key line;
/// its keys are the ones given.
/// </remarks>
public sealed class RoutedCommand
{
    private readonly KeyInput[] _more;

    /// <summary>
    /// A command labelled <paramref name="label"/> (<c>&amp;Rename</c>, or
    /// <c>{F1} Help</c>), described for F1 by <paramref name="description"/>,
    /// run by its access key and by <paramref name="keys"/>.
    /// </summary>
    public RoutedCommand(string label, string? description = null, params KeyInput[] keys)
    {
        ArgumentNullException.ThrowIfNull(label);
        Label = label;
        _more = keys ?? [];
        var mark = label.IndexOf('&', StringComparison.Ordinal);
        AccessKey = mark >= 0 && mark + 1 < label.Length ? label[mark + 1] : null;
        Text = string.Concat(LabelRuns(label).Select(run => run.Text)).Trim();
        Description = description ?? Text;
        Placement = AccessKey is not null ? CommandPlacement.Letters
            : label.StartsWith('{') ? CommandPlacement.Keys
            : CommandPlacement.HelpOnly;
    }

    /// <summary>The label as a command menu writes it (<c>&amp;Rename</c>, <c>{F1} Help</c>).</summary>
    public string Label { get; }

    /// <summary>The label without its marks (<c>Rename</c>, <c>F1 Help</c>).</summary>
    public string Text { get; }

    /// <summary>What F1 says it does.</summary>
    public string Description { get; }

    /// <summary>The letter marked in the label, or null.</summary>
    public char? AccessKey { get; }

    /// <summary>
    /// The access key runs it in either case (<c>r</c> and <c>R</c>); false:
    /// only as the label writes it lower-cased, so the upper case can be
    /// another command (eXecute's <c>x</c>, and <c>X</c> another console).
    /// </summary>
    public bool EitherCase { get; init; } = true;

    /// <summary>Where it shows in the command menu (from its label, unless set).</summary>
    public CommandPlacement Placement { get; init; }

    /// <summary>Last on the letter lines, whatever its letter (ZTW's Quit).</summary>
    public bool Last { get; init; }

    /// <summary>Every key that runs it: the access key, then the ones given.</summary>
    public IReadOnlyList<KeyInput> Keys
    {
        get
        {
            var keys = new List<KeyInput>();
            if (AccessKey is { } letter)
            {
                keys.Add(new KeyInput(KeyCode.Character, char.ToLowerInvariant(letter)));
                if (EitherCase && char.IsLetter(letter))
                {
                    keys.Add(new KeyInput(KeyCode.Character, char.ToUpperInvariant(letter)));
                }
            }

            keys.AddRange(_more);
            return keys;
        }
    }

    /// <summary>Whether <paramref name="key"/> runs it.</summary>
    public bool Takes(KeyInput key) => Keys.Contains(key);

    /// <summary>Its keys as F1 lists them (<c>R</c>, <c>D / Del</c>, <c>Ctrl+C</c>).</summary>
    public string KeysText => string.Join(" / ", Keys
        .Select(key => key.Key == KeyCode.Character && !EitherCase && key.Modifiers == KeyModifiers.None ? key.Character.ToString() : KeyText(key))
        .Distinct(StringComparer.Ordinal)); // e&Xecute is x: X is another command

    /// <summary>A key as people write it: <c>Ctrl+C</c>, <c>F3</c>, <c>Del</c>, <c>R</c>.</summary>
    public static string KeyText(KeyInput key)
    {
        var name = key.Key switch
        {
            KeyCode.Character when key.Character == ' ' => "Space",
            KeyCode.Character => char.ToUpperInvariant(key.Character).ToString(),
            KeyCode.Delete => "Del",
            KeyCode.Insert => "Ins",
            KeyCode.Escape => "Esc",
            KeyCode.Enter => "Enter",
            _ => key.Key.ToString(),
        };
        var modifiers = (key.Modifiers.HasFlag(KeyModifiers.Control) ? "Ctrl+" : string.Empty)
            + (key.Modifiers.HasFlag(KeyModifiers.Alt) ? "Alt+" : string.Empty)
            + (key.Modifiers.HasFlag(KeyModifiers.Shift) ? "Shift+" : string.Empty);
        return modifiers + name;
    }

    /// <summary>
    /// A label split into runs, each marked key or not: <c>&amp;</c> marks the
    /// next character (<c>&amp;Copy</c>), braces a longer key (<c>{F1} Help</c>).
    /// </summary>
    public static IReadOnlyList<(string Text, bool IsKey)> LabelRuns(string label)
    {
        ArgumentNullException.ThrowIfNull(label);
        var runs = new List<(string, bool)>();
        var plain = new StringBuilder();
        void Flush()
        {
            if (plain.Length > 0)
            {
                runs.Add((plain.ToString(), false));
                plain.Clear();
            }
        }

        for (var i = 0; i < label.Length; i++)
        {
            var c = label[i];
            if (c == '&' && i + 1 < label.Length)
            {
                Flush();
                runs.Add((label[i + 1].ToString(), true));
                i++;
            }
            else if (c == '{' && label.IndexOf('}', i + 1) is var close and > 0)
            {
                Flush();
                runs.Add((label[(i + 1)..close], true));
                i = close;
            }
            else
            {
                plain.Append(c);
            }
        }

        Flush();
        return runs;
    }

    /// <inheritdoc/>
    public override string ToString() => Text;
}

/// <summary>
/// What a <see cref="RoutedCommand"/> does on an element (WPF's
/// <c>CommandBinding</c>): the action, and whether it can run now (an item
/// under the cursor, something tagged...). One command can be bound on
/// several elements with different actions (Rename in the tree renames the
/// container, in the item list the item); the nearest to the focus wins.
/// </summary>
/// <param name="command">The command.</param>
/// <param name="execute">What it does (on the UI thread).</param>
/// <param name="canExecute">Whether it can run now; null: always.</param>
public sealed class CommandBinding(RoutedCommand command, Action execute, Func<bool>? canExecute = null)
{
    /// <summary>The command.</summary>
    public RoutedCommand Command { get; } = command ?? throw new ArgumentNullException(nameof(command));

    /// <summary>Runs it.</summary>
    public void Execute() => execute();

    /// <summary>Whether it can run now.</summary>
    public bool CanExecute() => canExecute?.Invoke() ?? true;
}
