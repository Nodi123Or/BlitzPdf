using System.Buffers;
using System.Buffers.Text;
using System.Runtime.CompilerServices;

namespace BlitzPdf.Pdf;

/// <summary>
/// Growable byte buffer rented from <see cref="ArrayPool{T}"/>. The basic building block for everything
/// BlitzPdf writes: PDF syntax, content streams, compression. Numbers are formatted
/// directly into bytes (no intermediate strings).
/// </summary>
internal sealed class ByteBuffer : IBufferWriter<byte>, IDisposable
{
    private byte[] _buffer;
    private int _length;

    public ByteBuffer(int initialCapacity = 4096)
    {
        _buffer = ArrayPool<byte>.Shared.Rent(Math.Max(initialCapacity, 256));
    }

    public int Length => _length;

    public ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _length);

    public ReadOnlyMemory<byte> WrittenMemory => _buffer.AsMemory(0, _length);

    public void Clear() => _length = 0;

    /// <summary>Discards everything past <paramref name="length"/> bytes.</summary>
    public void Truncate(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, _length);
        _length = length;
    }

    public byte[] ToArray() => WrittenSpan.ToArray();

    // ---- IBufferWriter<byte> ----------------------------------------------------------------

    public void Advance(int count)
    {
        if ((uint)count > (uint)(_buffer.Length - _length))
            throw new ArgumentOutOfRangeException(nameof(count));
        _length += count;
    }

    public Span<byte> GetSpan(int sizeHint = 0)
    {
        Ensure(Math.Max(sizeHint, 1));
        return _buffer.AsSpan(_length);
    }

    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        Ensure(Math.Max(sizeHint, 1));
        return _buffer.AsMemory(_length);
    }

    // ---- Writing -------------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Write(byte value)
    {
        if (_length == _buffer.Length)
            Grow(1);
        _buffer[_length++] = value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Write(ReadOnlySpan<byte> bytes)
    {
        Ensure(bytes.Length);
        bytes.CopyTo(_buffer.AsSpan(_length));
        _length += bytes.Length;
    }

    /// <summary>Writes ASCII text (every char must be &lt; 128).</summary>
    public void WriteAscii(ReadOnlySpan<char> text)
    {
        Ensure(text.Length);
        var dst = _buffer.AsSpan(_length, text.Length);
        for (var i = 0; i < text.Length; i++)
            dst[i] = (byte)text[i];
        _length += text.Length;
    }

    public void WriteInt(long value)
    {
        Ensure(20);
        Utf8Formatter.TryFormat(value, _buffer.AsSpan(_length), out var written);
        _length += written;
    }

    /// <summary>
    /// Real number with at most 3 decimals, no trailing zeros and no exponent
    /// (PDF does not support exponential notation). 0.001 pt ≈ 0.35 µm, which is below any visible difference.
    /// </summary>
    public void WriteReal(double value)
    {
        if (_buffer.Length - _length < MaxRealLength)
            Grow(MaxRealLength);
        var written = FormatReal(ref _buffer[_length], value);
        if (written == 0)
            WriteLargeReal(value);
        else
            _length += written;
    }

    /// <summary>
    /// A number that others are multiplied with: below 1 it is written with six significant digits (at most ten
    /// decimals) instead of three decimals, which would make 0.0025 to 0.003 and 0.0004 to 0.
    /// </summary>
    public void WriteFactor(double value)
    {
        var thousandths = value * 1000.0;
        var size = Math.Abs(value);
        if (!(size < 1) || thousandths == Math.Truncate(thousandths))
        {
            WriteReal(value);
            return;
        }
        var decimals = 6;
        for (var limit = 0.1; size < limit && decimals < 10; limit /= 10)
            decimals++;
        Ensure(24);
        Utf8Formatter.TryFormat(value, _buffer.AsSpan(_length), out var written, new StandardFormat('F', (byte)decimals));
        var text = _buffer.AsSpan(_length, written).TrimEnd((byte)'0').TrimEnd((byte)'.');
        if (text.Length == 0 || text.SequenceEqual("-0"u8) || text.SequenceEqual("-"u8))
            WriteReal(0);
        else
            _length += text.Length;
    }

    /// <summary>The most bytes <see cref="FormatReal"/> writes.</summary>
    internal const int MaxRealLength = 16;

    /// <summary>
    /// Writes <paramref name="value"/> as <see cref="WriteReal"/> does into at least <see cref="MaxRealLength"/> bytes
    /// and returns the length, or 0 (nothing written) for a value outside the range of ordinary coordinates.
    /// </summary>
    internal static int FormatReal(ref byte destination, double value)
    {
        // NaN fails the comparison too.
        if (!(Math.Abs(value) < 2_000_000.0))
            return 0;

        // Round half away from zero without Math.Round: the fraction of a truncated double is exact.
        var v = value * 1000.0;
        var truncated = (int)v;
        var rest = v - truncated;
        if (rest >= 0.5) truncated++;
        else if (rest <= -0.5) truncated--;

        // Sign without a branch: the minus is written always and kept only for a negative number.
        var negative = truncated >> 31; // -1 or 0
        truncated = (truncated ^ negative) - negative;
        ref var p = ref destination;
        p = (byte)'-';
        p = ref Unsafe.Add(ref p, negative & 1);

        var whole = (uint)truncated / 1000;
        var fraction = (uint)truncated - whole * 1000;
        if (whole < 1000)
        {
            // Up to three digits and their count from a table: four bytes are written, the count says how many stay.
            var digits = s_wholeDigits[whole];
            WriteFourBytes(ref p, digits);
            p = ref Unsafe.Add(ref p, (int)(digits >> 24));
        }
        else
        {
            var digits = whole < 10_000 ? 4 : whole < 100_000 ? 5 : whole < 1_000_000 ? 6 : 7;
            for (var i = digits - 1; i >= 0; i--)
            {
                var next = whole / 10;
                Unsafe.Add(ref p, i) = (byte)('0' + (whole - next * 10));
                whole = next;
            }
            p = ref Unsafe.Add(ref p, digits);
        }

        // The fraction the same way: ".5", ".25", ".125" or nothing.
        var decimals = s_fractionDigits[fraction];
        WriteFourBytes(ref p, (uint)decimals);
        p = ref Unsafe.Add(ref p, (int)(decimals >> 32));
        return (int)Unsafe.ByteOffset(ref destination, ref p);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteFourBytes(ref byte destination, uint littleEndian) =>
        Unsafe.WriteUnaligned(ref destination, BitConverter.IsLittleEndian ? littleEndian : System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(littleEndian));

    /// <summary>0–999 as digits in the three low bytes (first digit lowest), with the number of digits in the top byte.</summary>
    private static readonly uint[] s_wholeDigits = BuildWholeDigits();

    /// <summary>
    /// A fraction in thousandths as ".d", ".dd" or ".ddd" without trailing zeros in the four low bytes, with the
    /// length (0 for no fraction) above them.
    /// </summary>
    private static readonly ulong[] s_fractionDigits = BuildFractionDigits();

    private static uint[] BuildWholeDigits()
    {
        var table = new uint[1000];
        for (var i = 0u; i < table.Length; i++)
        {
            uint a = i / 100, b = i / 10 % 10, c = i % 10;
            table[i] = i < 10 ? ('0' + c) | 1u << 24
                : i < 100 ? ('0' + b) | ('0' + c) << 8 | 2u << 24
                : ('0' + a) | ('0' + b) << 8 | ('0' + c) << 16 | 3u << 24;
        }
        return table;
    }

    private static ulong[] BuildFractionDigits()
    {
        var table = new ulong[1000];
        for (var i = 1u; i < table.Length; i++)
        {
            uint a = i / 100, b = i / 10 % 10, c = i % 10;
            var length = c != 0 ? 4u : b != 0 ? 3u : 2u;
            var text = '.' | ('0' + a) << 8;
            if (length >= 3) text |= ('0' + b) << 16;
            if (length == 4) text |= ('0' + c) << 24;
            table[i] = text | (ulong)length << 32;
        }
        return table;
    }

    private void WriteLargeReal(double value)
    {
        if (!double.IsFinite(value) || Math.Abs(value) >= 1e12)
            throw new ArgumentOutOfRangeException(nameof(value), value, "A PDF number must be finite and less than 1e12.");

        var scaled = (long)Math.Round(value * 1000.0, MidpointRounding.AwayFromZero);
        if (scaled == 0)
        {
            Write((byte)'0');
            return;
        }

        Ensure(24);
        if (scaled < 0)
        {
            _buffer[_length++] = (byte)'-';
            scaled = -scaled;
        }

        var integer = scaled / 1000;
        var fraction = (int)(scaled % 1000);

        Utf8Formatter.TryFormat(integer, _buffer.AsSpan(_length), out var written);
        _length += written;

        if (fraction == 0)
            return;

        _buffer[_length++] = (byte)'.';
        _buffer[_length++] = (byte)('0' + fraction / 100);
        if (fraction % 100 == 0)
            return;
        _buffer[_length++] = (byte)('0' + fraction / 10 % 10);
        if (fraction % 10 == 0)
            return;
        _buffer[_length++] = (byte)('0' + fraction % 10);
    }

    /// <summary>Writes a byte as two hexadecimal digits (uppercase).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteHexByte(byte value)
    {
        Ensure(2);
        _buffer[_length++] = HexDigits[value >> 4];
        _buffer[_length++] = HexDigits[value & 0xF];
    }

    /// <summary>Number zero-padded to an exact width (for the xref table).</summary>
    public void WritePadded(long value, int width)
    {
        Ensure(width);
        var dst = _buffer.AsSpan(_length, width);
        for (var i = width - 1; i >= 0; i--)
        {
            dst[i] = (byte)('0' + value % 10);
            value /= 10;
        }
        _length += width;
    }

    internal static ReadOnlySpan<byte> HexDigits => "0123456789ABCDEF"u8;

    // ---- Capacity ------------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Ensure(int count)
    {
        if (_buffer.Length - _length < count)
            Grow(count);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Grow(int count)
    {
        var required = (long)_length + count;
        var newSize = Math.Max(required, (long)_buffer.Length * 2);
        if (newSize > Array.MaxLength)
            newSize = required <= Array.MaxLength ? Array.MaxLength : throw new OutOfMemoryException("ByteBuffer exceeds the maximum array size.");

        var next = ArrayPool<byte>.Shared.Rent((int)newSize);
        _buffer.AsSpan(0, _length).CopyTo(next);
        ReturnBuffer();
        _buffer = next;
    }

    private void ReturnBuffer()
    {
        if (_buffer.Length > 0)
            ArrayPool<byte>.Shared.Return(_buffer);
    }

    public void Dispose()
    {
        ReturnBuffer();
        _buffer = [];
        _length = 0;
    }
}

/// <summary>Write-only <see cref="Stream"/> over a <see cref="ByteBuffer"/> (for ZLibStream).</summary>
internal sealed class ByteBufferStream(ByteBuffer target) : Stream
{
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => target.Length;
    public override long Position { get => target.Length; set => throw new NotSupportedException(); }

    public override void Write(byte[] buffer, int offset, int count) => target.Write(buffer.AsSpan(offset, count));
    public override void Write(ReadOnlySpan<byte> buffer) => target.Write(buffer);
    public override void WriteByte(byte value) => target.Write(value);
    public override void Flush() { }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
