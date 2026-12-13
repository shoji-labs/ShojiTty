using System.Runtime.CompilerServices;
using System.Text;
using Roslyn.Utilities;

namespace ShojiTty.Terminal;

/// <summary>What a program's output is made of, as <see cref="VtSequenceReader"/> reads it.</summary>
internal interface IVtSequenceReceiver
{
    /// <summary>A character to show.</summary>
    void Print(Rune character);

    /// <summary>A run of printable ASCII (0x20–0x7E) to show, a character per byte: most output is this.</summary>
    void PrintAscii(ReadOnlySpan<byte> text);

    /// <summary>A C0 control (BEL, BS, HT, LF, CR, SO, SI...).</summary>
    void Control(byte control);

    /// <summary>An escape sequence: ESC, any intermediates, a final character.</summary>
    void Escape(ReadOnlySpan<char> intermediates, char final);

    /// <summary>A control sequence: CSI, an optional private marker (or NUL), parameters, any intermediates, a final character.</summary>
    void ControlSequence(char marker, VtParameters parameters, ReadOnlySpan<char> intermediates, char final);

    /// <summary>An operating system command (OSC), without its introducer and terminator, as the UTF-8 it came in.</summary>
    void OperatingSystemCommand(ReadOnlySpan<byte> text);
}

/// <summary>The parameters of one control sequence.</summary>
internal sealed class VtParameters
{
    /// <summary>What a parameter left out reads as (<c>CSI ;5H</c>).</summary>
    public const int Omitted = -1;

    // xterm keeps 30; a sequence with more is malformed anyway.
    private const int Capacity = 32;

    // A parameter saturates here instead of overflowing: no screen is this large.
    private const int Largest = 65535;

    private ParameterArray _parameters;

    /// <summary>How many parameters the sequence has.</summary>
    public int Count { get; private set; }

    /// <summary>The parameter at <paramref name="index"/>, or <paramref name="fallback"/> when it is left out or zero-and-defaulted.</summary>
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    public int Get(int index, int fallback) =>
        index < Count && _parameters[index].Value != Omitted ? _parameters[index].Value : fallback;

    /// <summary>A count or a position: left out and 0 both mean 1.</summary>
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    public int Count1(int index) => Math.Max(1, Get(index, 1));

