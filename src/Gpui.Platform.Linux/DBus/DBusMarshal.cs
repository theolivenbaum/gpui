using System.Buffers.Binary;
using System.Collections;
using System.Text;

namespace Gpui.Platform.Linux.DBus;

/// <summary>
/// D-Bus type signatures. Values are plain CLR objects chosen by the signature, so marshalling
/// needs no reflection: <c>y</c> byte, <c>b</c> bool, <c>n</c> short, <c>q</c> ushort, <c>i</c> int,
/// <c>u</c> uint, <c>x</c> long, <c>t</c> ulong, <c>d</c> double, <c>s</c> string, <c>o</c>
/// <see cref="DBusObjectPath"/>, <c>g</c> <see cref="DBusSignature"/>, <c>h</c> <see cref="DBusUnixFd"/>,
/// <c>v</c> <see cref="DBusVariant"/>, <c>ay</c> <c>byte[]</c>, <c>a{..}</c>
/// <c>Dictionary&lt;object, object&gt;</c> (written from any <see cref="IDictionary"/>), other arrays
/// <c>object[]</c> (written from any <see cref="IEnumerable"/>), structs <c>object[]</c>.
/// </summary>
public static class DBusSignatures
{
    /// <summary>The length of the single complete type that starts at <paramref name="start"/>.</summary>
    public static int SingleTypeLength(ReadOnlySpan<char> signature, int start)
    {
        if (start >= signature.Length)
        {
            throw new DBusProtocolException("Signature ended in the middle of a type.");
        }
        char c = signature[start];
        switch (c)
        {
            case 'y' or 'b' or 'n' or 'q' or 'i' or 'u' or 'x' or 't' or 'd' or 's' or 'o' or 'g' or 'h' or 'v':
                return 1;
            case 'a':
                return 1 + SingleTypeLength(signature, start + 1);
            case '(':
            {
                int i = start + 1;
                if (i < signature.Length && signature[i] == ')')
                {
                    throw new DBusProtocolException("Empty struct in signature.");
                }
                while (i < signature.Length && signature[i] != ')')
                {
                    i += SingleTypeLength(signature, i);
                }
                if (i >= signature.Length)
                {
                    throw new DBusProtocolException("Unterminated struct in signature.");
                }
                return i - start + 1;
            }
            case '{':
            {
                if (start == 0 || signature[start - 1] != 'a')
                {
                    throw new DBusProtocolException("Dict entry outside an array.");
                }
                int i = start + 1;
                char key = i < signature.Length ? signature[i] : '\0';
                if (key is 'a' or '(' or '{' or 'v' or '\0' or '}')
                {
                    throw new DBusProtocolException("Dict entry keys must be basic types.");
                }
                i += 1;
                i += SingleTypeLength(signature, i);
                if (i >= signature.Length || signature[i] != '}')
                {
                    throw new DBusProtocolException("Dict entries hold exactly a key and a value.");
                }
                return i - start + 1;
            }
            default:
                throw new DBusProtocolException($"Unknown type code '{c}' in signature.");
        }
    }

    /// <summary>Splits a signature into its single complete types.</summary>
    public static List<string> Split(string signature)
    {
        var types = new List<string>();
        int i = 0;
        while (i < signature.Length)
        {
            int length = SingleTypeLength(signature, i);
            types.Add(signature.Substring(i, length));
            i += length;
        }
        return types;
    }

    /// <summary>The alignment of values of the type starting with <paramref name="code"/>.</summary>
    public static int Alignment(char code) => code switch
    {
        'y' or 'g' or 'v' => 1,
        'n' or 'q' => 2,
        'b' or 'i' or 'u' or 'h' or 's' or 'o' or 'a' => 4,
        'x' or 't' or 'd' or '(' or '{' => 8,
        _ => throw new DBusProtocolException($"Unknown type code '{code}'."),
    };
}

/// <summary>Marshals values in little-endian D-Bus wire format.</summary>
public sealed class DBusWriter
{
    private byte[] _buffer;
    private int _length;

    public DBusWriter(int capacity = 256) => _buffer = new byte[capacity];

    public int Length => _length;

    public ReadOnlySpan<byte> Written => _buffer.AsSpan(0, _length);

    public byte[] ToArray() => Written.ToArray();

