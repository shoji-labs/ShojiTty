using System.Text;

namespace ShojiTty.Pty;

/// <summary>
/// A scope in which <see cref="Console.Out"/> and <see cref="Console.Error"/>
/// write somewhere else. Disposing puts back the writers that were there
/// before. Always in a <c>using</c>:
/// <code>
/// using (ConsoleOutputScope.OnStandardHandles())
/// {
///     Console.Out.WriteLine("reaches the console the process is on");
/// }
/// </code>
/// </summary>
/// <remarks>
/// .NET's Console keeps the writers it made on the standard handles of the
/// console the process was on when they were first used. A process that
/// leaves that console (<see cref="ConsoleTakeover"/>; <c>FreeConsole</c>)
/// kills those handles, and a write through them fails with "The handle is
/// invalid" from then on, back on the first console too (measured: pwsh,
/// which makes its writer when it draws progress). Code that writes through
/// Console after such a move does it inside
/// <see cref="OnStandardHandles"/>.
/// </remarks>
public sealed class ConsoleOutputScope : IDisposable
{
    private readonly TextWriter _previousOut = Console.Out;
    private readonly TextWriter _previousError = Console.Error;
    private readonly TextWriter[] _opened; // the writers this scope made, closed with it

    /// <summary>Console writes to these writers. They are the caller's: the scope does not close them.</summary>
    public ConsoleOutputScope(TextWriter output, TextWriter error)
        : this(output, error, [])
    {
    }

    /// <summary>
    /// Console writes to these streams, in the console's encoding, every write
    /// sent at once. They are the caller's: the scope does not close them.
    /// </summary>
    public ConsoleOutputScope(Stream output, Stream error)
        : this(Open(output, leaveOpen: true), Open(error, leaveOpen: true))
    {
    }

    private ConsoleOutputScope(StreamWriter output, StreamWriter error)
        : this(output, error, [output, error])
    {
    }

    private ConsoleOutputScope(TextWriter output, TextWriter error, TextWriter[] opened)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        _opened = opened;
        Console.SetOut(output);
        Console.SetError(error);
    }

    /// <summary>
    /// The default: Console writes to the process's standard output and error
    /// handles as they are now (the console the process is on, or where they
    /// are redirected to).
    /// </summary>
    public static ConsoleOutputScope OnStandardHandles() =>
        new(Open(Console.OpenStandardOutput(), leaveOpen: false), Open(Console.OpenStandardError(), leaveOpen: false));

    /// <summary>Gives Console the writers it had before, and closes those this scope made.</summary>
    public void Dispose()
    {
        Console.SetOut(_previousOut);
        Console.SetError(_previousError);
        foreach (var writer in _opened)
        {
            writer.Dispose();
        }
    }

    // The way Console makes its own: the console's encoding without a preamble, every write sent at once.
    private static StreamWriter Open(Stream stream, bool leaveOpen)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return new StreamWriter(stream, WithoutPreamble(Console.OutputEncoding), bufferSize: -1, leaveOpen) { AutoFlush = true };
    }

    private static Encoding WithoutPreamble(Encoding encoding) =>
        encoding.CodePage == Encoding.UTF8.CodePage ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false) : encoding;
}
