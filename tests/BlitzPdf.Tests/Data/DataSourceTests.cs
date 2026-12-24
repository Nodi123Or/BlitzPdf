using System.Data;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using BlitzPdf.Data;
using BlitzPdf.Samples;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Data;

/// <summary>
/// The same data from every source (POCO, dictionary, JSON, DataTable, IDataReader, CSV, XLSX) must yield,
/// through <see cref="DataItem"/>, rows identical to TestData/shops.json (the same rows as TestData/shops.xlsx).
/// </summary>
public sealed class DataSourceTests
{
    private static readonly string[] Fields = ["Name", "Website", "Category", "Products", "Note"];

    private static string XlsxPath => Path.Combine(AppContext.BaseDirectory, "TestData", "shops.xlsx");

    private static List<ShopRow> Expected => [.. ShopRow.Load()];

    /// <summary>Reads exclusively through DataItem (the way the template engine works).</summary>
    private static List<ShopRow> ReadShops(DataItem list)
    {
        Assert.Equal(DataKind.List, list.Kind);
        return [.. list.Items.Select(row =>
        {
            Assert.Equal(DataKind.Object, row.Kind);
            return new ShopRow(row["Name"].ToString(), row["Website"].ToString(), row["Category"].ToString(),
                row["Products"].ToString(), row["Note"].ToString());
        })];
    }

    private static TabularData FromXlsx() =>
        XlsxReader.Read(XlsxPath, new XlsxOptions { Trim = true })
            .Rename(("Shop", "Name"), ("Web page", "Website"), ("What they sell", "Products"), ("Remark", "Note"))
            .Where(r => r["Name"] is not null);

    [Fact]
    public void Poco_list() => Assert.Equal(Expected, ReadShops(DataItem.From(Expected)));

    [Fact]
    public void Poco_nested_in_anonymous_root()
    {
        var root = DataItem.From(new { Title = "Shops", Shops = Expected });
        Assert.Equal(DataKind.Object, root.Kind);
        Assert.Equal("Shops", root["title"].ToString());
        Assert.Equal(Expected, ReadShops(root["Shops"]));
        Assert.Equal(Expected.Count, root["Shops"].Count);
    }

    [Fact]
    public void Dictionaries()
    {
        var rows = Expected.Select(s => (IDictionary<string, object?>)new Dictionary<string, object?>
        {
            ["Name"] = s.Name, ["Website"] = s.Website, ["Category"] = s.Category, ["Products"] = s.Products, ["Note"] = s.Note,
        }).ToList();
        Assert.Equal(Expected, ReadShops(DataItem.From(new Dictionary<string, object?> { ["shops"] = rows })["shops"]));
    }

