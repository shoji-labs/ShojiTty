namespace ShojiTty.Terminal;

/// <summary>Which mouse events the terminal reports. Reports are always SGR-encoded (mode 1006).</summary>
public enum MouseTracking
{
    /// <summary>Button presses and releases, including the wheel (mode 1000).</summary>
    Buttons,

    /// <summary>Buttons plus motion while a button is held (mode 1002).</summary>
    Drag,

    /// <summary>Buttons plus all motion (mode 1003).</summary>
    AllMotion,
}

/// <summary>States of the OSC 9;4 progress indicator.</summary>
public enum ProgressState
{
    /// <summary>No progress shown.</summary>
    Hidden = 0,

    /// <summary>Running normally (green in Windows Terminal).</summary>
    Normal = 1,

    /// <summary>Failed or failing (red).</summary>
    Error = 2,

    /// <summary>Running, total unknown.</summary>
    Indeterminate = 3,

    /// <summary>Finished with warnings or partially (yellow/orange).</summary>
    Warning = 4,
}
