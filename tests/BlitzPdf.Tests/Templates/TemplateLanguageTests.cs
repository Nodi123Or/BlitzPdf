using System.Globalization;
using System.Text.Json;
using BlitzPdf.Data;
using BlitzPdf.Samples;
using BlitzPdf.Text;

namespace BlitzPdf.Tests.Templates;

public sealed class TemplateLanguageTests
{
    /// <summary>Text of the lines on the pages (from the renderer trace), in order.</summary>
    private static List<string> Lines(string body, object? data = null, Dictionary<string, object?>? variables = null, string documentAttributes = "")
    {
        var xml = $"""<document {documentAttributes}><page size="400 600" margin="20"><content>{body}</content></page></document>""";
        var trace = new List<TextTrace>();
        PdfTemplate.Parse(xml).CreateDocument(data, variables).WriteTo(new MemoryStream(), trace);
        // Join the pieces of the same line (same baseline on the same page).
        return trace.GroupBy(t => (t.Page, Math.Round(t.Baseline, 2)))
            .Select(g => string.Concat(g.OrderBy(t => t.X).Select(t => t.Text)))
            .ToList();
    }

    private static TemplateException Fails(string xml) =>
        Assert.Throws<TemplateException>(() => PdfTemplate.Parse(xml, name: "t.blitzpdf.xml").CreateDocument(new { items = new[] { 1 } }));

    [Fact]
    public void Expressions_paths_operators_and_formats()
    {
        var data = new
        {
            Customer = new { Name = "Ana", Address = new Dictionary<string, object?> { ["City with spaces"] = "Mostar" } },
            Items = new[] { new { Price = 2.5m, Qty = 2 }, new { Price = 10m, Qty = 1 } },
            Rate = 0.17m,
            Names = new[] { "x", "y" },
            Date = new DateTime(2026, 3, 9),
        };
        var lines = Lines("""
            <column>
              <text>{Customer.Name} from {Customer.Address['City with spaces']}</text>
              <text>{sum(Items, 'Price'):N2}|{count(Items)}|{Items[1].Price * Items[1].Qty}|{Rate * 100:0}%</text>
              <text>{Date:dd.MM.yyyy.}|{upper(Customer.Name)}|{if(Rate gt 0.1, 'high', 'low')}|{coalesce(Missing, 'none')}</text>
              <text>{{literal}}|{1 + 2 * 3}|{7 / 2}|{7 % 4}|{-Rate}|{'a' + 1}|{not (1 == 2) and true}</text>
              <text>{join(Names, '; ')}|{Customer.Missing}|{min(Items, 'Price')}-{max(Items, 'Price')}|{round(2.345, 2)}</text>
            </column>
            """, data);
        Assert.Equal("Ana from Mostar", lines[0]);
        Assert.Equal("12.50|2|10|17%", lines[1]);
        Assert.Equal("09.03.2026.|ANA|high|none", lines[2]);
        Assert.Equal("{literal}|7|3.5|3|-0.17|a1|True", lines[3]);
        Assert.Equal("x; y||2.5-10|2.35", lines[4]);
    }

    [Fact]
    public void Culture_attribute_formats_numbers()
    {
        var lines = Lines("<text>{1234.5:N2}|{d:dd. MMMM yyyy.}</text>", null,
            new() { ["d"] = new DateTime(2026, 1, 15) }, """culture="bs-Latn-BA" """);
        Assert.Equal("1.234,50|15. januar 2026.", lines[0]);
        Assert.Equal("1,234.50", Lines("<text>{1234.5:N2}</text>")[0]);
    }

    [Fact]
    public void Whitespace_rules()
    {
        var lines = Lines("""
            <column>
              <text>
                First   line
                continued
              </text>
              <text><span>A</span>
                <span>B</span><span>  C</span></text>
              <text>Page <page-number /> / <total-pages /></text>
            </column>
            """);
        Assert.Equal(["First   line continued", "A B  C", "Page 1 / 1"], lines);
    }

    [Fact]
    public void Foreach_if_else_let_set_and_zebra()
    {
        var data = new { items = new[] { "a", "b", "c", "d" } };
        var lines = Lines("""
            <column>
              <let name="total" value="0" />
              <foreach item="x" in="items" index="i">
                <set name="total" value="total + 1" />
                <if test="i % 2 == 0"><text>{$number}:{x} even</text></if>
                <else><text>{$index}:{upper(x)}</text></else>
              </foreach>
              <text>total {total}</text>
              <if test="empty(missing)"><text>empty</text></if>
              <text><foreach item="x" in="items">{x}<if test="$number lt count(items)">,</if></foreach></text>
            </column>
            """, data);
        Assert.Equal(["1:a even", "1:B", "3:c even", "3:D", "total 4", "empty", "a,b,c,d"], lines);
    }

    [Fact]
    public void Group_function_keeps_first_appearance_order()
    {
        var data = new { rows = new[] { new { C = "x", V = 1 }, new { C = "y", V = 2 }, new { C = "x", V = 3 } } };
        var lines = Lines("""
            <column>
              <foreach item="g" in="group(rows, 'C')">
                <text>{g.key}={count(g)}:{sum(g, 'V')}:{g.items[0].V}</text>
              </foreach>
            </column>
            """, data);
        Assert.Equal(["x=2:4:1", "y=1:2:2"], lines);
    }