    private Span<byte> Reserve(int count)
    {
        if (_length + count > _buffer.Length)
        {
            Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, _length + count));
        }
        Span<byte> span = _buffer.AsSpan(_length, count);
        _length += count;
        return span;
    }

    public void Align(int alignment)
    {
        int padding = (alignment - (_length % alignment)) % alignment;
        Reserve(padding).Clear();
    }

    public void WriteByte(byte value) => Reserve(1)[0] = value;

    public void WriteBool(bool value) => WriteUInt32(value ? 1u : 0u);

    public void WriteInt16(short value)
    {
        Align(2);
        BinaryPrimitives.WriteInt16LittleEndian(Reserve(2), value);
    }

    public void WriteUInt16(ushort value)
    {
        Align(2);
        BinaryPrimitives.WriteUInt16LittleEndian(Reserve(2), value);
    }

    public void WriteInt32(int value)
    {
        Align(4);
        BinaryPrimitives.WriteInt32LittleEndian(Reserve(4), value);
    }

    public void WriteUInt32(uint value)
    {
        Align(4);
        BinaryPrimitives.WriteUInt32LittleEndian(Reserve(4), value);
    }

    public void WriteInt64(long value)
    {
        Align(8);
        BinaryPrimitives.WriteInt64LittleEndian(Reserve(8), value);
    }

    public void WriteUInt64(ulong value)
    {
        Align(8);
        BinaryPrimitives.WriteUInt64LittleEndian(Reserve(8), value);
    }

    public void WriteDouble(double value)
    {
        Align(8);
        BinaryPrimitives.WriteDoubleLittleEndian(Reserve(8), value);
    }

    public void WriteString(string value)
    {
        if (value.Contains('\0'))
        {
            throw new ArgumentException("D-Bus strings can't contain NUL.", nameof(value));
        }
        int count = Encoding.UTF8.GetByteCount(value);
        WriteUInt32((uint)count);
        Span<byte> span = Reserve(count + 1);
        Encoding.UTF8.GetBytes(value, span);
        span[count] = 0;
    }

    public void WriteObjectPath(string value)
    {
        if (!DBusObjectPath.IsValid(value))
        {
            throw new ArgumentException($"'{value}' is not a valid object path.", nameof(value));
        }
        WriteString(value);
    }

    public void WriteSignature(string value)
    {
        int count = Encoding.ASCII.GetByteCount(value);
        if (count > 255)
        {
            throw new ArgumentException("Signatures are at most 255 bytes.", nameof(value));
        }
        WriteByte((byte)count);
        Span<byte> span = Reserve(count + 1);
        Encoding.ASCII.GetBytes(value, span);
        span[count] = 0;
    }

    /// <summary>Writes each value of <paramref name="values"/> with the matching type of <paramref name="signature"/>.</summary>
    public void WriteValues(string signature, IReadOnlyList<object> values)
    {
        int i = 0, index = 0;
        while (i < signature.Length)
        {
            int length = DBusSignatures.SingleTypeLength(signature, i);
            if (index >= values.Count)
            {
                throw new ArgumentException($"Signature '{signature}' needs more than {values.Count} values.", nameof(values));
            }
            WriteValue(signature.AsSpan(i, length), values[index++]);
            i += length;
        }
        if (index != values.Count)
        {
            throw new ArgumentException($"Signature '{signature}' takes {index} values, not {values.Count}.", nameof(values));
        }
    }

    /// <summary>Writes <paramref name="value"/> as the single complete type <paramref name="type"/>.</summary>
    public void WriteValue(ReadOnlySpan<char> type, object value)
    {
        switch (type[0])
        {
            case 'y': WriteByte(Convert.ToByte(value, System.Globalization.CultureInfo.InvariantCulture)); break;
            case 'b': WriteBool((bool)value); break;
            case 'n': WriteInt16(Convert.ToInt16(value, System.Globalization.CultureInfo.InvariantCulture)); break;
            case 'q': WriteUInt16(Convert.ToUInt16(value, System.Globalization.CultureInfo.InvariantCulture)); break;
            case 'i': WriteInt32(Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture)); break;
            case 'u': WriteUInt32(Convert.ToUInt32(value, System.Globalization.CultureInfo.InvariantCulture)); break;
            case 'x': WriteInt64(Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture)); break;
            case 't': WriteUInt64(Convert.ToUInt64(value, System.Globalization.CultureInfo.InvariantCulture)); break;
            case 'd': WriteDouble(Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture)); break;
            case 'h': WriteUInt32(value is DBusUnixFd fd ? fd.Index : Convert.ToUInt32(value, System.Globalization.CultureInfo.InvariantCulture)); break;
            case 's': WriteString((string)value); break;
            case 'o': WriteObjectPath(value is DBusObjectPath path ? path.Value : (string)value); break;
            case 'g': WriteSignature(value is DBusSignature sig ? sig.Value : (string)value); break;
            case 'v':
            {
                var variant = (DBusVariant)value;
                if (DBusSignatures.SingleTypeLength(variant.Signature, 0) != variant.Signature.Length)
                {
                    throw new ArgumentException($"Variant signature '{variant.Signature}' is not a single complete type.", nameof(value));
                }
                WriteSignature(variant.Signature);
                WriteValue(variant.Signature, variant.Value);
                break;
            }
            case '(':
            {
                Align(8);
                var fields = (IReadOnlyList<object>)value;
                ReadOnlySpan<char> inner = type[1..^1];
                int i = 0, index = 0;
                while (i < inner.Length)
                {
                    int length = DBusSignatures.SingleTypeLength(inner, i);
                    WriteValue(inner.Slice(i, length), fields[index++]);
                    i += length;
                }
                if (index != fields.Count)
                {
                    throw new ArgumentException($"Struct '{type}' has {index} fields, not {fields.Count}.", nameof(value));
                }
                break;
            }
            case 'a':
                WriteArray(type[1..], value);
                break;
            default:
                throw new DBusProtocolException($"Unknown type code '{type[0]}'.");
        }
    }

    private void WriteArray(ReadOnlySpan<char> element, object value)
    {
        WriteUInt32(0);
        int lengthOffset = _length - 4;
        // The padding to the first element isn't part of the array's length, even when it's empty.
        Align(DBusSignatures.Alignment(element[0]));
        int start = _length;
        if (element[0] == 'y' && value is byte[] bytes)
        {
            bytes.CopyTo(Reserve(bytes.Length));
        }
        else if (element[0] == '{')
        {
            ReadOnlySpan<char> entry = element[1..^1];
            int keyLength = DBusSignatures.SingleTypeLength(entry, 0);
            ReadOnlySpan<char> keyType = entry[..keyLength];
            ReadOnlySpan<char> valueType = entry[keyLength..];
            foreach (DictionaryEntry pair in (IDictionary)value)
            {
                Align(8);
                WriteValue(keyType, pair.Key);
                WriteValue(valueType, pair.Value!);
            }
        }
        else
        {
            foreach (object item in (IEnumerable)value)
            {
                WriteValue(element, item);
            }
        }
        int byteLength = _length - start;
        if (byteLength > 64 * 1024 * 1024)
        {
            throw new DBusProtocolException("Arrays are at most 64 MiB.");
        }
        BinaryPrimitives.WriteUInt32LittleEndian(_buffer.AsSpan(lengthOffset, 4), (uint)byteLength);
    }
}

