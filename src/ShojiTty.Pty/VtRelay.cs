using System.Text;

namespace ShojiTty.Pty;

/// <summary>The escape sequences a <see cref="ConsoleRelay"/> writes to the terminal, or looks for in what it relays.</summary>
internal static class VtRelay
{
    /// <summary>DECSET 1049: save the cursor and switch to a cleared alternate screen.</summary>
    public static ReadOnlySpan<byte> EnterAlternateScreen => "\u001b[?1049h"u8;

    /// <summary>DECRST 1049: back to the main screen, its cursor restored.</summary>
    public static ReadOnlySpan<byte> LeaveAlternateScreen => "\u001b[?1049l"u8;

    /// <summary>Mouse reports off (1000, 1002, 1003, SGR 1006), the cursor shown, colours reset, and a new line.</summary>
    public static ReadOnlySpan<byte> GiveBackModes => "\u001b[?1000l\u001b[?1002l\u001b[?1003l\u001b[?1006l\u001b[?25h\u001b[0m\r\n"u8;

    // xterm's request for the clipboard's text, ended by BEL or by ST.
    private static ReadOnlySpan<byte> ClipboardRequestBel => "\u001b]52;c;?\u0007"u8;

    private static ReadOnlySpan<byte> ClipboardRequestSt => "\u001b]52;c;?\u001b\\"u8;

    /// <summary><paramref name="relayed"/> without the request for the clipboard's text in it, or null when it has none.</summary>
    public static byte[]? WithoutClipboardRequest(ReadOnlySpan<byte> relayed)
    {
        foreach (var request in new[] { ClipboardRequestBel.ToArray(), ClipboardRequestSt.ToArray() })
        {
            var at = relayed.IndexOf(request);
            if (at >= 0)
            {
                return [.. relayed[..at], .. relayed[(at + request.Length)..]];
            }
        }

        return null;
    }

    /// <summary>What a terminal answers the request with: OSC 52 carrying <paramref name="text"/> in base64.</summary>
    public static byte[] ClipboardAnswer(string text) =>
        Encoding.ASCII.GetBytes($"\u001b]52;c;{Convert.ToBase64String(Encoding.UTF8.GetBytes(text))}\u0007");
}
