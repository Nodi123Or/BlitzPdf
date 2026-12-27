using System.Buffers.Binary;

namespace BlitzPdf.Images;

/// <summary>
/// Reads only the JPEG header (dimensions, components, DPI, Adobe transform). The data itself is
/// embedded without decoding: PDF understands it through <c>/Filter/DCTDecode</c>.
/// </summary>
internal static class JpegReader
{
    public static bool IsJpeg(ReadOnlySpan<byte> data) => data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF;

    public static PdfImageData Read(byte[] data)
    {
        int width = 0, height = 0, components = 0, precision = 0;
        double dpiX = 0, dpiY = 0;
        var adobe = false;
        SortedDictionary<int, byte[]>? profileParts = null;

        var pos = 2;
        while (pos + 4 <= data.Length)
        {
            if (data[pos] != 0xFF)
                throw new ImageFormatException($"JPEG: expected a marker at position {pos}.");
            var marker = data[pos + 1];
            pos += 2;
            if (marker == 0xFF) // fill byte
            {
                pos--;
                continue;
            }
            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7))
                continue; // markers without a length
            if (marker is 0xD9 or 0xDA)
                break; // EOI / start of data: the header has been read

            var length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(pos));
            if (length < 2 || pos + length > data.Length)
                throw new ImageFormatException("JPEG: invalid segment length.");
            var segment = data.AsSpan(pos + 2, length - 2);

            switch (marker)
            {
                // SOF0..SOF15 except DHT (C4), JPG (C8) and DAC (CC)
                case >= 0xC0 and <= 0xCF when marker is not (0xC4 or 0xC8 or 0xCC):
                    if (segment.Length < 6)
                        throw new ImageFormatException("JPEG: invalid SOF segment.");
                    if (marker is 0xC3 or 0xC7 or 0xCB or 0xCF)
                        throw new ImageFormatException("JPEG: lossless JPEG is not supported in PDF.");
                    precision = segment[0];
                    height = BinaryPrimitives.ReadUInt16BigEndian(segment[1..]);
                    width = BinaryPrimitives.ReadUInt16BigEndian(segment[3..]);
                    components = segment[5];
                    break;
                case 0xE0 when segment.Length >= 12 && segment[..5].SequenceEqual("JFIF\0"u8):
                {
                    var unit = segment[7];
                    var x = BinaryPrimitives.ReadUInt16BigEndian(segment[8..]);
                    var y = BinaryPrimitives.ReadUInt16BigEndian(segment[10..]);
                    if (unit == 1) { dpiX = x; dpiY = y; }
                    else if (unit == 2) { dpiX = x * 2.54; dpiY = y * 2.54; }
                    break;
                }
                case 0xE2 when segment.Length > 14 && segment[..12].SequenceEqual("ICC_PROFILE\0"u8):
                    (profileParts ??= [])[segment[12]] = segment[14..].ToArray(); // a large profile is split into numbered parts
                    break;
                case 0xEE when segment.Length >= 12 && segment[..5].SequenceEqual("Adobe"u8):
                    adobe = true;
                    break;
            }
            pos += length;
        }

        if (width == 0 || height == 0)
            throw new ImageFormatException("JPEG: dimensions not found (SOF is missing or DNL is not supported).");
        if (precision != 8)
            throw new ImageFormatException($"JPEG: {precision}-bit samples are not supported.");

        var colorSpace = components switch
        {
            1 => "/DeviceGray",
            3 => "/DeviceRGB",
            4 => "/DeviceCMYK",
            _ => throw new ImageFormatException($"JPEG: {components} components are not supported."),
        };

        var entries = new PdfDictionaryBuilder()
            .Raw("/Filter/DCTDecode/ColorSpace").Raw(colorSpace).Raw("/BitsPerComponent 8");
        // Adobe (Photoshop) CMYK JPEGs are inverted.
        if (components == 4 && adobe)
            entries.Raw("/Decode[1 0 1 0 1 0 1 0]");

        return new PdfImageData
        {
            Format = ImageFormat.Jpeg,
            Width = width,
            Height = height,
            DpiX = dpiX,
            DpiY = dpiY,
            Data = data,
            Entries = entries.ToArray(),
            ColorProfile = IccProfile.Check(profileParts is null ? null : [.. profileParts.Values.SelectMany(part => part)], components),
        };
    }
}
