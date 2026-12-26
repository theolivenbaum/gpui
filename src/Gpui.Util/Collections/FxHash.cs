using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Gpui.Util.Collections;

/// <summary>
/// The Fx hash (from Firefox / rustc): fast, non-cryptographic, deterministic across runs.
/// Used for cache keys that must be stable, unlike <see cref="HashCode"/> which is seeded.
/// </summary>
public struct FxHasher
{
    private const ulong Seed = 0x51_7c_c1_b7_27_22_0a_95;
    private ulong _hash;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Add(ulong value) => _hash = (BitOperations.RotateLeft(_hash, 5) ^ value) * Seed;

    public void Add(uint value) => Add((ulong)value);

    public void Add(int value) => Add((ulong)(uint)value);

    public void Add(float value) => Add(BitConverter.SingleToUInt32Bits(value));

    public void Add(bool value) => Add(value ? 1UL : 0UL);

    public void Add(ReadOnlySpan<byte> bytes)
    {
        while (bytes.Length >= 8)
        {
            Add(MemoryMarshal.Read<ulong>(bytes));
            bytes = bytes[8..];
        }
        if (bytes.Length >= 4)
        {
            Add(MemoryMarshal.Read<uint>(bytes));
            bytes = bytes[4..];
        }
        foreach (byte b in bytes)
        {
            Add(b);
        }
        Add((ulong)bytes.Length);
    }

    public void Add(ReadOnlySpan<char> text) => Add(MemoryMarshal.AsBytes(text));

    public readonly ulong Finish() => _hash;

    public static ulong Hash(ReadOnlySpan<char> text)
    {
        FxHasher h = default;
        h.Add(text);
        return h.Finish();
    }
}
