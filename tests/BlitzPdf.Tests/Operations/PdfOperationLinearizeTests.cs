using System.Text.RegularExpressions;
using BlitzPdf.Operations;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Operations;

/// <summary>
/// Linearized output. The structure is checked here against ISO 32000-1 Annex F by an independent reading of the
/// file; the same files also pass "qpdf --check-linearization" (checked by hand, qpdf is not part of the tests).
/// </summary>
public sealed partial class PdfOperationLinearizeTests
{
    [GeneratedRegex(@"^%PDF-1\.\d\n%[^\n]*\n(\d+) 0 obj\n<</Linearized 1/L (\d+)/H\[(\d+) (\d+)\]/O (\d+)/E (\d+)/N (\d+)/T (\d+)>> *\nendobj\n")]
    private static partial Regex Parameters();

    private sealed class BitReader(byte[] data, int position)
    {
        private int _bit = position * 8;

        public long Read(int bits)
        {
            long value = 0;
            for (var i = 0; i < bits; i++, _bit++)
                value = value << 1 | (uint)(data[_bit >> 3] >> (7 - (_bit & 7)) & 1);
            return value;
        }

        public void Align() => _bit = (_bit + 7) & ~7;
    }

    /// <summary>Checks the linearization of an unencrypted file.</summary>
    private static void Verify(byte[] pdf, int pages)
    {
        var text = Ops.Latin1(pdf);
        var m = Parameters().Match(text);
        Assert.True(m.Success, "No linearization parameter dictionary at the start: " + text[..Math.Min(200, text.Length)]);
        long Group(int i) => long.Parse(m.Groups[i].Value);
        var linNumber = (int)Group(1);
        long fileLength = Group(2), hintOffset = Group(3), hintLength = Group(4), endOfFirstPage = Group(6), mainEntry = Group(8);
        var firstPageObject = (int)Group(5);
        Assert.True(m.Length <= 1024);
        Assert.Equal(pdf.Length, fileLength);
        Assert.Equal(pages, Group(7));

        // The first-page cross-reference section follows directly.
        var firstXref = m.Length;
        var first = Regex.Match(text[firstXref..], @"^xref\n(\d+) (\d+)\n((?:\d{10} 00000 n \n)+)trailer\n<<(.*?)>>\nstartxref\n0\n%%EOF\n", RegexOptions.Singleline);
        Assert.True(first.Success, "No first-page cross-reference section.");
        var mainCount = int.Parse(first.Groups[1].Value);
        var firstCount = int.Parse(first.Groups[2].Value);
        Assert.Equal(linNumber, mainCount);
        var offsets = new Dictionary<int, long>();
        for (var i = 0; i < firstCount; i++)
            offsets[mainCount + i] = long.Parse(first.Groups[3].Value.AsSpan(i * 20, 10));
        var trailer = first.Groups[4].Value;
        Assert.Contains($"/Size {mainCount + firstCount}", trailer);
        var mainXref = long.Parse(Regex.Match(trailer, @"/Prev (\d+)").Groups[1].Value);

        // The main table at the end.
        var main = Regex.Match(text[(int)mainXref..], @"^xref\n0 (\d+)\n0000000000 65535 f \n((?:\d{10} 00000 n \n)*)trailer\n<</Size (\d+)>>\nstartxref\n(\d+)\n%%EOF\n$");
        Assert.True(main.Success, "No main cross-reference table at /Prev.");
        Assert.Equal(mainCount, int.Parse(main.Groups[1].Value));
        Assert.Equal(mainCount, int.Parse(main.Groups[3].Value));
        Assert.Equal(firstXref, long.Parse(main.Groups[4].Value));
        Assert.Equal(mainXref + $"xref\n0 {mainCount}".Length, mainEntry);
        for (var n = 1; n < mainCount; n++)
            offsets[n] = long.Parse(main.Groups[2].Value.AsSpan((n - 1) * 20, 10));

        // Every entry points to its object.
        foreach (var (n, at) in offsets)
            Assert.StartsWith($"{n} 0 obj\n", text[(int)at..Math.Min(text.Length, (int)at + 30)]);
        Assert.Equal(0, offsets[linNumber] - text.IndexOf($"{linNumber} 0 obj", StringComparison.Ordinal));

        // First half: parameters, catalog…, hint stream, first page. Second half: everything in the main table.
        var hintNumber = offsets.Single(o => o.Value == hintOffset).Key;
        Assert.Matches(@"^\d+ 0 obj\n<</S \d+(/O \d+)?/Length \d+>>\nstream\n", text[(int)hintOffset..]);
        Assert.EndsWith("\nendstream\nendobj\n", text[(int)hintOffset..(int)(hintOffset + hintLength)]);
        var firstPageOffset = offsets[firstPageObject];
        Assert.Equal(hintOffset + hintLength, firstPageOffset);
        Assert.Matches(@"^\d+ 0 obj\n<<.*?/Type/Page\b", text[(int)firstPageOffset..]);
        Assert.Equal(endOfFirstPage, offsets.Where(o => o.Key < mainCount).Min(o => o.Value));
        Assert.All(offsets.Where(o => o.Key >= mainCount), o => Assert.True(o.Value < endOfFirstPage));
        Assert.All(offsets.Where(o => o.Key > hintNumber), o => Assert.True(o.Value >= firstPageOffset));
        var catalog = int.Parse(Regex.Match(trailer, @"/Root (\d+) 0 R").Groups[1].Value);
        Assert.InRange(offsets[catalog], firstXref + first.Length, hintOffset - 1);

        // The hint tables.
        var hint = Regex.Match(text[(int)hintOffset..], @"^\d+ 0 obj\n<</S (\d+)(?:/O (\d+))?/Length (\d+)>>\nstream\n");
        var data = pdf.AsSpan((int)hintOffset + hint.Length, int.Parse(hint.Groups[3].Value)).ToArray();
        var sharedTable = int.Parse(hint.Groups[1].Value);
        long Actual(long location) => location >= hintOffset ? location + hintLength : location; // hint locations skip the hint stream

        var r = new BitReader(data, 0);
        var minObjects = r.Read(32);
        Assert.Equal(firstPageOffset, Actual(r.Read(32)));
        var bitsObjects = (int)r.Read(16);
        var minLength = r.Read(32);
        var bitsLength = (int)r.Read(16);
        r.Read(32);
        var bitsContentOffset = (int)r.Read(16);
        r.Read(32);
        var bitsContentLength = (int)r.Read(16);
        var bitsShared = (int)r.Read(16);
        var bitsSharedId = (int)r.Read(16);
        var bitsNumerator = (int)r.Read(16);
        r.Read(16);
        var objects = new long[pages];
        var lengths = new long[pages];
        var shared = new long[pages];
        for (var i = 0; i < pages; i++)
            objects[i] = minObjects + r.Read(bitsObjects);
        r.Align();
        for (var i = 0; i < pages; i++)
            lengths[i] = minLength + r.Read(bitsLength);
        r.Align();
        for (var i = 0; i < pages; i++)
            shared[i] = r.Read(bitsShared);
        r.Align();
        var sharedIds = new List<long>[pages];
        for (var i = 0; i < pages; i++)
        {
            sharedIds[i] = [];
            for (var k = 0; k < shared[i]; k++)
                sharedIds[i].Add(r.Read(bitsSharedId));
        }
        r.Align();
        Assert.Equal(0, bitsNumerator + bitsContentOffset);
        Assert.Equal(bitsLength, bitsContentLength);

        // Page 1 is the first-page section; the other pages follow each other from the end of the first page.
        Assert.Equal(0, shared[0]);
        Assert.Equal(endOfFirstPage - firstPageOffset, lengths[0]);
        Assert.Equal(mainCount + firstCount - firstPageObject, objects[0]);
        var number = 1;
        var offset = endOfFirstPage;
        for (var i = 1; i < pages; i++)
        {
            Assert.Equal(offset, offsets[number]);
            Assert.Matches(@"^\d+ 0 obj\n<<.*?/Type/Page\b", text[(int)offset..]);
            number += (int)objects[i];
            offset += lengths[i];
        }
        if (number < mainCount)
            Assert.Equal(offset, offsets[number]); // the first object after the pages

        // Shared objects: the objects of the first page, then the shared object section.
        var s = new BitReader(data, sharedTable);
        var firstSharedObject = (int)s.Read(32);
        var firstSharedLocation = s.Read(32);
        var firstPageEntries = s.Read(32);
        var entries = s.Read(32);
        Assert.Equal(0, s.Read(16));
        var minGroup = s.Read(32);
        var bitsGroup = (int)s.Read(16);
        Assert.Equal(objects[0], firstPageEntries);
        var groups = new long[entries];
        for (var i = 0; i < entries; i++)
            groups[i] = minGroup + s.Read(bitsGroup);
        Assert.Equal(lengths[0], groups.Take((int)firstPageEntries).Sum());
        if (entries > firstPageEntries)
        {
            Assert.Equal(number, firstSharedObject); // right after the last page
            Assert.Equal(offsets[firstSharedObject], Actual(firstSharedLocation));
            var at = offsets[firstSharedObject];
            for (var i = (int)firstPageEntries; i < entries; i++)
            {
                Assert.Equal(at, offsets[firstSharedObject + i - (int)firstPageEntries]);
                at += groups[i];
            }
        }
        else
            Assert.Equal((0, 0L), (firstSharedObject, firstSharedLocation));
        Assert.All(sharedIds.SelectMany(x => x), id => Assert.InRange(id, 0, entries - 1));

        // Outline table (when the document has an outline): the group starts at the outline root.
        if (hint.Groups[2].Success)
        {
            var o = new BitReader(data, int.Parse(hint.Groups[2].Value));
            var firstOutline = (int)o.Read(32);
            var outlineLocation = Actual(o.Read(32));
            var outlineCount = o.Read(32);
            var outlineLength = o.Read(32);
            Assert.Equal(offsets[firstOutline], outlineLocation);
            Assert.Contains($"/Outlines {firstOutline} 0 R", text);
            Assert.Matches(@"^\d+ 0 obj\n<<.*?/Type/Outlines\b", text[(int)outlineLocation..]);
            // The objects of the group are numbered and stored one after the other.
            var last = offsets[firstOutline + (int)outlineCount - 1];
            var endOfGroup = offsets.Values.Append(endOfFirstPage).Append(mainXref).Where(v => v > last).Min();
            Assert.Equal(endOfGroup - outlineLocation, outlineLength);
            for (var i = 1; i < outlineCount; i++)
                Assert.True(offsets[firstOutline + i] > offsets[firstOutline + i - 1]);
        }
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(12, true)]
    [InlineData(12, false)]
    [InlineData(150, true)]
    public void Linearized_file_follows_annex_f(int pages, bool bookmarks)
    {
        var source = Ops.Pdf(pages, bookmarks: bookmarks);
        var result = PdfOperation.Load(source).Linearize().ToArray();
        Verify(result, pages);
        Assert.Equal(Ops.Texts(source), Ops.Texts(result));
        Assert.Equal(pages, PdfOperation.Load(result).PageCount);
        Assert.DoesNotContain("/ObjStm", Ops.Latin1(result));
        // Linearizing a linearized file gives the same structure again.
        var again = PdfOperation.Load(result).Linearize().ToArray();
        Verify(again, pages);
        Assert.Equal(result.Length, again.Length);
    }

