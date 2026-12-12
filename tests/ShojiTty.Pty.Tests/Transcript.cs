using System.Text;

namespace ShojiTty.Pty.Tests;

/// <summary>
/// What a program has written so far: appended by the task reading its
/// console, looked at by the test, which waits for the program to get
/// somewhere before acting on it. A fixed delay is a guess a busy machine
/// proves wrong.
/// </summary>
internal sealed class Transcript
{
    private readonly StringBuilder _text = new();

    public void Append(string more)
    {
        lock (_text)
        {
            _text.Append(more);
        }
    }

    public override string ToString()
    {
        lock (_text)
        {
            return _text.ToString();
        }
    }
}
