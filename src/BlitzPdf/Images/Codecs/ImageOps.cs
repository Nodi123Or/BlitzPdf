using System.Buffers;
using System.Runtime.InteropServices;

namespace BlitzPdf.Images.Codecs;

/// <summary>Small pixel helpers shared by the codecs (RGBA, 8 bits per channel, straight alpha).</summary>
internal static class ImageOps
{
    /// <summary>Whether every pixel is opaque, and whether every pixel is a shade of gray.</summary>
    public static void Analyze(ReadOnlySpan<byte> rgba, out bool opaque, out bool gray)
    {
        var pixels = MemoryMarshal.Cast<byte, uint>(rgba);
        uint alphaAnd = 0xFFFFFFFFu;
        gray = true;
        var i = 0;
        for (; i < pixels.Length && gray; i++)
        {
            var p = pixels[i];
            alphaAnd &= p;
            // Memory order R, G, B, A: gray when the first three bytes are equal.
            var r = (byte)p;
            gray = r == (byte)(p >> 8) && r == (byte)(p >> 16);
            if (!BitConverter.IsLittleEndian)
                gray = (byte)(p >> 24) == (byte)(p >> 16) && (byte)(p >> 16) == (byte)(p >> 8);
        }
        for (; i < pixels.Length; i++)
            alphaAnd &= pixels[i];
        var alphaMask = BitConverter.IsLittleEndian ? 0xFF000000u : 0x000000FFu;
        opaque = (alphaAnd & alphaMask) == alphaMask;
    }

    /// <summary>RGBA row → 1 (gray), 2 (gray + alpha), 3 (RGB) or 4 (RGBA) channels.</summary>
    public static void Pack(ReadOnlySpan<byte> rgba, Span<byte> destination, int channels)
    {
        var count = rgba.Length / 4;
        switch (channels)
        {
            case 1:
                for (var i = 0; i < count; i++)
                    destination[i] = rgba[i * 4];
                break;
            case 2:
                for (var i = 0; i < count; i++)
                {
                    destination[i * 2] = rgba[i * 4];
                    destination[i * 2 + 1] = rgba[i * 4 + 3];
                }
                break;
            case 3:
                for (int i = 0, s = 0, d = 0; i < count; i++, s += 4, d += 3)
                {
                    destination[d] = rgba[s];
                    destination[d + 1] = rgba[s + 1];
                    destination[d + 2] = rgba[s + 2];
                }
                break;
            default:
                rgba.CopyTo(destination);
                break;
        }
    }

    /// <summary>The image over a white background (alpha becomes 255).</summary>
    public static void CompositeOverWhite(ReadOnlySpan<byte> rgba, Span<byte> destination)
    {
        for (var i = 0; i + 3 < rgba.Length; i += 4)
        {
            int a = rgba[i + 3];
            if (a == 255)
            {
                rgba.Slice(i, 4).CopyTo(destination.Slice(i, 4));
                continue;
            }
            var white = 255 * (255 - a);
            destination[i] = (byte)((rgba[i] * a + white + 127) / 255);
            destination[i + 1] = (byte)((rgba[i + 1] * a + white + 127) / 255);
            destination[i + 2] = (byte)((rgba[i + 2] * a + white + 127) / 255);
            destination[i + 3] = 255;
        }
    }

    /// <summary>
    /// Applies an EXIF orientation (1–8) so that the result is the image as it should be displayed.
    /// Orientations 5–8 swap width and height.
    /// </summary>
    public static byte[] ApplyOrientation(byte[] rgba, ref int width, ref int height, int orientation)
    {
        if (orientation is < 2 or > 8)
            return rgba;
        int w = width, h = height;
        var swap = orientation >= 5;
        var nw = swap ? h : w;
        var nh = swap ? w : h;
        var source = MemoryMarshal.Cast<byte, uint>(rgba.AsSpan(0, w * h * 4));
        var result = new byte[w * h * 4];
        var target = MemoryMarshal.Cast<byte, uint>(result.AsSpan());
        for (var y = 0; y < nh; y++)
        {
            var row = target.Slice(y * nw, nw);
            switch (orientation)
            {
                case 2:
                    for (var x = 0; x < nw; x++)
                        row[x] = source[y * w + (w - 1 - x)];
                    break;
                case 3:
                    for (var x = 0; x < nw; x++)
                        row[x] = source[(h - 1 - y) * w + (w - 1 - x)];
                    break;
                case 4:
                    source.Slice((h - 1 - y) * w, w).CopyTo(row);
                    break;
                case 5:
                    for (var x = 0; x < nw; x++)
                        row[x] = source[x * w + y];
                    break;
                case 6:
                    for (var x = 0; x < nw; x++)
                        row[x] = source[(h - 1 - x) * w + y];
                    break;
                case 7:
                    for (var x = 0; x < nw; x++)
                        row[x] = source[(h - 1 - x) * w + (w - 1 - y)];
                    break;
                default:
                    for (var x = 0; x < nw; x++)
                        row[x] = source[x * w + (w - 1 - y)];
                    break;
            }
        }
        width = nw;
        height = nh;
        return result;
    }
}

