using System.Buffers.Binary;

namespace BlitzPdf.Images.Codecs;

/// <summary>
/// WebP container (RIFF): simple lossy (<c>VP8 </c>), simple lossless (<c>VP8L</c>) and extended (<c>VP8X</c>) files
/// with an <c>ALPH</c> chunk. Of an animated file the first frame is decoded and placed on the transparent canvas.
/// </summary>
internal static class WebpDecoder
{
    private const uint Vp8 = 0x20385056, Vp8L = 0x4C385056, Vp8X = 0x58385056, Alph = 0x48504C41, Anmf = 0x464D4E41;

    public static bool IsWebp(ReadOnlySpan<byte> data) =>
        data.Length >= 16 && data[..4].SequenceEqual("RIFF"u8) && data.Slice(8, 4).SequenceEqual("WEBP"u8);

    private static ImageFormatException Error(string message) => new("WebP: " + message);

    /// <summary>The first chunk at or after <paramref name="pos"/>; false at the end of the data.</summary>
    private static bool NextChunk(ReadOnlySpan<byte> data, scoped ref int pos, out uint fourCc, out ReadOnlySpan<byte> payload)
    {
        fourCc = 0;
        payload = default;
        if (pos + 8 > data.Length)
            return false;
        fourCc = BinaryPrimitives.ReadUInt32LittleEndian(data[pos..]);
        var size = BinaryPrimitives.ReadUInt32LittleEndian(data[(pos + 4)..]);
        var available = data.Length - pos - 8;
        if (size > (uint)available)
        {
            // Tolerate a missing padding byte or a slightly short last chunk; anything else is truncation.
            if (available <= 0)
                return false;
            size = (uint)available;
        }
        payload = data.Slice(pos + 8, (int)size);
        pos += 8 + (int)size + (int)(size & 1);
        return true;
    }

    /// <summary>Canvas size from the headers, without decoding.</summary>
    public static (int Width, int Height) ReadSize(ReadOnlySpan<byte> data)
    {
        if (!IsWebp(data))
            throw Error("not a WebP file.");
        var pos = 12;
        while (NextChunk(data, ref pos, out var fourCc, out var payload))
        {
            switch (fourCc)
            {
                case Vp8X when payload.Length >= 10:
                    return (1 + (payload[4] | (payload[5] << 8) | (payload[6] << 16)), 1 + (payload[7] | (payload[8] << 8) | (payload[9] << 16)));
                case Vp8 when Vp8Decoder.TryReadSize(payload, out var w, out var h):
                    return (w, h);
                case Vp8L when Vp8LDecoder.TryReadHeader(payload, out var w, out var h, out _):
                    return (w, h);
                case Vp8 or Vp8L or Vp8X:
                    throw Error("invalid image header.");
            }
        }
        throw Error("no image data.");
    }

    /// <summary>The colour profile of an extended file, or null.</summary>
    public static byte[]? ColorProfile(ReadOnlySpan<byte> data)
    {
        var pos = 12;
        while (NextChunk(data, ref pos, out var fourCc, out var payload))
            if (fourCc == 0x50434349) // "ICCP"
                return payload.ToArray();
        return null;
    }

    /// <summary>Decodes to RGBA with straight alpha.</summary>
    public static byte[] Decode(ReadOnlySpan<byte> data, out int width, out int height)
    {
        if (!IsWebp(data))
            throw Error("not a WebP file.");
        var riffSize = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        if (riffSize + 8 < (uint)data.Length)
            data = data[..(int)(riffSize + 8)];

        var pos = 12;
        var canvasWidth = 0;
        var canvasHeight = 0;
        ReadOnlySpan<byte> alpha = default;
        while (NextChunk(data, ref pos, out var fourCc, out var payload))
        {
            switch (fourCc)
            {
                case Vp8X:
                    if (payload.Length < 10)
                        throw Error("invalid VP8X chunk.");
                    canvasWidth = 1 + (payload[4] | (payload[5] << 8) | (payload[6] << 16));
                    canvasHeight = 1 + (payload[7] | (payload[8] << 8) | (payload[9] << 16));
                    break;
                case Alph:
                    alpha = payload;
                    break;
                case Vp8 or Vp8L:
                {
                    var frame = DecodeFrame(fourCc, payload, alpha, out width, out height);
                    return frame;
                }
                case Anmf:
                    return DecodeAnimationFrame(payload, canvasWidth, canvasHeight, out width, out height);
            }
        }
        throw Error("no image data.");
    }

