using System.Text;

namespace Gpui.Text;

/// <summary>
/// UAX #14 line break opportunities, as the <c>unicode-linebreak</c> crate finds them: the default
/// algorithm as a pair table, with complex-context (SA) characters treated as alphabetic. This is the
/// breaker cosmic-text, GPUI's Linux text system, splits text into separately shaped words with. Also where
/// <see cref="TextSystem.ComputeWraps"/> may wrap (Rust wraps at ICU's UAX #14 segmenter's breaks).
/// </summary>
internal static partial class LineBreaks
{
    private const byte AllowedBreakBit = 0x80;
    private const byte MandatoryBreakBit = 0x40;
    private const int ZeroWidthJoiner = 10;

    // The UCPTrie layout of the crate's table.
    private const int BmpLimit = 0x10000;
    private const int Shift3 = 4;
    private const int Shift2 = 5 + Shift3;
    private const int Shift1 = 5 + Shift2;
    private const int BmpShift = 6;
    private const int Index2BlockLength = 1 << (Shift1 - Shift2);
    private const int Index3BlockLength = 1 << (Shift2 - Shift3);
    private const int SmallDataBlockLength = 1 << Shift3;
    private const int BmpDataBlockLength = 1 << BmpShift;
    private const int Unknown = ClassCount - 1;

    /// <summary>The line break class of <paramref name="codePoint"/> (the crate's <c>break_property</c>).</summary>
    internal static int Class(int codePoint)
    {
        const int bmpIndexLength = BmpLimit >> BmpShift;
        const int omittedBmpIndex1Length = BmpLimit >> Shift1;
        int dataPosition;
        if (codePoint < BmpLimit)
        {
            dataPosition = TrieIndex[codePoint >> BmpShift] + (codePoint & (BmpDataBlockLength - 1));
        }
        else if (codePoint < TrieHighStart)
        {
            int i1 = codePoint >> Shift1;
            int i2 = TrieIndex[i1 + bmpIndexLength - omittedBmpIndex1Length] + ((codePoint >> Shift2) & (Index2BlockLength - 1));
            int i3Block = TrieIndex[i2];
            int i3Position = (codePoint >> Shift3) & (Index3BlockLength - 1);
            int dataBlock = TrieIndex[i3Block + i3Position];
            dataPosition = dataBlock + (codePoint & (SmallDataBlockLength - 1));
        }
        else
        {
            return Unknown;
        }
        return TrieData[dataPosition];
    }

    /// <summary>
    /// The break opportunities in <paramref name="text"/>: the UTF-16 index of the character after each
    /// one, ending with the mandatory break at the end of the text (the crate's <c>linebreaks</c>).
    /// </summary>
    internal static Enumerator Opportunities(ReadOnlySpan<char> text) => new(text);

    internal ref struct Enumerator(ReadOnlySpan<char> text)
    {
        private readonly ReadOnlySpan<char> _text = text;
        private int _position;
        private int _state = Sot;
        private bool _afterZeroWidthJoiner;
        private bool _done;

        public int Current { get; private set; }

        /// <summary>Whether the current break is mandatory (after a hard line break, or at the end of the text).</summary>
        public bool IsMandatory { get; private set; }

        public readonly Enumerator GetEnumerator() => this;

        public bool MoveNext()
        {
            while (!_done)
            {
                int index = _position;
                int cls;
                if (_position >= _text.Length)
                {
                    cls = Eot;
                    _done = true;
                }
                else
                {
                    Rune.DecodeFromUtf16(_text[_position..], out Rune rune, out int consumed);
                    cls = Class(rune.Value);
                    _position += consumed;
                }
                // ZWJ is handled outside the table to keep it small.
                byte value = PairTable[(_state * PairTableColumns) + cls];
                bool mandatory = (value & MandatoryBreakBit) != 0;
                bool isBreak = (value & AllowedBreakBit) != 0 && (!_afterZeroWidthJoiner || mandatory);
                _state = value & ~(AllowedBreakBit | MandatoryBreakBit);
                _afterZeroWidthJoiner = cls == ZeroWidthJoiner;
                if (isBreak)
                {
                    Current = index;
                    IsMandatory = mandatory;
                    return true;
                }
            }
            return false;
        }
    }
}