    [Fact]
    public void Json_element()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(TestFiles.Data("shops.json")));
        Assert.Equal(Expected, ReadShops(DataItem.From(doc.RootElement)));
        Assert.Equal(Expected, ReadShops(DataItem.From(doc)));
        Assert.Equal(Expected, ReadShops(DataItem.From(System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(TestFiles.Data("shops.json"))))));
    }

    [Fact]
    public void Json_node_built_in_code()
    {
        var node = new System.Text.Json.Nodes.JsonObject { ["n"] = 42, ["s"] = "x", ["list"] = new System.Text.Json.Nodes.JsonArray(1, 2, 3), ["nil"] = null };
        var root = DataItem.From(node);
        Assert.Equal(DataKind.Object, root.Kind);
        Assert.Equal(42, root["n"].Scalar);
        Assert.Equal("x", root["S"].ToString());
        Assert.Equal(3, root["list"].Count);
        Assert.True(root["nil"].IsNull);
    }

    [Fact]
    public void Data_table_and_data_reader()
    {
        var table = new DataTable();
        foreach (var f in Fields)
            table.Columns.Add(f, typeof(string));
        foreach (var s in Expected)
            table.Rows.Add(s.Name, s.Website, s.Category, s.Products, s.Note);

        Assert.Equal(Expected, ReadShops(DataItem.From(table)));
        Assert.Equal(Expected, ReadShops(DataItem.From(TabularData.FromDataTable(table))));
        using var reader = table.CreateDataReader();
        Assert.Equal(Expected, ReadShops(DataItem.From(TabularData.FromDataReader(reader))));
    }

    [Fact]
    public void Csv_roundtrip()
    {
        var sb = new StringBuilder();
        sb.Append('\uFEFF').AppendJoin(';', Fields).Append("\r\n");
        foreach (var s in Expected)
            sb.AppendJoin(';', new[] { s.Name, s.Website, s.Category, s.Products, s.Note }.Select(Quote)).Append("\r\n");

        var data = CsvReader.ReadText(sb.ToString());
        Assert.Equal(Fields, data.Columns);
        Assert.Equal(Expected, ReadShops(DataItem.From(data)));

        static string Quote(string v) => v.Contains(';') || v.Contains('"') || v.Contains('\n') ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
    }

    [Fact]
    public void Xlsx_matches_the_json_export()
    {
        Assert.Equal(["Shops"], XlsxReader.SheetNames(XlsxPath));
        var data = XlsxReader.Read(XlsxPath);
        Assert.Equal(["Shop", "Web page", "Category", "What they sell", "Remark"], data.Columns);
        Assert.Equal(Expected, ReadShops(DataItem.From(FromXlsx())));
    }

    [Fact]
    public void Xlsx_to_pdf_is_identical_to_pdf_from_json()
    {
        static byte[] Pdf(IEnumerable<DataItem> rows)
        {
            var shops = rows.Select(r => new SampleShop(r["Name"].ToString(), r["Website"].ToString(), r["Category"].ToString(),
                r["Products"].ToString(), r["Note"].ToString())).ToList();
            using var ms = new MemoryStream();
            ShopsDocument.Generate(ms, shops, "shops.xlsx", SampleData.FixedDate);
            return ms.ToArray();
        }

        using var json = JsonDocument.Parse(File.ReadAllText(TestFiles.Data("shops.json")));
        Assert.Equal(Pdf(DataItem.From(json).Items), Pdf(DataItem.From(FromXlsx()).Items));
    }

    [Fact]
    public void Missing_fields_are_null_and_format_scalars()
    {
        var item = DataItem.From(new { Price = 1234.5m, Date = new DateTime(2026, 1, 15), Count = 3, Nothing = (string?)null });
        Assert.True(item["Missing"].IsNull);
        Assert.True(item["Nothing"].IsNull);
        Assert.Equal("", item["Missing"].ToString());
        Assert.Equal("1.234,50", item["Price"].ToString("N2", CultureInfo.GetCultureInfo("bs-Latn-BA")));
        Assert.Equal("15.01.2026", item["Date"].ToString("dd.MM.yyyy", CultureInfo.InvariantCulture));
        Assert.Equal(3, item["Count"].Scalar);
        Assert.Equal(DataKind.Null, DataItem.Null.Kind);
    }

    [Fact]
    public void Json_scalars_are_typed()
    {
        using var doc = JsonDocument.Parse("""{"a":3,"b":2.5,"c":true,"d":"2026-01-15","e":"text","f":null,"g":[1,2]}""");
        var root = DataItem.From(doc.RootElement);
        Assert.Equal(3L, root["a"].Scalar);
        Assert.Equal(2.5m, root["b"].Scalar);
        Assert.Equal(true, root["c"].Scalar);
        Assert.Equal(new DateTime(2026, 1, 15), root["d"].Scalar);
        Assert.Equal("text", root["E"].Scalar);
        Assert.True(root["f"].IsNull);
        Assert.Equal(2, root["g"].Count);
    }

    [Fact]
    public void Registered_model_accessor_is_used()
    {
        var accessor = new PointAccessor();
        DataAccessors.Register<Point>(accessor);
        var item = DataItem.From(new Point(3, 4));
        Assert.Same(accessor, item.Accessor);
        Assert.Equal(7, item["Sum"].Scalar);
        Assert.Equal(3, item["x"].Scalar);
    }

    private sealed record Point(int X, int Y);

    private sealed class PointAccessor() : ModelAccessor<Point>([
        Member("X", (Point p) => p.X),
        Member("Y", (Point p) => p.Y),
        Member("Sum", (Point p) => p.X + p.Y),
    ]);
}