/// <summary>
/// Resampling of RGBA images: an area average (box filter) along an axis that shrinks, a Catmull-Rom bicubic filter
/// along an axis that grows. Images with transparency are filtered with premultiplied alpha, so the color of
/// transparent pixels does not bleed into visible ones.
/// </summary>
internal static class ImageResampler
{
    private const int WeightBits = 14;
    private const int One = 1 << WeightBits;

    public static byte[] Resize(ReadOnlySpan<byte> rgba, int width, int height, int newWidth, int newHeight)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(newWidth, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(newHeight, 1);
        var sourceLength = checked(width * height * 4);
        if (rgba.Length < sourceLength)
            throw new ArgumentException("The pixel buffer is smaller than width × height × 4 bytes.", nameof(rgba));
        rgba = rgba[..sourceLength];
        var result = new byte[checked(newWidth * newHeight * 4)];
        if (newWidth == width && newHeight == height)
        {
            rgba.CopyTo(result);
            return result;
        }

        ImageOps.Analyze(rgba, out var opaque, out _);
        var pool = ArrayPool<byte>.Shared;
        byte[]? premultiplied = null;
        var intermediate = pool.Rent(checked(newWidth * height * 4));
        try
        {
            if (!opaque)
            {
                premultiplied = pool.Rent(sourceLength);
                Premultiply(rgba, premultiplied);
                rgba = premultiplied.AsSpan(0, sourceLength);
            }

            // Horizontal pass: width → newWidth for every source row.
            var horizontal = new Kernel(width, newWidth);
            for (var y = 0; y < height; y++)
                horizontal.ApplyRow(rgba.Slice(y * width * 4, width * 4), intermediate.AsSpan(y * newWidth * 4, newWidth * 4));

            // Vertical pass: weighted sums of whole rows.
            var vertical = new Kernel(height, newHeight);
            var sums = ArrayPool<int>.Shared.Rent(newWidth * 4);
            try
            {
                var rowLength = newWidth * 4;
                for (var y = 0; y < newHeight; y++)
                {
                    var acc = sums.AsSpan(0, rowLength);
                    acc.Fill(One / 2);
                    vertical.GetTaps(y, out var first, out var weights);
                    for (var t = 0; t < weights.Length; t++)
                    {
                        var weight = weights[t];
                        if (weight == 0)
                            continue;
                        var row = intermediate.AsSpan((first + t) * rowLength, rowLength);
                        for (var i = 0; i < row.Length; i++)
                            acc[i] += row[i] * weight;
                    }
                    var target = result.AsSpan(y * rowLength, rowLength);
                    for (var i = 0; i < target.Length; i++)
                    {
                        var v = acc[i] >> WeightBits;
                        target[i] = (uint)v <= 255 ? (byte)v : v < 0 ? (byte)0 : (byte)255;
                    }
                }
            }
            finally
            {
                ArrayPool<int>.Shared.Return(sums);
            }

            if (!opaque)
                Unpremultiply(result);
            return result;
        }
        finally
        {
            pool.Return(intermediate);
            if (premultiplied is not null)
                pool.Return(premultiplied);
        }
    }

    private static void Premultiply(ReadOnlySpan<byte> rgba, Span<byte> destination)
    {
        for (var i = 0; i + 3 < rgba.Length; i += 4)
        {
            int a = rgba[i + 3];
            destination[i] = (byte)((rgba[i] * a + 127) / 255);
            destination[i + 1] = (byte)((rgba[i + 1] * a + 127) / 255);
            destination[i + 2] = (byte)((rgba[i + 2] * a + 127) / 255);
            destination[i + 3] = (byte)a;
        }
    }

    private static void Unpremultiply(Span<byte> rgba)
    {
        for (var i = 0; i + 3 < rgba.Length; i += 4)
        {
            int a = rgba[i + 3];
            if (a == 255)
                continue;
            if (a == 0)
            {
                rgba[i] = rgba[i + 1] = rgba[i + 2] = 0;
                continue;
            }
            rgba[i] = (byte)Math.Min(255, (rgba[i] * 255 + a / 2) / a);
            rgba[i + 1] = (byte)Math.Min(255, (rgba[i + 1] * 255 + a / 2) / a);
            rgba[i + 2] = (byte)Math.Min(255, (rgba[i + 2] * 255 + a / 2) / a);
        }
    }

