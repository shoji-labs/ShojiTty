namespace ShojiTty.Pty;

/// <summary>
/// A scope in which <see cref="Console.Out"/> and <see cref="Console.Error"/>
/// write to the console the process is on now. Disposing puts back the writers
/// that were there before. Always in a <c>using</c>:
/// <code>
/// using (new ConsoleWriters())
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
/// Console after such a move does it inside this scope.
/// </remarks>
public sealed class ConsoleWriters : IDisposable
{
    private readonly TextWriter _previousOut = Console.Out;
    private readonly TextWriter _previousError = Console.Error;
    private readonly StreamWriter _out = Open(Console.OpenStandardOutput());
    private readonly StreamWriter _error = Open(Console.OpenStandardError());

    /// <summary>Opens writers on the standard handles as they are now and gives them to Console.</summary>
    public ConsoleWriters()
    {
        Console.SetOut(_out);
        Console.SetError(_error);
    }

    /// <summary>Gives Console the writers it had before, and closes this scope's.</summary>
    public void Dispose()
    {
        Console.SetOut(_previousOut);
        Console.SetError(_previousError);
        _out.Dispose();
        _error.Dispose();
    }

    // The way Console makes its own: the console's encoding, every write sent at once.
    private static StreamWriter Open(Stream stream) => new(stream, Console.OutputEncoding) { AutoFlush = true };
}