public sealed class CsvReaderTests
{
    [Fact]
    public void Quotes_newlines_and_escaped_quotes()
    {
        var data = CsvReader.ReadText("a,b,c\n1,\"x, y\",\"he said \"\"yes\"\"\"\n2,\"two\r\nlines\",\n");
        Assert.Equal(["a", "b", "c"], data.Columns);
        Assert.Equal(2, data.Count);
        Assert.Equal("x, y", data[0]["b"]);
        Assert.Equal("he said \"yes\"", data[0]["c"]);
        Assert.Equal("two\r\nlines", data[1]["b"]);
        Assert.Null(data[1]["c"]);
    }

    [Fact]
    public void Detects_delimiter_and_infers_types()
    {
        var data = CsvReader.ReadText("id;price;date;code;ok\n1;12.50;2026-01-15;007;true\n", new CsvOptions { InferTypes = true });
        Assert.Equal(1L, data[0]["id"]);
        Assert.Equal(12.50m, data[0]["price"]);
        Assert.Equal(new DateTime(2026, 1, 15), data[0]["date"]);
        Assert.Equal("007", data[0]["code"]); // leading zeros stay text
        Assert.Equal(true, data[0]["ok"]);
    }

    [Fact]
    public void Without_header_and_empty_rows()
    {
        var data = CsvReader.ReadText("x\ty\n\n\nz\tw", new CsvOptions { HasHeader = false });
        Assert.Equal(["Column1", "Column2"], data.Columns);
        Assert.Equal(2, data.Count);
        Assert.Equal("w", data[1]["Column2"]);
    }

    [Fact]
    public void Unclosed_quote_throws() =>
        Assert.Throws<FormatException>(() => CsvReader.ReadText("a\n\"not closed"));
}

public sealed class XlsxReaderTests
{
    /// <summary>Minimal hand-made .xlsx: inline/shared strings, numbers, bools, dates, gaps between rows.</summary>
    private static MemoryStream MakeXlsx(string sheetXml, bool date1904 = false)
    {
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string path, string content)
            {
                using var w = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
                w.Write(content);
            }