    [Fact]
    public void Components_from_template_and_code()
    {
        var xml = """
            <document>
              <component name="badge" params="label value">
                <text>[{label}: {value.Name}]</text>
              </component>
              <page><content>
                <use component="badge" label="Customer" value="{customer}" />
                <use component="code" text="From C# {customer.Name}" padding="2" />
              </content></page>
            </document>
            """;
        var template = PdfTemplate.Parse(xml).RegisterComponent("code", (box, args) => box.Text(args["text"].ToString() + "!"));
        var trace = new List<TextTrace>();
        template.CreateDocument(new { customer = new { Name = "Ana" } }).WriteTo(new MemoryStream(), trace);
        Assert.Equal(["[Customer: Ana]", "From C# Ana!"], trace.Select(t => t.Text));
    }

    [Fact]
    public void Images_from_path_bytes_and_image()
    {
        var dir = Path.Combine(Path.GetTempPath(), "blitzpdf-template-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "logo.png"), SampleImages.Logo());
            File.WriteAllText(Path.Combine(dir, "t.blitzpdf.xml"), """
                <document><page><content>
                  <image src="logo.png" width="40" />
                  <image src="{bytes}" fit="area" height="30" />
                  <image src="{img}" />
                </content></page></document>
                """);
            var pdf = PdfTemplate.Load(Path.Combine(dir, "t.blitzpdf.xml")).CreateDocument(null, new Dictionary<string, object?>
            {
                ["bytes"] = SampleImages.Logo(),
                ["img"] = BlitzPdf.Images.Image.FromBytes(SampleImages.Figure()),
            }).ToArray();
            var text = System.Text.Encoding.Latin1.GetString(pdf);
            // Logo (RGBA → image + SMask) from the file and from bytes are different instances (2 × 2) + figure = 5.
            Assert.Equal(5, text.Split("/Subtype/Image").Length - 1);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Fonts_registered_from_template_do_not_change_default_library()
    {
        var fonts = Path.Combine(AppContext.BaseDirectory, "fonts");
        var template = PdfTemplate.Parse("""
            <document>
              <styles><font src="Lato-Italic.ttf" family="My Font" /></styles>
              <page><content><text font="My Font">Text</text></content></page>
            </document>
            """, fonts);
        var trace = new List<TextTrace>();
        template.CreateDocument().WriteTo(new MemoryStream(), trace);
        Assert.Equal("Lato-Italic", Assert.Single(trace).FontName); // the only font of the "My Font" family
        Assert.Null(FontsLibraryFind("My Font"));

        static object? FontsLibraryFind(string family) => BlitzPdf.Fonts.FontLibrary.Default.Find(family);
    }

    [Theory]
    [InlineData(@"TestFonts\NotoSans-*.ttf", @"TestImages\quadrants-64x48.jpg")]
    [InlineData("testfonts/notosans-*.TTF", "TESTIMAGES/Quadrants-64x48.JPG")]
    [InlineData(@"./TestFonts/../TestFonts\NOTOSANS-REGULAR.TTF", @"TestImages/./QUADRANTS-64X48.jpg")]
    public void Template_paths_resolve_the_same_on_every_system(string font, string image)
    {
        // Both separators work and letter case does not matter, also on case-sensitive file systems (Linux).
        var template = PdfTemplate.Parse($"""
            <document>
              <styles><font src="{font}" /></styles>
              <page><content><text font="Noto Sans">Text</text><image src="{image}" width="40" /></content></page>
            </document>
            """, AppContext.BaseDirectory);
        var trace = new List<TextTrace>();
        var pdf = new MemoryStream();
        template.CreateDocument().WriteTo(pdf, trace);
        Assert.Equal("NotoSans-Regular", Assert.Single(trace).FontName);
        Assert.Contains("/Subtype/Image", System.Text.Encoding.Latin1.GetString(pdf.ToArray()));
    }

    [Fact]
    public void Template_dates_without_a_time_zone_are_utc()
    {
        // Independent of the machine's time zone; a date that names its zone keeps it.
        static string Info(string date, object? data = null)
        {
            var pdf = PdfTemplate.Parse($"""<document creation-date="{date}"><page><content /></page></document>""")
                .CreateDocument(data).ToArray();
            var s = BlitzPdf.Tests.Infrastructure.PdfStructure.Parse(pdf);
            return string.Concat(s.FindObjects("/CreationDate").Select(s.DictionaryOf));
        }

        Assert.Contains("/CreationDate(D:20260115000000Z)", Info("2026-01-15"));
        Assert.Contains("/CreationDate(D:20260115083000Z)", Info("{d}", new { d = new DateTime(2026, 1, 15, 8, 30, 0) }));
        Assert.Contains("/CreationDate(D:20260115000000Z)", Info("{d}", new { d = new DateOnly(2026, 1, 15) }));
        Assert.Contains("/CreationDate(D:20260115083000+02'00')", Info("2026-01-15T08:30:00+02:00"));
    }

    [Fact]
    public void Missing_template_font_reports_the_searched_path()
    {
        var e = Assert.Throws<TemplateException>(() => PdfTemplate.Parse("""
            <document><styles><font src="NoSuchFolder\x-*.ttf" /></styles><page><content /></page></document>
            """, AppContext.BaseDirectory));
        Assert.Contains("Font 'NoSuchFolder\\x-*.ttf' not found", e.Message);
        Assert.Contains(Path.Combine("NoSuchFolder", "x-*.ttf"), e.Message);
    }

    [Fact]
    public void Dynamic_attributes_and_styles()
    {
        var template = PdfTemplate.Parse("""
            <document>
              <styles>
                <color name="brand" value="#123456" />
                <style name="base" size="14" />
                <style name="head" style="base" bold="true" color="brand" />
              </styles>
              <page><content>
                <text style="head" size="{size}" color="{color}">X</text>
              </content></page>
            </document>
            """);
        var trace = new List<TextTrace>();
        template.CreateDocument(new { size = 20, color = "brand" }).WriteTo(new MemoryStream(), trace);
        Assert.Equal(20, Assert.Single(trace).FontSize);
        Assert.Contains("Bold", trace[0].FontName, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("<documentx />", 1, "<document>")]
    [InlineData("<document>\n  <page><content><text paddding=\"4\">x</text></content></page></document>", 2, "Did you mean: padding")]
    [InlineData("<document>\n\n  <page><content><txt /></content></page></document>", 3, "<txt>")]
    [InlineData("<document><page><content>\n<text>{count(items</text></content></page></document>", 2, "Expression is not closed")]
    [InlineData("<document><page><content>\n<text>{unknown(1)}</text></content></page></document>", 2, "Unknown function 'unknown'")]
    [InlineData("<document><page><content><column>\n<else /></column></content></page></document>", 2, "<else> must immediately follow <if>")]
    [InlineData("<document><page><content>\n<text style=\"missing\">x</text></content></page></document>", 2, "Style 'missing' is not defined")]
    [InlineData("<document><page><content>\n<text color=\"blue\">x</text></content></page></document>", 2, "unknown color 'blue'")]
    [InlineData("<document><page><content>\n<text padding=\"x{count(items)}\">x</text></content></page></document>", 2, "Attribute 'padding'")]
    [InlineData("<document><page><content><column>\n<set name=\"x\" value=\"1\" /></column></content></page></document>", 2, "variable 'x' is not defined")]
    [InlineData("<document><page><content>\n<use component=\"missing\" /></content></page></document>", 2, "Component 'missing'")]
    [InlineData("<document><page>\n<content /><content /></page></document>", 2, "only once")]
    [InlineData("<document><page><content>\n<row><text>x</text></row></content></page></document>", 2, "<col>")]
    [InlineData("<document><page><content>\n<table columns=\"*, auto\" /></content></page></document>", 2, "auto")]
    [InlineData("<document><page><content>\n<text>a<b>x</b></text></content></page></document>", 2, "<b>")]
    [InlineData("<document><page><content><text>x</text></content></page>\n<page><content><text>{</text></content></page></document>", 2, "Expression is not closed")]
    [InlineData("<document><page><content><text>x</text>\n</content></page><broken>", 2, "Invalid XML")]
    public void Errors_have_file_line_and_message(string xml, int line, string message)
    {
        var e = Fails(xml);
        Assert.Equal(line, e.Line);
        Assert.Equal("t.blitzpdf.xml", e.FileName);
        Assert.StartsWith($"t.blitzpdf.xml({line},", e.Message);
        Assert.Contains(message, e.Message);
    }

    [Fact]
    public void Root_data_can_be_json_list_and_variables_override()
    {
        using var json = JsonDocument.Parse("""{"title":"from JSON","rows":[{"n":1},{"n":2}]}""");
        var lines = Lines("""<column><text>{title}</text><foreach item="r" in="rows"><text>{r.n * 10}</text></foreach></column>""",
            json.RootElement, new() { ["title"] = "variable" });
        Assert.Equal(["variable", "10", "20"], lines);
    }

    [Fact]
    public void Same_member_names_on_different_types_use_correct_accessor()
    {
        // MemberCache is keyed by accessor: a mixed list (POCO + dictionary + JSON) must work.
        using var json = JsonDocument.Parse("""{"Name":"json"}""");
        var data = new { items = new object[] { new { Name = "poco" }, new Dictionary<string, object?> { ["Name"] = "dict" }, json.RootElement } };
        Assert.Equal(["poco", "dict", "json"], Lines("""<column><foreach item="x" in="items"><text>{x.Name}</text></foreach></column>""", data));
    }

    [Fact]
    public void Expression_numbers_use_invariant_literals_and_document_culture_output()
    {
        Assert.Equal("2,50", Lines("<text>{1.25 * 2:N2}</text>", documentAttributes: """culture="bs-Latn-BA" """)[0]);
        Assert.Equal(CultureInfo.InvariantCulture, PdfTemplate.Parse("<document />").Culture);
    }
}
