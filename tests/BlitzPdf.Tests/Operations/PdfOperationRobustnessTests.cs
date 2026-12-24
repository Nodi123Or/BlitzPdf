using System.Diagnostics;
using System.Text;

namespace BlitzPdf.Tests.Operations;

/// <summary>Damaged input: every outcome is either a result or a <see cref="PdfOperationException"/>, in bounded time.</summary>
public sealed class PdfOperationRobustnessTests
{
    private static byte[] Mutate(byte[] source, Random random)
    {
        var data = (byte[])source.Clone();
        switch (random.Next(6))
        {
            case 0: // flip some bytes
                for (var i = random.Next(1, 20); i > 0; i--)
                    data[random.Next(data.Length)] = (byte)random.Next(256);
                break;
            case 1: // cut the end
                return data[..random.Next(8, data.Length)];
            case 2: // cut a piece out of the middle
            {
                var start = random.Next(data.Length);
                var length = random.Next(1, Math.Min(400, data.Length - start + 1));
                return [.. data[..start], .. data[(start + length)..]];
            }
            case 3: // overwrite a run with one value
            {
                var start = random.Next(data.Length);
                Array.Fill(data, (byte)random.Next(256), start, random.Next(1, Math.Min(64, data.Length - start + 1)));
                break;
            }
            case 4: // change digits (offsets, lengths, object numbers)
                for (var i = random.Next(1, 30); i > 0; i--)
                {
                    var at = random.Next(data.Length);
                    if (data[at] is >= (byte)'0' and <= (byte)'9')
                        data[at] = (byte)('0' + random.Next(10));
                }
                break;
            default: // swap delimiters
                for (var i = random.Next(1, 30); i > 0; i--)
                {
                    var at = random.Next(data.Length);
                    if ("<>[]()/".Contains((char)data[at]))
                        data[at] = (byte)"<>[]()/ R"[random.Next(9)];
                }
                break;
        }
        return data;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Damaged_files_fail_cleanly(int kind)
    {
        var source = kind switch
        {
            0 => Ops.Pdf(3, bookmarks: true, objectStreams: false),
            1 => Ops.Pdf(3, bookmarks: true, objectStreams: true),
            2 => PdfOperation.Load(Ops.Pdf(3, bookmarks: true)).Encrypt(new EncryptionOptions { Algorithm = EncryptionAlgorithm.Aes128 }).UseObjectStreams(false).ToArray(),
            _ => PdfOperation.Load(Ops.Pdf(3, bookmarks: true)).Linearize().ToArray(),
        };
        var stamp = Ops.Pdf(1, "Stamp");
        var random = new Random(1234 + kind);
        var watch = Stopwatch.StartNew();
        int succeeded = 0, failed = 0;
        for (var round = 0; round < 400; round++)
        {
            var damaged = Mutate(source, random);
            try
            {
                var operation = PdfOperation.Load(damaged);
                if (operation.PageCount > 1)
                    operation.TakePages("z,1");
                operation.OverlayFile(stamp).ToArray();
                operation.Linearize().ToArray();
                PdfOperation.Load(stamp).MergeFile(damaged).UnderlayFile(damaged).UseObjectStreams(false).ToArray();
                succeeded++;
            }
            catch (PdfOperationException)
            {
                failed++;
            }
        }
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(60), $"Took {watch.Elapsed}.");
        // Most damage is survivable (the recovery finds the objects); some is not.
        Assert.True(succeeded > 100, $"Only {succeeded} of {succeeded + failed} survived.");
    }

    [Fact]
    public void Arbitrary_bytes_after_a_header_fail_cleanly()
    {
        var random = new Random(99);
        for (var round = 0; round < 200; round++)
        {
            var junk = new byte[random.Next(0, 3000)];
            random.NextBytes(junk);
            var text = round % 2 == 0
                ? Encoding.Latin1.GetString(junk)
                : string.Concat(Enumerable.Range(0, 200).Select(_ => (string[])["<<", ">>", "[", "]", " 1 0 obj ", " endobj ", "/Type", "/Pages", "/Catalog", " 2 0 R ", "(x", ")", "stream\n", "endstream", " 5 ", "trailer", "/Root", "xref", "startxref", "/Kids", "/Length"]).Select(a => a[random.Next(a.Length)]));
            var data = Encoding.Latin1.GetBytes("%PDF-1.7\n" + text);
            try
            {
                PdfOperation.Load(data).ToArray();
            }
            catch (PdfOperationException)
            {
            }
        }
    }

    [Fact]
    public void Deeply_nested_objects_are_rejected_not_overflowed()
    {
        var pdf = new RawPdf();
        pdf.Object(1, "<</Type/Catalog/Pages 2 0 R/Deep " + new string('[', 100_000) + ">>");
        pdf.Object(2, $"<</Type/Pages/Kids[3 0 R]/Count 1{RawPdf.PageTreeAttributes}>>");
        pdf.Page(3, 2, "Deep");
        Assert.Throws<PdfOperationException>(() => PdfOperation.Load(pdf.Finish()).ToArray());

        // Chains of indirect lengths and references do not recurse without limit.
        var chain = new RawPdf();
        chain.Object(1, "<</Type/Catalog/Pages 2 0 R>>");
        chain.Object(2, $"<</Type/Pages/Kids[3 0 R]/Count 1{RawPdf.PageTreeAttributes}>>");
        chain.Object(3, "<</Type/Page/Parent 2 0 R/Contents 10 0 R>>");
        for (var n = 10; n < 3000; n++)
            chain.Stream(n, "", Encoding.ASCII.GetBytes("BT /F1 24 Tf 72 700 Td (Chain) Tj ET"), $"{n + 1} 0 R");
        chain.Object(3000, "3001 0 R");
        chain.Object(3001, "3000 0 R");
        Assert.Equal(["Chain"], Ops.Texts(PdfOperation.Load(chain.Finish()).ToArray()));
    }
}
