namespace ShojiTty.Pty;

/// <summary>
/// <see cref="Console.Out"/> and <see cref="Console.Error"/> on the console
/// the process is on now: made on its standard handles and installed when
/// created, closed when disposed.
/// </summary>
/// <remarks>
/// .NET's Console keeps the writers it made on the standard handles of the
/// console the process was on when they were first used. A process that
/// leaves that console (<c>FreeConsole</c>) kills those handles, and the next
/// write fails with "The handle is invalid" (measured: pwsh, which writes
/// through Console.Out when it draws progress). Whoever moves the process to
/// another console owns one of these for it, and disposes the one of the
/// console just left once the new one is in place.
/// <para>
/// Disposing does not put back the writers that were there before: they
/// belong to a console the process has left, and no longer work.
/// </para>
/// </remarks>
internal sealed class ConsoleWriters : IDisposable
{
    private readonly StreamWriter _out = Open(Console.OpenStandardOutput());
    private readonly StreamWriter _error = Open(Console.OpenStandardError());

    /// <summary>Opens writers on the standard handles as they are now and gives them to Console.</summary>
    public ConsoleWriters()
    {
        Console.SetOut(_out);
        Console.SetError(_error);
    }

    /// <summary>Closes the writers. Call once Console has others: it would write to closed ones.</summary>
    public void Dispose()
    {
        _out.Dispose();
        _error.Dispose();
    }

    // The way Console makes its own: the console's encoding, every write sent at once.
    private static StreamWriter Open(Stream stream) => new(stream, Console.OutputEncoding) { AutoFlush = true };
}
