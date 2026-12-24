namespace BlitzPdf.Samples;

/// <summary>Deterministic PNG images for the scenarios.</summary>
internal static class SampleImages
{
    /// <summary>Logo 64 × 64, RGBA (bottom-right quadrant transparent).</summary>
    public static byte[] Logo() => TestPng.Encode(new TestPng.Spec(6, 8, Size: 64)
    {
        Pixel = q => q switch
        {
            0 => [31, 78, 121, 255],
            1 => [76, 140, 196, 255],
            2 => [150, 190, 225, 255],
            _ => [0, 0, 0, 0],
        },
    });

    /// <summary>"Chart" 256 × 256, RGB without alpha (goes into the PDF without decoding).</summary>
    public static byte[] Figure() => TestPng.Encode(new TestPng.Spec(2, 8, Size: 256)
    {
        Pixel = q => q switch
        {
            0 => [46, 94, 78],
            1 => [120, 170, 150],
            2 => [200, 225, 215],
            _ => [240, 245, 243],
        },
    });
}
