namespace Gpui.Text.OpenType.Shaping;

/// <summary>
/// Canonical decomposition, composition and combining classes, used to pick precomposed glyphs
/// when a font has them and decomposed sequences when it does not (as HarfBuzz's normalizer
/// does). The runtime's normalizer is unavailable under invariant globalization, so the data is
/// generated (see <c>UnicodeNormalization.Data.cs</c>).
/// </summary>
internal static partial class UnicodeNormalization
{
    private const int SBase = 0xAC00, LBase = 0x1100, VBase = 0x1161, TBase = 0x11A7;
    private const int LCount = 19, VCount = 21, TCount = 28, NCount = VCount * TCount, SCount = LCount * NCount;

    /// <summary>Longest full canonical decomposition in Unicode.</summary>
    public const int MaxDecompositionLength = 8;

    public static int CombiningClass(int cp)
    {
        if (cp < 0x300)
        {
            return 0;
        }
        var table = CombiningClasses;
        int lo = 0, hi = table.Length - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            int key = (int)(table[mid] >> 8);
            if (key < cp)
            {
                lo = mid + 1;
            }
            else if (key > cp)
            {
                hi = mid - 1;
            }
            else
            {
                return (int)(table[mid] & 0xFF);
            }
        }
        return 0;
    }

    /// <summary>One step of canonical decomposition. <paramref name="b"/> is 0 for singletons.</summary>
    public static bool TryDecompose(int cp, out int a, out int b)
    {
        int s = cp - SBase;
        if ((uint)s < SCount)
        {
            int t = s % TCount;
            if (t != 0)
            {
                a = cp - t;
                b = TBase + t;
            }
            else
            {
                a = LBase + s / NCount;
                b = VBase + s % NCount / TCount;
            }
            return true;
        }
        int index = DecompositionKeys.BinarySearch((uint)cp);
        if (index < 0)
        {
            a = b = 0;
            return false;
        }
        ulong v = DecompositionValues[index];
        a = (int)(v >> 32);
        b = (int)(v & 0xFFFFFFFF);
        return true;
    }

    /// <summary>Fully decomposes <paramref name="cp"/> into <paramref name="destination"/>; returns the length (1 when it does not decompose).</summary>
    public static int Decompose(int cp, Span<int> destination)
    {
        if (!TryDecompose(cp, out int a, out int b))
        {
            destination[0] = cp;
            return 1;
        }
        int n = Decompose(a, destination);
        if (b != 0 && n < destination.Length)
        {
            n += Decompose(b, destination[n..]);
        }
        return n;
    }

    /// <summary>Canonical composition of a pair into a primary composite.</summary>
    public static bool TryCompose(int a, int b, out int composite)
    {
        int l = a - LBase;
        if ((uint)l < LCount)
        {
            int v = b - VBase;
            if ((uint)v < VCount)
            {
                composite = SBase + (l * VCount + v) * TCount;
                return true;
            }
        }
        int s = a - SBase;
        if ((uint)s < SCount && s % TCount == 0)
        {
            int t = b - TBase;
            if (t is > 0 and < TCount)
            {
                composite = a + t;
                return true;
            }
        }
        int index = CompositionKeys.BinarySearch((ulong)(uint)a << 21 | (uint)b);
        if (index < 0)
        {
            composite = 0;
            return false;
        }
        composite = (int)CompositionValues[index];
        return true;
    }
}
