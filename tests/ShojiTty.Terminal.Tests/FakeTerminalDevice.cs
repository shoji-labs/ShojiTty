using System.Text;
using System.Text.RegularExpressions;

namespace ShojiTty.Terminal.Tests;

/// <summary>
/// A pretend terminal: records what is written and answers queries from its
/// own state, which a test can change to simulate a command messing with the
/// terminal behind PwrZTree's back.
/// </summary>
internal sealed partial class FakeTerminalDevice : ITerminalOutput
{
    private const string E = "\u001b";

    public MemoryTerminalInput Input { get; } = new();

    public List<string> Frames { get; } = [];

    /// <summary>Answer nothing at all (a terminal that ignores queries).</summary>
    public bool Silent { get; set; }

    /// <summary>Do not answer DECRQSS (common in older terminals).</summary>
    public bool NoMarginReports { get; set; }

    public bool AlternateScreen { get; set; }
    public bool Mouse { get; set; }
    public bool CursorVisible { get; set; } = true;
    public (int Top, int Bottom) Region { get; set; } = (0, 23);
    public CellPosition Cursor { get; set; } = new(0, 0);
    public bool Sixel { get; set; } = true;

    [GeneratedRegex(@"\x1b\[\?(\d+)\$p|\x1bP\$qr\x1b\\|\x1b\[6n|\x1b\[>q|\x1b\[16t|\x1b\[c")]
    private static partial Regex Query();

    public void Write(ReadOnlySpan<byte> frame)
    {
        var text = Encoding.UTF8.GetString(frame);
        Frames.Add(text);
        if (Silent)
        {
            return;
        }

        var answer = new StringBuilder();
        foreach (Match m in Query().Matches(text))
        {
            answer.Append(m.Value switch
            {
                var v when m.Groups[1].Success => Mode(int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)),
                var v when v.StartsWith($"{E}P", StringComparison.Ordinal) => NoMarginReports ? "" : $"{E}P1$r{Region.Top + 1};{Region.Bottom + 1}r{E}\\",
                $"{E}[6n" => $"{E}[{Cursor.Row + 1};{Cursor.Column + 1}R",
                $"{E}[>q" => $"{E}P>|FakeTerm 1.0{E}\\",
                $"{E}[16t" => $"{E}[6;20;10t",
                _ => Sixel ? $"{E}[?62;4;22c" : $"{E}[?62;22c",
            });
        }

        if (answer.Length > 0)
        {
            Input.Push(answer.ToString());
        }
    }

    private string Mode(int mode)
    {
        var state = mode switch
        {
            1049 => AlternateScreen ? 1 : 2,
            1000 or 1006 => Mouse ? 1 : 2,
            25 => CursorVisible ? 1 : 2,
            2026 => 2,
            _ => 0,
        };
        return $"{E}[?{mode};{state}$y";
    }
}
