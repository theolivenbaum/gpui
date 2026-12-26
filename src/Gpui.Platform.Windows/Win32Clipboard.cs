using System.Buffers.Binary;

namespace Gpui.Platform.Windows;

/// <summary>Clipboard format conversions that need no clipboard, so they are testable on any OS.</summary>
internal static class Win32Clipboard
{
    /// <summary>
    /// A <c>CF_DIB</c> bitmap as a BMP file (Rust's <c>convert_dib_to_bmp</c>): a DIB is a BMP without its 14-byte
    /// <c>BITMAPFILEHEADER</c>, so prepend one. Returns null for a DIB too short for a <c>BITMAPINFOHEADER</c>, or whose
    /// header, palette or total size doesn't fit the BMP header's 32-bit fields (malformed clipboard data).
    /// </summary>
    public static byte[]? DibToBmp(ReadOnlySpan<byte> dib)
    {
        const int FileHeaderSize = 14;
        if (dib.Length < 40)
        {
            return null;
        }
        uint headerSize = BinaryPrimitives.ReadUInt32LittleEndian(dib[0..4]);
        ushort bitCount = BinaryPrimitives.ReadUInt16LittleEndian(dib[14..16]);
        uint compression = BinaryPrimitives.ReadUInt32LittleEndian(dib[16..20]);
        ulong colorTableSize;
        if (bitCount <= 8)
        {
            uint colorsUsed = BinaryPrimitives.ReadUInt32LittleEndian(dib[32..36]);
            colorTableSize = (colorsUsed == 0 ? 1ul << bitCount : colorsUsed) * 4ul;
        }
        else
        {
            colorTableSize = compression == 3 ? 12ul : 0ul; // BI_BITFIELDS: three DWORD masks.
        }
        ulong pixelOffset = FileHeaderSize + (ulong)headerSize + colorTableSize;
        ulong fileSize = FileHeaderSize + (ulong)dib.Length;
        if (colorTableSize > uint.MaxValue || pixelOffset > uint.MaxValue || fileSize > uint.MaxValue)
        {
            return null;
        }
        byte[] bmp = new byte[(int)fileSize];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(2), (uint)fileSize);
        // Bytes 6..10 are reserved (zero).
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(10), (uint)pixelOffset);
        dib.CopyTo(bmp.AsSpan(FileHeaderSize));
        return bmp;
    }
}