    /// <summary>Whether the parameter follows a colon, not a semicolon: part of the one before (<c>38:2:r:g:b</c>).</summary>
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    public bool IsSub(int index) => index < Count && _parameters[index].Sub;

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    internal void Clear() => Count = 0;

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    internal void Digit(int digit)
    {
        Begin();
        if (Count > Capacity)
        {
            return;
        }

        ref var value = ref _parameters[Count - 1].Value;
        value = Math.Min(Largest, (Math.Max(0, value) * 10) + digit);
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    internal void Separator(bool sub)
    {
        Begin();
        if (Count < Capacity)
        {
            _parameters[Count] = new Parameter { Value = Omitted, Sub = sub };
        }

        Count++;
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    internal void End()
    {
        Count = Math.Min(Count, Capacity);
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void Begin()
    {
        if (Count == 0)
        {
            _parameters[0] = new Parameter { Value = Omitted };
            Count = 1;
        }
    }

    private struct Parameter
    {
        public int Value;
        public bool Sub; // after a colon
    }

    [InlineArray(Capacity)]
    private struct ParameterArray
    {
        private Parameter _first;
    }
}

/// <summary>
/// Splits a program's output into characters, controls and sequences, a byte
/// at a time: a sequence cut by the end of a write is carried over to the
/// next. The states are those of the DEC-compatible parser tmux and xterm
/// use (Paul Williams' state machine); 8-bit C1 controls are not read, since
/// the stream is UTF-8.
/// </summary>
internal sealed class VtSequenceReader(IVtSequenceReceiver receiver)
{
    private const byte Bel = 0x07;
    private const byte Can = 0x18;
    private const byte Sub = 0x1A;
    private const byte Esc = 0x1B;

    // A title or a link longer than this is dropped: nothing shows it whole.
    private const int LongestString = 8192;

    // Real sequences have one or two; more are kept count of, not stored.
    private const int IntermediateCapacity = 4;

    // The longest UTF-8 encoding of a character.
    private const int Utf8Capacity = 4;

    private readonly VtParameters _parameters = new();
    private readonly byte[] _string = new byte[LongestString];
    private IntermediateArray _intermediates;
    private int _intermediateCount;
    private int _stringLength; // counted past LongestString, so a string that long is dropped
    private Utf8Array _utf8;
    private State _state;
    private char _marker;
    private bool _stringEscape;
    private int _utf8Length;
    private int _utf8Expected;

    // The rest of a non-ASCII character met inside a sequence: a terminal
    // reads characters, not bytes, so the whole character is the sequence's
    // (an ESC before "…" takes all of it), never printed as stray bytes.
    private int _skipContinuation;

    private enum State
    {
        Ground,
        Escape,
        EscapeIntermediate,
        ControlSequence,
        ControlSequenceIgnore, // a malformed control sequence, read to its final byte and dropped
        OperatingSystemCommand,
        IgnoredString, // DCS, SOS, PM, APC: read to the string terminator and dropped
    }

    /// <summary>Reads <paramref name="output"/>, calling the receiver for each thing in it.</summary>
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    public void Read(ReadOnlySpan<byte> output)
    {
        var i = 0;
        while (i < output.Length)
        {
            if (_state == State.Ground && _utf8Expected == 0 && _skipContinuation == 0)
            {
                var rest = output[i..];
                var run = rest.IndexOfAnyExceptInRange((byte)0x20, (byte)0x7E);
                if (run < 0)
                {
                    run = rest.Length;
                }

                if (run > 0)
                {
                    receiver.PrintAscii(rest[..run]);
                    i += run;
                    continue;
                }
            }

            Step(output[i]);
            i++;
        }
    }

    /// <summary>Forgets a sequence or a character cut short.</summary>
    public void Reset()
    {
        _state = State.Ground;
        _utf8Expected = 0;
        _skipContinuation = 0;
        _stringEscape = false;
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void Step(byte b)
    {
        if (_skipContinuation > 0)
        {
            if (IsContinuation(b))
            {
                _skipContinuation--;
                return;
            }

            _skipContinuation = 0; // a broken character: this byte starts something else
        }

        switch (_state)
        {
            case State.Ground:
                Ground(b);
                break;
            case State.Escape:
            case State.EscapeIntermediate:
                EscapeByte(b);
                break;
            case State.ControlSequence:
                ControlSequenceByte(b);
                break;
            case State.ControlSequenceIgnore:
                IgnoredControlSequenceByte(b);
                break;
            default:
                StringByte(b);
                break;
        }
    }

    private static bool IsContinuation(byte b) => (b & 0xC0) == 0x80;

    private static int ContinuationBytes(byte lead) => lead >= 0xF0 ? 3 : lead >= 0xE0 ? 2 : lead >= 0xC0 ? 1 : 0;

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void Ground(byte b)
    {
        if (_utf8Expected > 0)
        {
            if (IsContinuation(b))
            {
                _utf8[_utf8Length++] = b;
                if (_utf8Length == _utf8Expected)
                {
                    PrintUtf8();
                }

                return;
            }

            // Cut short: what there was of it is one unreadable character.
            _utf8Expected = 0;
            receiver.Print(Rune.ReplacementChar);
        }

        if (b == Esc)
        {
            EnterEscape();
        }
        else if (b < 0x20)
        {
            receiver.Control(b);
        }
        else if (b == 0x7F)
        {
            // DEL is ignored in the ground state.
        }
        else if (b < 0x80)
        {
            receiver.Print(new Rune(b));
        }
        else if (b >= 0xC2 && b <= 0xF4)
        {
            _utf8[0] = b;
            _utf8Length = 1;
            _utf8Expected = 1 + ContinuationBytes(b);
        }
        else
        {
            receiver.Print(Rune.ReplacementChar); // a stray continuation or a byte UTF-8 never uses
        }
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void PrintUtf8()
    {
        var status = Rune.DecodeFromUtf8(_utf8[.._utf8Length], out var rune, out _);
        _utf8Expected = 0;
        receiver.Print(status == System.Buffers.OperationStatus.Done ? rune : Rune.ReplacementChar);
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void EnterEscape()
    {
        _state = State.Escape;
        _intermediateCount = 0;
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void EscapeByte(byte b)
    {
        if (b >= 0x80)
        {
            // A non-ASCII character after ESC ends the escape and is the
            // escape's, as Windows Terminal's and xterm's parsers read it.
            _skipContinuation = ContinuationBytes(b);
            _state = State.Ground;
        }
        else if (b == Esc)
        {
            EnterEscape();
        }
        else if (b is Can or Sub)
        {
            _state = State.Ground;
        }
        else if (b < 0x20)
        {
            receiver.Control(b); // C0 controls act inside a sequence too
        }
        else if (b <= 0x2F)
        {
            AddIntermediate(b);
            _state = State.EscapeIntermediate;
        }
        else if (b == 0x7F)
        {
            // DEL is ignored inside a sequence.
        }
        else if (_state == State.Escape && b == '[')
        {
            _state = State.ControlSequence;
            _marker = '\0';
            _parameters.Clear();
            _intermediateCount = 0;
        }
        else if (_state == State.Escape && b == ']')
        {
            EnterString(State.OperatingSystemCommand);
        }
        else if (_state == State.Escape && (char)b is 'P' or 'X' or '^' or '_')
        {
            EnterString(State.IgnoredString);
        }
        else
        {
            _state = State.Ground;
            receiver.Escape(Intermediates(), (char)b);
        }
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void ControlSequenceByte(byte b)
    {
        if (b >= 0x80)
        {
            // A non-ASCII character makes the sequence malformed.
            _skipContinuation = ContinuationBytes(b);
            _state = State.ControlSequenceIgnore;
        }
        else if (b == Esc)
        {
            EnterEscape();
        }
        else if (b is Can or Sub)
        {
            _state = State.Ground;
        }
        else if (b < 0x20)
        {
            receiver.Control(b);
        }
        else if (b <= 0x2F)
        {
            AddIntermediate(b);
        }
        else if (b <= 0x39)
        {
            if (_intermediateCount > 0)
            {
                _state = State.ControlSequenceIgnore; // a parameter after an intermediate
            }
            else
            {
                _parameters.Digit(b - '0');
            }
        }
        else if (b is (byte)':' or (byte)';')
        {
            if (_intermediateCount > 0)
            {
                _state = State.ControlSequenceIgnore;
            }
            else
            {
                _parameters.Separator(sub: b == ':');
            }
        }
        else if (b <= 0x3F)
        {
            // "<", "=", ">", "?": a private marker, only as the first character.
            if (_marker == '\0' && _parameters.Count == 0 && _intermediateCount == 0)
            {
                _marker = (char)b;
            }
            else
            {
                _state = State.ControlSequenceIgnore;
            }
        }
        else if (b == 0x7F)
        {
            // DEL is ignored inside a sequence.
        }
        else
        {
            _state = State.Ground;
            _parameters.End();
            receiver.ControlSequence(_marker, _parameters, Intermediates(), (char)b);
        }
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void IgnoredControlSequenceByte(byte b)
    {
        if (b >= 0x80)
        {
            _skipContinuation = ContinuationBytes(b);
        }
        else if (b == Esc)
        {
            EnterEscape();
        }
        else if (b is >= 0x40 and <= 0x7E or Can or Sub)
        {
            _state = State.Ground;
        }
        else if (b < 0x20)
        {
            receiver.Control(b);
        }
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void EnterString(State state)
    {
        _state = state;
        _stringLength = 0;
        _stringEscape = false;
    }

    // An OSC, or a string that is dropped: up to ST (ESC \) or, as xterm
    // accepts for an OSC, BEL.
    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void StringByte(byte b)
    {
        if (_stringEscape)
        {
            _stringEscape = false;
            var command = _state == State.OperatingSystemCommand;
            if (b == '\\')
            {
                _state = State.Ground;
                if (command)
                {
                    EndOperatingSystemCommand();
                }

                return;
            }

            // ESC without the backslash: the string is cut, and this byte
            // belongs to a new escape sequence.
            EnterEscape();
            EscapeByte(b);
            return;
        }

        if (b == Esc)
        {
            _stringEscape = true;
        }
        else if (b is Can or Sub)
        {
            _state = State.Ground;
        }
        else if (b == Bel && _state == State.OperatingSystemCommand)
        {
            _state = State.Ground;
            EndOperatingSystemCommand();
        }
        else if (_state == State.OperatingSystemCommand && b >= 0x20 && _stringLength <= LongestString)
        {
            if (_stringLength < LongestString)
            {
                _string[_stringLength] = b;
            }

            _stringLength++;
        }
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void EndOperatingSystemCommand()
    {
        if (_stringLength <= LongestString)
        {
            receiver.OperatingSystemCommand(_string.AsSpan(0, _stringLength));
        }
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private void AddIntermediate(byte b)
    {
        if (_intermediateCount < IntermediateCapacity)
        {
            _intermediates[_intermediateCount] = (char)b;
        }

        _intermediateCount++;
    }

    [PerformanceSensitive(ScreenModel.KeystrokeLatency)]
    private ReadOnlySpan<char> Intermediates() => _intermediates[..Math.Min(_intermediateCount, IntermediateCapacity)];

    [InlineArray(IntermediateCapacity)]
    private struct IntermediateArray
    {
        private char _first;
    }

    [InlineArray(Utf8Capacity)]
    private struct Utf8Array
    {
        private byte _first;
    }
}