/// <summary>Unmarshals values from D-Bus wire format (either byte order).</summary>
public ref struct DBusReader
{
    private readonly ReadOnlySpan<byte> _data;
    private readonly bool _bigEndian;
    private int _position;

    /// <summary>Reads <paramref name="data"/>, whose first byte is 8-byte aligned in its message.</summary>
    public DBusReader(ReadOnlySpan<byte> data, bool bigEndian = false, int position = 0)
    {
        _data = data;
        _bigEndian = bigEndian;
        _position = position;
    }

    public readonly int Position => _position;

    public readonly bool AtEnd => _position >= _data.Length;

    public void Align(int alignment)
    {
        int padding = (alignment - (_position % alignment)) % alignment;
        Need(padding);
        foreach (byte b in _data.Slice(_position, padding))
        {
            if (b != 0)
            {
                throw new DBusProtocolException("Non-zero alignment padding.");
            }
        }
        _position += padding;
    }

    private readonly void Need(int count)
    {
        if (count < 0 || _position + count > _data.Length)
        {
            throw new DBusProtocolException("Message ended in the middle of a value.");
        }
    }

    private ReadOnlySpan<byte> Take(int count)
    {
        Need(count);
        ReadOnlySpan<byte> span = _data.Slice(_position, count);
        _position += count;
        return span;
    }

    public byte ReadByte() => Take(1)[0];

    public bool ReadBool() => ReadUInt32() switch
    {
        0 => false,
        1 => true,
        _ => throw new DBusProtocolException("Booleans must be 0 or 1."),
    };

    public short ReadInt16()
    {
        Align(2);
        ReadOnlySpan<byte> s = Take(2);
        return _bigEndian ? BinaryPrimitives.ReadInt16BigEndian(s) : BinaryPrimitives.ReadInt16LittleEndian(s);
    }

    public ushort ReadUInt16()
    {
        Align(2);
        ReadOnlySpan<byte> s = Take(2);
        return _bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(s) : BinaryPrimitives.ReadUInt16LittleEndian(s);
    }

    public int ReadInt32()
    {
        Align(4);
        ReadOnlySpan<byte> s = Take(4);
        return _bigEndian ? BinaryPrimitives.ReadInt32BigEndian(s) : BinaryPrimitives.ReadInt32LittleEndian(s);
    }

    public uint ReadUInt32()
    {
        Align(4);
        ReadOnlySpan<byte> s = Take(4);
        return _bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(s) : BinaryPrimitives.ReadUInt32LittleEndian(s);
    }

    public long ReadInt64()
    {
        Align(8);
        ReadOnlySpan<byte> s = Take(8);
        return _bigEndian ? BinaryPrimitives.ReadInt64BigEndian(s) : BinaryPrimitives.ReadInt64LittleEndian(s);
    }

    public ulong ReadUInt64()
    {
        Align(8);
        ReadOnlySpan<byte> s = Take(8);
        return _bigEndian ? BinaryPrimitives.ReadUInt64BigEndian(s) : BinaryPrimitives.ReadUInt64LittleEndian(s);
    }

    public double ReadDouble()
    {
        Align(8);
        ReadOnlySpan<byte> s = Take(8);
        return _bigEndian ? BinaryPrimitives.ReadDoubleBigEndian(s) : BinaryPrimitives.ReadDoubleLittleEndian(s);
    }

    public string ReadString()
    {
        int length = checked((int)ReadUInt32());
        ReadOnlySpan<byte> bytes = Take(length + 1);
        if (bytes[length] != 0)
        {
            throw new DBusProtocolException("String is not NUL-terminated.");
        }
        return Encoding.UTF8.GetString(bytes[..length]);
    }

    public string ReadSignature()
    {
        int length = ReadByte();
        ReadOnlySpan<byte> bytes = Take(length + 1);
        if (bytes[length] != 0)
        {
            throw new DBusProtocolException("Signature is not NUL-terminated.");
        }
        return Encoding.ASCII.GetString(bytes[..length]);
    }

    /// <summary>Reads one value for each single complete type in <paramref name="signature"/>.</summary>
    public object[] ReadValues(string signature)
    {
        var values = new List<object>();
        int i = 0;
        while (i < signature.Length)
        {
            int length = DBusSignatures.SingleTypeLength(signature, i);
            values.Add(ReadValue(signature.AsSpan(i, length)));
            i += length;
        }
        return [.. values];
    }

    /// <summary>Reads a value of the single complete type <paramref name="type"/>.</summary>
    public object ReadValue(ReadOnlySpan<char> type) => ReadValue(type, 0);

    private object ReadValue(ReadOnlySpan<char> type, int depth)
    {
        if (depth > 64)
        {
            throw new DBusProtocolException("Values nest too deeply.");
        }
        switch (type[0])
        {
            case 'y': return ReadByte();
            case 'b': return ReadBool();
            case 'n': return ReadInt16();
            case 'q': return ReadUInt16();
            case 'i': return ReadInt32();
            case 'u': return ReadUInt32();
            case 'x': return ReadInt64();
            case 't': return ReadUInt64();
            case 'd': return ReadDouble();
            case 'h': return new DBusUnixFd(ReadUInt32());
            case 's': return ReadString();
            case 'o': return new DBusObjectPath(ReadString());
            case 'g': return new DBusSignature(ReadSignature());
            case 'v':
            {
                string signature = ReadSignature();
                if (signature.Length == 0 || DBusSignatures.SingleTypeLength(signature, 0) != signature.Length)
                {
                    throw new DBusProtocolException($"Variant signature '{signature}' is not a single complete type.");
                }
                return new DBusVariant(signature, ReadValue(signature, depth + 1));
            }
            case '(':
            {
                Align(8);
                ReadOnlySpan<char> inner = type[1..^1];
                var fields = new List<object>();
                int i = 0;
                while (i < inner.Length)
                {
                    int length = DBusSignatures.SingleTypeLength(inner, i);
                    fields.Add(ReadValue(inner.Slice(i, length), depth + 1));
                    i += length;
                }
                return fields.ToArray();
            }
            case 'a':
                return ReadArray(type[1..], depth);
            default:
                throw new DBusProtocolException($"Unknown type code '{type[0]}'.");
        }
    }

    private object ReadArray(ReadOnlySpan<char> element, int depth)
    {
        int length = checked((int)ReadUInt32());
        if (length > 64 * 1024 * 1024)
        {
            throw new DBusProtocolException("Arrays are at most 64 MiB.");
        }
        Align(DBusSignatures.Alignment(element[0]));
        Need(length);
        int end = _position + length;
        if (element[0] == 'y')
        {
            return Take(length).ToArray();
        }
        if (element[0] == '{')
        {
            ReadOnlySpan<char> entry = element[1..^1];
            int keyLength = DBusSignatures.SingleTypeLength(entry, 0);
            var dict = new Dictionary<object, object>();
            while (_position < end)
            {
                Align(8);
                object key = ReadValue(entry[..keyLength], depth + 1);
                object value = ReadValue(entry[keyLength..], depth + 1);
                dict[key] = value;
            }
            CheckArrayEnd(end);
            return dict;
        }
        var items = new List<object>();
        while (_position < end)
        {
            items.Add(ReadValue(element, depth + 1));
        }
        CheckArrayEnd(end);
        return items.ToArray();
    }

    private readonly void CheckArrayEnd(int end)
    {
        if (_position != end)
        {
            throw new DBusProtocolException("Array contents don't match its length.");
        }
    }
}