    [Fact]
    public void Linearize_after_other_operations()
    {
        var shared = Ops.Pdf(1, "Stamp");
        var result = PdfOperation.Load(Ops.Pdf(6, bookmarks: true))
            .TakePages("5,2,6")
            .MergeFile(Ops.Pdf(3, "Other"))
            .UnderlayFile(shared, new OverlayOptions { SourcePages = "", RepeatSourcePages = "1" })
            .AddAttachment(new AttachmentOptions { Key = "a.txt", Data = "attachment"u8.ToArray() })
            .ExtendMetadata("<rdf:Description rdf:about=\"\"/>")
            .Linearize()
            .ToArray();
        Verify(result, 6);
        var texts = Ops.Texts(result);
        Assert.Contains("Page 5", texts[0]);
        Assert.Contains("Other 3", texts[5]);
        Assert.All(texts, t => Assert.Contains("Stamp 1", t));
    }

    [Fact]
    public void Outline_outside_the_first_page_section()
    {
        // Without /PageMode /UseOutlines the outline is not needed to show the first page.
        var pdf = new RawPdf();
        pdf.Object(1, "<</Type/Catalog/Pages 2 0 R/Outlines 7 0 R>>");
        pdf.Object(2, $"<</Type/Pages/Kids[3 0 R 5 0 R]/Count 2{RawPdf.PageTreeAttributes}>>");
        pdf.Page(3, 2, "One");
        pdf.Page(5, 2, "Two");
        pdf.Object(7, "<</Type/Outlines/First 8 0 R/Last 8 0 R/Count 1>>");
        pdf.Object(8, "<</Title(Second page)/Parent 7 0 R/Dest[5 0 R/Fit]>>");
        var result = PdfOperation.Load(pdf.Finish()).Linearize().ToArray();
        Verify(result, 2);
        Assert.Equal(["One", "Two"], Ops.Texts(result));
        var text = Ops.Latin1(result);
        var end = long.Parse(Regex.Match(text, @"/E (\d+)").Groups[1].Value);
        Assert.True(text.IndexOf("/Type/Outlines", StringComparison.Ordinal) > end);
    }

