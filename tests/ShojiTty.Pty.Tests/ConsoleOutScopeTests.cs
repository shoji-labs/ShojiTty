using System.Text;

namespace ShojiTty.Pty.Tests;

/// <summary>
/// Console.Out and Console.Error belong to the whole process: these tests
/// change them, so they run one at a time and apart from the others.
/// </summary>
[Collection(nameof(ConsoleOutScopeTests))]
[CollectionDefinition(nameof(ConsoleOutScopeTests), DisableParallelization = true)]
public class ConsoleOutScopeTests
{
    private const string ToOut = "to out";
    private const string ToError = "to error";
    private const string AfterInner = "after the inner scope";

    [Fact]
    public void Console_writes_to_the_writers_it_is_given_and_they_stay_open()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        WriteInScope(output, error);

        Assert.Equal(ToOut, output.ToString());
        Assert.Equal(ToError, error.ToString());
        output.Write(ToOut); // not closed: a closed StringWriter throws here
    }

    [Fact]
    public void Console_writes_to_the_streams_it_is_given_and_they_stay_open()
    {
        using var output = new MemoryStream();
        using var error = new MemoryStream();

        WriteInScope(output, error);

        Assert.Equal(ToOut, Encoding.UTF8.GetString(output.ToArray()));
        Assert.Equal(ToError, Encoding.UTF8.GetString(error.ToArray()));
        Assert.True(output.CanWrite);
        Assert.True(error.CanWrite);
    }

    [Fact]
    public void Disposing_puts_back_the_writers_Console_had()
    {
        var outBefore = Console.Out;
        var errorBefore = Console.Error;

        ReplaceWithTheDefault(outBefore, errorBefore);

        Assert.Same(outBefore, Console.Out);
        Assert.Same(errorBefore, Console.Error);
    }

    [Fact]
    public void A_scope_inside_another_puts_back_the_outer_one()
    {
        using var outer = new StringWriter();
        using var inner = new StringWriter();
        using var scope = new ConsoleOutScope(outer, outer);

        WriteInScope(inner, inner);
        Console.Out.Write(AfterInner);

        Assert.Equal(ToOut + ToError, inner.ToString());
        Assert.Equal(AfterInner, outer.ToString());
    }

    private static void WriteInScope(TextWriter output, TextWriter error)
    {
        using var scope = new ConsoleOutScope(output, error);
        Console.Out.Write(ToOut);
        Console.Error.Write(ToError);
    }

    private static void WriteInScope(Stream output, Stream error)
    {
        using var scope = new ConsoleOutScope(output, error);
        Console.Out.Write(ToOut);
        Console.Error.Write(ToError);
    }

    private static void ReplaceWithTheDefault(TextWriter outBefore, TextWriter errorBefore)
    {
        using var scope = new ConsoleOutScope();
        Assert.NotSame(outBefore, Console.Out);
        Assert.NotSame(errorBefore, Console.Error);
    }
}
