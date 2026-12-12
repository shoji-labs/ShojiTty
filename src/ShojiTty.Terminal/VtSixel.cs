using System.Text;

namespace ShojiTty.Terminal;

/// <summary>
/// Sixel encoding (part of the Vt layer: the escape character lives here).
/// A Sixel image is a DCS string: the palette (<c>#n;2;r;g;b</c>, in
/// percent), then bands six pixels high, each drawn colour by colour
/// (<c>#n</c>, then one character per column holding which of its six
/// pixels have that colour, <c>!count</c> repeating one), <c>$</c> back to
/// the band's start for the next colour, <c>-</c> to the next band.
/// </summary>
/// <remarks>
/// Pixels a colour does not cover are left as they were (P2 = 1), and raster
/// attributes give square pixels at the picture's exact size, so a band's
/// rows past the picture's bottom draw nothing.
/// </remarks>
internal static class VtSixel
{
    private const string Dcs = "\u001bP";
    private const string St = "\u001b\\";
    private const int BandRows = 6;
    private const char Empty = '?'; // 63: no pixel of the colour in the column
    private const int ShortestRepeat = 4; // shorter runs are written out: "!3x" is no shorter than "xxx"

    public static string Encode(TerminalImage image)
    {
        var sb = new StringBuilder(image.Width * image.Height / 2);
        sb.Append(Dcs).Append("0;1;0q");
        sb.Append("\"1;1;").Append(image.Width).Append(';').Append(image.Height);
        for (var i = 0; i < image.Palette.Count; i++)
        {
            var c = image.Palette[i];
            sb.Append('#').Append(i).Append(";2;").Append(Percent(c.R)).Append(';').Append(Percent(c.G)).Append(';').Append(Percent(c.B));
        }

        // Per band: each colour's six-pixel columns, and where in the band it appears.
        var bits = new byte[image.Palette.Count][];
        var first = new int[image.Palette.Count];
        var last = new int[image.Palette.Count];
        var band = new int[image.Palette.Count]; // the band (1-based) each colour was last seen in
        var used = new List<int>();
        for (var top = 0; top < image.Height; top += BandRows)
        {
            used.Clear();
            var number = (top / BandRows) + 1;
            for (var x = 0; x < image.Width; x++)
            {
                for (var k = 0; k < BandRows && top + k < image.Height; k++)
                {
                    var colour = image.IndexAt(x, top + k);
                    var columns = bits[colour] ??= new byte[image.Width];
                    if (band[colour] != number)
                    {
                        band[colour] = number;
                        used.Add(colour);
                        first[colour] = x;
                    }

                    columns[x] |= (byte)(1 << k);
                    last[colour] = x;
                }
            }

            for (var u = 0; u < used.Count; u++)
            {
                var colour = used[u];
                if (u > 0)
                {
                    sb.Append('$');
                }

                sb.Append('#').Append(colour);
                Columns(sb, bits[colour], first[colour], last[colour]);
                Array.Clear(bits[colour], first[colour], last[colour] - first[colour] + 1);
            }

            sb.Append('-');
        }

        return sb.Append(St).ToString();
    }

    // The colour's columns from the band's left edge to its last one: empty ones before the first, then runs.
    private static void Columns(StringBuilder sb, byte[] columns, int first, int last)
    {
        Run(sb, Empty, first);
        var x = first;
        while (x <= last)
        {
            var value = columns[x];
            var end = x + 1;
            while (end <= last && columns[end] == value)
            {
                end++;
            }

            Run(sb, (char)(Empty + value), end - x);
            x = end;
        }
    }

    private static void Run(StringBuilder sb, char sixel, int count)
    {
        if (count >= ShortestRepeat)
        {
            sb.Append('!').Append(count).Append(sixel);
        }
        else
        {
            sb.Append(sixel, count);
        }
    }

    private static int Percent(byte component) => ((component * 100) + 127) / 255;
}
