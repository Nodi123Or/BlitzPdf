using System.Buffers.Binary;

namespace BlitzPdf.Images;

/// <summary>The colour profile (ICC) stored in an image file.</summary>
internal static class IccProfile
{
    /// <summary>
    /// The profile if it is usable for an image with <paramref name="components"/> colour components and says something
    /// that the plain colour space does not: null for damaged profiles, other colour spaces and sRGB.
    /// </summary>
    public static byte[]? Check(byte[]? profile, int components)
    {
        if (profile is null || profile.Length < 132 || !profile.AsSpan(36, 4).SequenceEqual("acsp"u8))
            return null;
        var size = BinaryPrimitives.ReadUInt32BigEndian(profile);
        if (size < 132 || size > profile.Length || profile[8] is < 2 or > 4)
            return null;
        var space = profile.AsSpan(16, 4);
        var matches = components switch
        {
            1 => space.SequenceEqual("GRAY"u8),
            3 => space.SequenceEqual("RGB "u8),
            4 => space.SequenceEqual("CMYK"u8),
            _ => false,
        };
        // Input, display, output and colour space profiles are the ones PDF allows.
        var kind = profile.AsSpan(12, 4);
        if (!matches || !(kind.SequenceEqual("scnr"u8) || kind.SequenceEqual("mntr"u8) || kind.SequenceEqual("prtr"u8) || kind.SequenceEqual("spac"u8)))
            return null;
        return IsStandardRgb(profile) ? null : profile;
    }

    /// <summary>The profile calls itself sRGB: readers show device RGB as sRGB, so it would only make the file larger.</summary>
    private static bool IsStandardRgb(ReadOnlySpan<byte> profile)
    {
        var count = BinaryPrimitives.ReadUInt32BigEndian(profile[128..]);
        for (var i = 0; i < count && 132 + 12 * (i + 1) <= profile.Length; i++)
        {
            var entry = profile[(132 + 12 * i)..];
            if (!entry[..4].SequenceEqual("desc"u8))
                continue;
            var offset = BinaryPrimitives.ReadUInt32BigEndian(entry[4..]);
            var length = BinaryPrimitives.ReadUInt32BigEndian(entry[8..]);
            if ((ulong)offset + length > (ulong)profile.Length)
                return false;
            var text = profile.Slice((int)offset, (int)length);
            return text.IndexOf("sRGB"u8) >= 0 || text.IndexOf("s\0R\0G\0B"u8) >= 0;
        }
        return false;
    }
}