    private static byte[] DecodeAnimationFrame(ReadOnlySpan<byte> payload, int canvasWidth, int canvasHeight, out int width, out int height)
    {
        if (payload.Length < 16 || canvasWidth <= 0 || canvasHeight <= 0)
            throw Error("invalid animation frame.");
        var offsetX = 2 * (payload[0] | (payload[1] << 8) | (payload[2] << 16));
        var offsetY = 2 * (payload[3] | (payload[4] << 8) | (payload[5] << 16));

        var pos = 16;
        ReadOnlySpan<byte> alpha = default;
        while (NextChunk(payload, ref pos, out var fourCc, out var chunk))
        {
            if (fourCc == Alph)
            {
                alpha = chunk;
            }
            else if (fourCc is Vp8 or Vp8L)
            {
                var frame = DecodeFrame(fourCc, chunk, alpha, out var frameWidth, out var frameHeight);
                width = canvasWidth;
                height = canvasHeight;
                if (offsetX == 0 && offsetY == 0 && frameWidth == canvasWidth && frameHeight == canvasHeight)
                    return frame;
                if (offsetX + frameWidth > canvasWidth || offsetY + frameHeight > canvasHeight)
                    throw Error("the animation frame lies outside the canvas.");
                ResourceLimits.CheckImage("WebP", canvasWidth, canvasHeight);
                var canvas = new byte[checked(canvasWidth * canvasHeight * 4)];
                for (var y = 0; y < frameHeight; y++)
                    frame.AsSpan(y * frameWidth * 4, frameWidth * 4).CopyTo(canvas.AsSpan(((offsetY + y) * canvasWidth + offsetX) * 4));
                return canvas;
            }
        }
        throw Error("animation frame without image data.");
    }

    private static byte[] DecodeFrame(uint fourCc, ReadOnlySpan<byte> payload, ReadOnlySpan<byte> alphaChunk, out int width, out int height)
    {
        if (fourCc == Vp8L)
        {
            if (!Vp8LDecoder.TryReadHeader(payload, out width, out height, out _))
                throw Error("invalid VP8L header.");
            ResourceLimits.CheckImage("WebP", width, height);
            var rgba = new byte[checked(width * height * 4)];
            Vp8LDecoder.Decode(payload, rgba, width, height);
            return rgba;
        }
        else
        {
            if (!Vp8Decoder.TryReadSize(payload, out width, out height))
                throw Error("invalid VP8 header.");
            ResourceLimits.CheckImage("WebP", width, height);
            var rgba = new byte[checked(width * height * 4)];
            Vp8Decoder.Decode(payload, rgba, width, height);
            if (!alphaChunk.IsEmpty)
                ApplyAlpha(alphaChunk, rgba, width, height);
            return rgba;
        }
    }

    /// <summary>Decodes an ALPH chunk (raw or VP8L-compressed, optionally filtered) into the alpha bytes of <paramref name="rgba"/>.</summary>
    private static void ApplyAlpha(ReadOnlySpan<byte> chunk, byte[] rgba, int width, int height)
    {
        var header = chunk[0];
        var compression = header & 3;
        var filter = (header >> 2) & 3;
        if (compression > 1)
            throw Error("unknown alpha compression.");

        var count = width * height;
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(count);
        try
        {
            var plane = buffer.AsSpan(0, count);
            if (compression == 0)
            {
                if (chunk.Length - 1 < count)
                    throw Error("truncated alpha data.");
                chunk.Slice(1, count).CopyTo(plane);
            }
            else
            {
                Vp8LDecoder.DecodeAlphaPlane(chunk[1..], width, height, plane);
            }

            if (filter != 0)
                Unfilter(plane, width, height, filter);

            for (var i = 0; i < count; i++)
                rgba[i * 4 + 3] = plane[i];
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Inverse of the alpha prediction filters: 1 horizontal, 2 vertical, 3 gradient.</summary>
    internal static void Unfilter(Span<byte> plane, int width, int height, int filter)
    {
        // First row: always predicted from the left, starting at zero.
        byte pred = 0;
        for (var x = 0; x < width; x++)
        {
            pred = (byte)(pred + plane[x]);
            plane[x] = pred;
        }

        for (var y = 1; y < height; y++)
        {
            var row = plane.Slice(y * width, width);
            var prev = plane.Slice((y - 1) * width, width);
            switch (filter)
            {
                case 1:
                    pred = prev[0];
                    for (var x = 0; x < width; x++)
                    {
                        pred = (byte)(pred + row[x]);
                        row[x] = pred;
                    }
                    break;
                case 2:
                    for (var x = 0; x < width; x++)
                        row[x] = (byte)(prev[x] + row[x]);
                    break;
                default:
                {
                    int top = prev[0], topLeft = top, left = top;
                    for (var x = 0; x < width; x++)
                    {
                        top = prev[x];
                        left = (byte)(row[x] + Math.Clamp(left + top - topLeft, 0, 255));
                        topLeft = top;
                        row[x] = (byte)left;
                    }
                    break;
                }
            }
        }
    }
}
