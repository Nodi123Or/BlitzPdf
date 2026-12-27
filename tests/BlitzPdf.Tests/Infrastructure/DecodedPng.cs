using BlitzPdf.Images;
using BlitzPdf.Svg;

namespace BlitzPdf.Tests.Infrastructure;

internal sealed class DecodedPng(byte[] png)
{
    private readonly BlitzPdf.Rendering.DecodedImage _image = BlitzPdf.Rendering.DecodedImage.From(Image.FromBytes(png));

    public (int R, int G, int B) Pixel(int x, int y)
    {
        var pixel = _image.Pixels[y * _image.Width + x];
        return ((int)(pixel & 255), (int)(pixel >> 8 & 255), (int)(pixel >> 16 & 255));
    }
}
