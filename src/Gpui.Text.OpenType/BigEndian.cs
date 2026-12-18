using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace Gpui.Text.OpenType;

/// <summary>
/// Zero-copy big-endian readers over font data. Out-of-range reads throw
/// <see cref="ArgumentOutOfRangeException"/> (from span slicing), which the font
/// loader converts to <see cref="FontFormatException"/>.
/// </summary>
internal static class BigEndian
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte U8(ReadOnlySpan<byte> data, int offset) => data[offset];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static sbyte I8(ReadOnlySpan<byte> data, int offset) => (sbyte)data[offset];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort U16(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset, 2));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static short I16(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadInt16BigEndian(data.Slice(offset, 2));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint U24(ReadOnlySpan<byte> data, int offset)
    {
        var s = data.Slice(offset, 3);
        return (uint)(s[0] << 16 | s[1] << 8 | s[2]);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint U32(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt32BigEndian(data.Slice(offset, 4));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int I32(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadInt32BigEndian(data.Slice(offset, 4));

    /// <summary>Reads a 2.14 fixed-point number.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float F2Dot14(ReadOnlySpan<byte> data, int offset) => I16(data, offset) / 16384f;

    /// <summary>Reads a 16.16 fixed-point number.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Fixed(ReadOnlySpan<byte> data, int offset) => I32(data, offset) / 65536f;
}
