using System.Reflection;
using ShojiTty.Terminal;

namespace ShojiTty.Hosting;

/// <summary>How an <see cref="Application"/> reaches its terminal, and what it asks of it.</summary>
public sealed record ApplicationOptions
{
    /// <summary>
    /// The application's name, as the screen says it when the window is too
    /// small; by default the program's own (its entry assembly, else its process).
    /// </summary>
    public string Name { get; init; } = Assembly.GetEntryAssembly()?.GetName().Name ?? (Environment.ProcessPath is { } path ? Path.GetFileNameWithoutExtension(path) : AppDomain.CurrentDomain.FriendlyName);

    /// <summary>Where frames go; null: the process's console.</summary>
    public ITerminalOutput? Output { get; init; }

    /// <summary>Where keys and mouse reports come from; null: the process's console.</summary>
    public ITerminalInput? Input { get; init; }

    /// <summary>
    /// The terminal's window size, polled (a resize over SSH arrives as a new
    /// size, there is no portable event); null: the process's console window.
    /// </summary>
    public Func<TerminalSize>? WindowSize { get; init; }

    /// <summary>How the mouse is reported: <see cref="MouseTracking.Drag"/> lets borders be dragged.</summary>
    public MouseTracking Mouse { get; init; } = MouseTracking.Buttons;

    /// <summary>Smaller than this, the screen says how big it must be instead of laying out its elements.</summary>
    public TerminalSize MinimumSize { get; init; } = new(40, 10);

    /// <summary>How long the terminal has to answer what it can do (<see cref="Application.Capabilities"/>).</summary>
    public TimeSpan CapabilityTimeout { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>How often the window's size is read.</summary>
    public TimeSpan SizePollInterval { get; init; } = TimeSpan.FromMilliseconds(120);
}
