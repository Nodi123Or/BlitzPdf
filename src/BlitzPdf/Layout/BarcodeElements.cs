using BlitzPdf.Barcodes;

namespace BlitzPdf.Layout;

/// <summary>
/// QR code as a vector drawing: the largest square that fits (with a quiet zone of 4 modules).
/// Dark modules in a row are merged into one rectangle; everything goes into one path and one fill,
/// so viewers show no light seams between adjacent modules.
/// </summary>
internal sealed class QrCodeElement(QrCode code, Color color, int quietZone = 4) : Element
{
    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        var side = Side(width, height);
        return side > 0 ? SpacePlan.Full(side, side) : SpacePlan.Wrap;
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        var side = Side(width, height);
        var module = side / (code.Size + 2 * quietZone);
        var canvas = context.Canvas;
        canvas.SetFillColor(color);
        for (var row = 0; row < code.Size; row++)
        {
            var col = 0;
            while (col < code.Size)
            {
                if (!code[col, row])
                {
                    col++;
                    continue;
                }
                var start = col;
                while (col < code.Size && code[col, row])
                    col++;
                canvas.Rectangle(x + (quietZone + start) * module, y + (quietZone + row) * module, (col - start) * module, module);
            }
        }
        canvas.Fill();
        MarkDrawn();
    }

    public override void Reset() => ResetDrawn();

    private static double Side(double width, double height) => double.IsInfinity(height) ? width : Math.Min(width, height);
}

/// <summary>Linear barcode: full width, height = width × <paramref name="aspect"/> (or less if there is no room).</summary>
internal sealed class LinearBarcodeElement(LinearBarcode code, Color color, double aspect) : Element
{
    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        var h = Height(width, height);
        return width > 0 && h > 0 ? SpacePlan.Full(width, h) : SpacePlan.Wrap;
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        var h = Height(width, height);
        var module = width / code.TotalModules;
        var canvas = context.Canvas;
        canvas.SetFillColor(color);
        var modules = code.Modules;
        var i = 0;
        while (i < modules.Count)
        {
            if (!modules[i])
            {
                i++;
                continue;
            }
            var start = i;
            while (i < modules.Count && modules[i])
                i++;
            canvas.Rectangle(x + (code.QuietZoneLeft + start) * module, y, (i - start) * module, h);
        }
        canvas.Fill();
        MarkDrawn();
    }

    public override void Reset() => ResetDrawn();

    private double Height(double width, double height) => Math.Min(width * aspect, height);
}

/// <summary>Barcode with text below: the text is measured first, the bars get the remaining height.</summary>
internal sealed class LabeledBarcodeElement(LinearBarcodeElement bars, TextElement text, double aspect, double gap) : Element
{
    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        var (barsHeight, textHeight) = Split(page, width, height);
        return barsHeight > 0 ? SpacePlan.Full(width, barsHeight + gap + textHeight) : SpacePlan.Wrap;
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        var (barsHeight, textHeight) = Split(context.Page, width, height);
        bars.Draw(context, x, y, width, barsHeight);
        text.Draw(context, x, y + barsHeight + gap, width, textHeight);
        MarkDrawn();
    }

    public override void Reset()
    {
        bars.Reset();
        text.Reset();
        ResetDrawn();
    }

    private (double Bars, double Text) Split(PageContext page, double width, double height)
    {
        var plan = text.Measure(page, width, double.PositiveInfinity);
        var barsHeight = Math.Min(width * aspect, height - gap - plan.Height);
        return (barsHeight, plan.Height);
    }
}