    /// <summary>Filter taps along one axis: for every output position a first input index and fixed-point weights that sum to one.</summary>
    private readonly struct Kernel
    {
        private readonly int[] _first;
        private readonly int[] _weights;
        private readonly int _taps;

        public Kernel(int size, int newSize)
        {
            _first = new int[newSize];
            var scale = (double)size / newSize;
            if (newSize < size)
            {
                // Area average: output pixel i covers [i * scale, (i + 1) * scale) of the input.
                _taps = (int)Math.Ceiling(scale) + 1;
                _weights = new int[newSize * _taps];
                Span<double> w = _taps <= 256 ? stackalloc double[_taps] : new double[_taps];
                for (var i = 0; i < newSize; i++)
                {
                    var from = i * scale;
                    var to = Math.Min(size, (i + 1) * scale);
                    var first = Math.Min((int)from, size - 1);
                    w.Clear();
                    for (var t = 0; t < _taps; t++)
                    {
                        var lo = Math.Max(from, first + t);
                        var hi = Math.Min(to, first + t + 1);
                        if (hi > lo)
                            w[t] = hi - lo;
                    }
                    Store(i, first, w, size);
                }
            }
            else if (newSize == size)
            {
                _taps = 1;
                _weights = new int[newSize];
                for (var i = 0; i < newSize; i++)
                {
                    _first[i] = i;
                    _weights[i] = One;
                }
            }
            else
            {
                // Catmull-Rom over the four nearest input pixels; pixel centers are aligned.
                _taps = 4;
                _weights = new int[newSize * 4];
                Span<double> w = stackalloc double[4];
                for (var i = 0; i < newSize; i++)
                {
                    var center = (i + 0.5) * scale - 0.5;
                    var floor = Math.Floor(center);
                    var f = center - floor;
                    w[0] = ((-0.5 * f + 1.0) * f - 0.5) * f;
                    w[1] = (1.5 * f - 2.5) * f * f + 1.0;
                    w[2] = ((-1.5 * f + 2.0) * f + 0.5) * f;
                    w[3] = (0.5 * f - 0.5) * f * f;
                    Store(i, (int)floor - 1, w, size);
                }
            }
        }

        /// <summary>Stores normalized fixed-point weights; taps outside the image are folded onto the edge pixels.</summary>
        private void Store(int index, int first, Span<double> w, int size)
        {
            var taps = _taps;
            // Fold taps beyond the edges onto the nearest valid pixel.
            var clampedFirst = Math.Clamp(first, 0, Math.Max(0, size - taps));
            Span<double> folded = taps <= 256 ? stackalloc double[taps] : new double[taps];
            folded.Clear();
            double total = 0;
            for (var t = 0; t < taps; t++)
            {
                var source = Math.Clamp(first + t, 0, size - 1);
                var slot = Math.Clamp(source - clampedFirst, 0, taps - 1);
                folded[slot] += w[t];
                total += w[t];
            }

            var weights = _weights.AsSpan(index * taps, taps);
            var sum = 0;
            var largest = 0;
            for (var t = 0; t < taps; t++)
            {
                weights[t] = (int)Math.Round(folded[t] / total * One);
                sum += weights[t];
                if (Math.Abs(weights[t]) > Math.Abs(weights[largest]))
                    largest = t;
            }
            weights[largest] += One - sum; // the weights sum to exactly one
            _first[index] = clampedFirst;
        }

        public void GetTaps(int index, out int first, out ReadOnlySpan<int> weights)
        {
            first = _first[index];
            weights = _weights.AsSpan(index * _taps, _taps);
        }

        public void ApplyRow(ReadOnlySpan<byte> source, Span<byte> destination)
        {
            var taps = _taps;
            var count = _first.Length;
            var sourcePixels = source.Length / 4;
            for (var i = 0; i < count; i++)
            {
                var weights = _weights.AsSpan(i * taps, taps);
                var s = _first[i] * 4;
                int r = One / 2, g = One / 2, b = One / 2, a = One / 2;
                for (var t = 0; t < weights.Length; t++, s += 4)
                {
                    var weight = weights[t];
                    if (weight == 0)
                        continue;
                    if (s >= sourcePixels * 4)
                        break;
                    r += source[s] * weight;
                    g += source[s + 1] * weight;
                    b += source[s + 2] * weight;
                    a += source[s + 3] * weight;
                }
                var d = i * 4;
                destination[d] = Clamp(r >> WeightBits);
                destination[d + 1] = Clamp(g >> WeightBits);
                destination[d + 2] = Clamp(b >> WeightBits);
                destination[d + 3] = Clamp(a >> WeightBits);
            }
        }

        private static byte Clamp(int v) => (uint)v <= 255 ? (byte)v : v < 0 ? (byte)0 : (byte)255;
    }
}
