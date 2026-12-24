using BlitzPdf.Templates;

namespace BlitzPdf.Tests.Templates;

/// <summary>A path from data must not reach files outside the allowed folders.</summary>
public sealed class TemplateFileAccessTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("blitzpdf-access-").FullName;
    private readonly string _folder;

    public TemplateFileAccessTests()
    {
        _folder = Path.Combine(_root, "templates");
        Directory.CreateDirectory(Path.Combine(_folder, "img"));
        Directory.CreateDirectory(Path.Combine(_root, "templates-other"));
        var image = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestImages", "quadrants-64x48.jpg"));
        File.WriteAllBytes(Path.Combine(_folder, "img", "a.jpg"), image);
        File.WriteAllBytes(Path.Combine(_root, "secret.jpg"), image);
        File.WriteAllBytes(Path.Combine(_root, "templates-other", "a.jpg"), image);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private PdfTemplate Image(string src) =>
        PdfTemplate.Parse($"""<document><page><content><image src="{src}" width="40" /></content></page></document>""", _folder);

    [Theory]
    [InlineData("img/a.jpg")]
    [InlineData(@"img\A.JPG")]
    [InlineData("img/../img/a.jpg")]
    public void Path_from_data_inside_the_folder_works(string path) =>
        Assert.NotEmpty(Image("{path}").CreateDocument(new { path }).ToArray());

    [Theory]
    [InlineData("../secret.jpg")]
    [InlineData(@"..\secret.jpg")]
    [InlineData("img/../../secret.jpg")]
    [InlineData("../templates-other/a.jpg")] // the name only starts like the allowed folder
    [InlineData("//server.invalid/share/a.jpg")]
    [InlineData("/etc/passwd")]
    public void Path_from_data_outside_the_folder_is_refused(string path)
    {
        var ex = Assert.Throws<TemplateException>(() => Image("{path}").CreateDocument(new { path }).ToArray());
        Assert.Contains("AllowFolder", ex.Message, StringComparison.Ordinal);
        Assert.Throws<TemplateException>(() => Image("img/{path}").CreateDocument(new { path = "../" + path }).ToArray());
    }

    [Fact]
    public void Absolute_path_from_data_needs_its_folder_to_be_allowed()
    {
        var data = new { path = Path.Combine(_root, "templates-other", "a.jpg") };
        Assert.Throws<TemplateException>(() => Image("{path}").CreateDocument(data).ToArray());
        Assert.NotEmpty(Image("{path}").AllowFolder("../templates-other").CreateDocument(data).ToArray());
        Assert.Throws<TemplateException>(() => Image("{path}").AllowFolder("../templates-other").CreateDocument(new { path = "../secret.jpg" }).ToArray());
    }

    [Fact]
    public void Empty_base_directory_is_the_current_directory()
    {
        var template = PdfTemplate.Parse("""<document><page><content><image src="{path}" /></content></page></document>""", "");
        var ex = Assert.Throws<TemplateException>(() => template.CreateDocument(new { path = "no-such-file.jpg" }).ToArray());
        Assert.Contains("does not exist", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Path_written_in_the_template_is_not_limited() =>
        Assert.NotEmpty(Image("../secret.jpg").CreateDocument().ToArray());

    [Theory]
    [InlineData("""<document><attachment src="{path}" /><page><content /></page></document>""")]
    [InlineData("""<document><page><content><svg src="{path}" /></content></page></document>""")]
    public void Attachments_and_svg_are_limited_too(string xml)
    {
        var ex = Assert.Throws<TemplateException>(() => PdfTemplate.Parse(xml, _folder).CreateDocument(new { path = "../secret.jpg" }).ToArray());
        Assert.Contains("AllowFolder", ex.Message, StringComparison.Ordinal);
    }
}
