using System.Text;

namespace ShojiTty.Pty.Tests;

/// <summary>
/// Console.Out and Console.Error belong to the whole process: these tests
/// change them, so they run one at a time and apart from the others.
/// </summary>
[Collection(nameof(ConsoleOutputScopeTests))]
[CollectionDefinition(nameof(ConsoleOutputScopeTests), DisableParallelization = true)]
public class ConsoleOutputScopeTests
{
    private const string ToOut = "to out";
    private const string ToError = "to error";

    [Fact]
    public void Console_writes_to_the_writers_it_is_given_and_they_stay_open()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        using (new ConsoleOutputScope(output, error))
        {
            Console.Out.Write(ToOut);
            Console.Error.Write(ToError);
        }

        Assert.Equal(ToOut, output.ToString());
        Assert.Equal(ToError, error.ToString());
        output.Write(ToOut); // not closed: a closed StringWriter throws here
    }

    [Fact]
    public void Console_writes_to_the_streams_it_is_given_and_they_stay_open()
    {
        using var output = new MemoryStream();
        using var error = new MemoryStream();

        using (new ConsoleOutputScope(output, error))
        {
            Console.Out.Write(ToOut);
            Console.Error.Write(ToError);
        }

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

        using (ConsoleOutputScope.OnStandardHandles())
        {
            Assert.NotSame(outBefore, Console.Out);
            Assert.NotSame(errorBefore, Console.Error);
        }

        Assert.Same(outBefore, Console.Out);
        Assert.Same(errorBefore, Console.Error);
    }

    [Fact]
    public void A_scope_inside_another_puts_back_the_outer_one()
    {
        using var outer = new StringWriter();
        using var inner = new StringWriter();

        using (new ConsoleOutputScope(outer, outer))
        {
            using (new ConsoleOutputScope(inner, inner))
            {
                Console.Out.Write(ToOut);
            }

            Console.Out.Write(ToError);
        }

        Assert.Equal(ToOut, inner.ToString());
        Assert.Equal(ToError, outer.ToString());
    }
}
