using System.Text;
using ShojiTty.Terminal;

namespace ShojiTty.Hosting.Tests;

/// <summary>A terminal's output, recorded as text.</summary>
internal sealed class RecordingOutput : ITerminalOutput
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

/// <summary>A terminal's input, typed by the test; <see cref="End"/> is the terminal going away.</summary>
internal sealed class TypedInput : ITerminalInput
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
