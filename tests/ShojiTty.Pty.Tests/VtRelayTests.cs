using System.Text;

namespace ShojiTty.Pty.Tests;

/// <summary>What a console relay looks for in what it relays, and answers for the terminal.</summary>
public class VtRelayTests
{
    private const string ClipboardRequest = "\u001b]52;c;?\u0007";
    private const string ClipboardRequestEndedBySt = "\u001b]52;c;?\u001b\\";

    [Theory]
    [InlineData(ClipboardRequest)]
    [InlineData(ClipboardRequestEndedBySt)]
    public void A_request_for_the_clipboard_is_taken_out_of_what_the_terminal_is_shown(string request)
    {
        const string before = "drawn before", after = "drawn after";

        var rest = VtRelay.WithoutClipboardRequest(Encoding.ASCII.GetBytes(before + request + after));

        Assert.Equal(before + after, Encoding.ASCII.GetString(rest!));
    }

    [Fact]
    public void Output_without_a_request_is_left_alone()
    {
        Assert.Null(VtRelay.WithoutClipboardRequest("drawn"u8));
    }

    [Fact]
    public void The_answer_carries_the_text_in_base64_as_osc_52_does()
    {
        const string copied = "foo", copiedEncoded = "Zm9v";

        Assert.Equal($"\u001b]52;c;{copiedEncoded}\u0007", Encoding.ASCII.GetString(VtRelay.ClipboardAnswer(copied)));
    }
}