    [Fact]
    public void Linearize_can_be_switched_off_again()
    {
        var result = PdfOperation.Load(Ops.Pdf(2)).Linearize().Linearize(false).ToArray();
        Assert.DoesNotContain("/Linearized", Ops.Latin1(result));
        Assert.Contains("/Type/XRef", Ops.Latin1(result));
    }

    [Fact]
    public void Reads_linearized_files_of_qpdf_and_writes_them_linearized()
    {
        foreach (var file in (string[])["qpdf-linearized-objstm.pdf", "qpdf-qdf.pdf"])
        {
            var operation = PdfOperation.LoadFile(TestFiles.Data(Path.Combine("operations", file)));
            Assert.Equal(["Interop 1", "Interop 2"], Ops.Texts(operation.ToArray()));
            var linearized = operation.Linearize().ToArray();
            Verify(linearized, 2);
            Assert.Equal(["Interop 1", "Interop 2"], Ops.Texts(linearized));
        }
    }

    [Fact]
    public void Encrypted_linearized_file_keeps_its_structure()
    {
        var result = PdfOperation.Load(Ops.Pdf(5, bookmarks: true))
            .Encrypt(new EncryptionOptions { UserPassword = "pw" })
            .Linearize()
            .ToArray();
        Assert.Matches(Parameters(), Ops.Latin1(result));
        Assert.Equal(result.Length, long.Parse(Parameters().Match(Ops.Latin1(result)).Groups[2].Value));
        Assert.Equal(Ops.Labels("Page", 1, 2, 3, 4, 5), Ops.Texts(result, "pw"));
        // Decrypted and linearized again, the hint tables can be checked.
        Verify(PdfOperation.Load(result, "pw").Decrypt().Linearize().ToArray(), 5);
    }
}