            const string main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            const string rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            Add("xl/workbook.xml", $"""<workbook xmlns="{main}" xmlns:r="{rel}"><workbookPr date1904="{(date1904 ? 1 : 0)}"/><sheets><sheet name="First" sheetId="1" r:id="rId1"/><sheet name="Second" sheetId="2" r:id="rId2"/></sheets></workbook>""");
            Add("xl/_rels/workbook.xml.rels", """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="x" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Type="x" Target="/xl/worksheets/sheet2.xml"/></Relationships>""");
            Add("xl/sharedStrings.xml", $"""<sst xmlns="{main}"><si><t>Name</t></si><si><r><t>Rich</t></r><r><t xml:space="preserve"> text</t></r></si><si><t/></si><si><t>Date</t></si></sst>""");
            Add("xl/styles.xml", $"""<styleSheet xmlns="{main}"><numFmts><numFmt numFmtId="164" formatCode="dd\.mm\.yyyy"/><numFmt numFmtId="165" formatCode="&quot;KM&quot; #,##0.00"/></numFmts><cellXfs><xf numFmtId="0"/><xf numFmtId="164"/><xf numFmtId="14"/><xf numFmtId="165"/></cellXfs></styleSheet>""");
            Add("xl/worksheets/sheet1.xml", $"""<worksheet xmlns="{main}"><sheetData>{sheetXml}</sheetData></worksheet>""");
            Add("xl/worksheets/sheet2.xml", $"""<worksheet xmlns="{main}"><sheetData><row r="1"><c r="A1" t="inlineStr"><is><t>second</t></is></c></row></sheetData></worksheet>""");
        }
        ms.Position = 0;
        return ms;
    }

    [Fact]
    public void Reads_cell_types()
    {
        using var xlsx = MakeXlsx("""
            <row r="1"><c r="A1" t="s"><v>0</v></c><c r="B1" t="inlineStr"><is><t>Amount</t></is></c><c r="D1" t="s"><v>3</v></c><c r="E1" t="inlineStr"><is><t>OK</t></is></c></row>
            <row r="2"><c r="A2" t="s"><v>1</v></c><c r="B2" s="3"><v>1234.5</v></c><c r="D2" s="1"><v>46037</v></c><c r="E2" t="b"><v>1</v></c></row>
            <row r="4"><c r="A4" t="s"><v>2</v></c><c r="B4"><v>7</v></c><c r="C4" t="str"><v>formula</v></c><c r="D4" s="2"><v>46037.5</v></c><c r="E4" t="e"><v>#N/A</v></c></row>
            """);
        var data = XlsxReader.Read(xlsx);
        Assert.Equal(["Name", "Amount", "C", "Date", "OK"], data.Columns);
        Assert.Equal(2, data.Count);
        Assert.Equal("Rich text", data[0]["Name"]);
        Assert.Equal(1234.5, data[0]["Amount"]); // the "KM" format is not a date
        Assert.Equal(new DateTime(2026, 1, 15), data[0]["Date"]);
        Assert.Equal(true, data[0]["OK"]);
        Assert.Null(data[1]["Name"]); // empty shared string
        Assert.Equal(7L, data[1]["Amount"]);
        Assert.Equal("formula", data[1]["C"]);
        Assert.Equal(new DateTime(2026, 1, 15, 12, 0, 0), data[1]["Date"]);
        Assert.Equal("#N/A", data[1]["OK"]);
    }

    [Fact]
    public void Selects_sheet_by_name_and_index()
    {
        using var a = MakeXlsx("");
        Assert.Equal("second", XlsxReader.Read(a, new XlsxOptions { SheetName = "second", HasHeader = false })[0]["A"]);
        using var b = MakeXlsx("");
        Assert.Equal(["second"], XlsxReader.Read(b, new XlsxOptions { SheetIndex = 2 }).Columns);
        using var c = MakeXlsx("");
        Assert.Throws<KeyNotFoundException>(() => XlsxReader.Read(c, new XlsxOptions { SheetName = "Third" }));
    }

    [Fact]
    public void Date1904_system()
    {
        using var xlsx = MakeXlsx("""<row r="1"><c r="A1" s="1"><v>0</v></c></row>""", date1904: true);
        Assert.Equal(new DateTime(1904, 1, 1), XlsxReader.Read(xlsx, new XlsxOptions { HasHeader = false })[0]["A"]);
    }

    [Fact]
    public void Not_a_zip_throws_format_exception() =>
        Assert.Throws<FormatException>(() => XlsxReader.Read(new MemoryStream([1, 2, 3, 4])));

    [Theory]
    [InlineData("dd.mm.yyyy", true)]
    [InlineData("[$-141A]d\\.m\\.yyyy", true)]
    [InlineData("\"KM\" #,##0.00", false)]
    [InlineData("[Red]0.00", false)]
    [InlineData("0%", false)]
    [InlineData("h:mm", true)]
    public void Date_format_detection(string code, bool isDate) => Assert.Equal(isDate, XlsxReader.IsDateFormat(code));

    [Theory]
    [InlineData("A1", 1, 1)]
    [InlineData("Z9", 9, 26)]
    [InlineData("AB12", 12, 28)]
    public void Cell_reference(string reference, int row, int column) => Assert.Equal((row, column), XlsxReader.ParseReference(reference));
}
