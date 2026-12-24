using System.Text.RegularExpressions;
using BlitzPdf.Operations;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Operations;

/// <summary>Encrypting, opening encrypted files and decrypting, checked with PDFium and with files written by qpdf.</summary>
public sealed class PdfOperationEncryptionTests
{
    public static TheoryData<EncryptionAlgorithm, bool, bool> Layouts()
    {
        var data = new TheoryData<EncryptionAlgorithm, bool, bool>();
        foreach (var algorithm in Enum.GetValues<EncryptionAlgorithm>())
        {
            data.Add(algorithm, true, false);
            data.Add(algorithm, false, false);
            data.Add(algorithm, false, true);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Layouts))]
    public void Encrypt_load_decrypt_round_trip(EncryptionAlgorithm algorithm, bool objectStreams, bool linearize)
    {
        var source = Ops.Pdf(3, bookmarks: true);
        var expected = Ops.Texts(source);
        var encrypted = PdfOperation.Load(source)
            .Encrypt(new EncryptionOptions { Algorithm = algorithm, UserPassword = "user", OwnerPassword = "owner" })
            .UseObjectStreams(objectStreams)
            .Linearize(linearize)
            .ToArray();

        // The content is not readable without the key.
        Assert.Contains("/Encrypt", Ops.Latin1(encrypted));
        Assert.DoesNotContain("Chapter 1", Ops.Latin1(encrypted));
        Assert.DoesNotContain("Operations <test>", Ops.Latin1(encrypted));

        // An independent viewer accepts both passwords and no other.
        Assert.Equal(expected, Ops.Texts(encrypted, "user"));
        Assert.Equal(expected, Ops.Texts(encrypted, "owner"));
        Assert.True(Ops.PdfiumRejects(encrypted));
        Assert.True(Ops.PdfiumRejects(encrypted, "wrong"));

        // So does the reader.
        Assert.Throws<PdfPasswordException>(() => PdfOperation.Load(encrypted));
        Assert.Throws<PdfPasswordException>(() => PdfOperation.Load(encrypted, "wrong"));
        Assert.Throws<PdfPasswordException>(() => PdfOperation.Load(encrypted, "User"));
        foreach (var password in (string[])["user", "owner"])
        {
            var operation = PdfOperation.Load(encrypted, password);
            Assert.True(operation.IsEncrypted);
            Assert.Equal(3, operation.PageCount);
            var decrypted = operation.Decrypt().UseObjectStreams(false).ToArray();
            Assert.DoesNotContain("/Encrypt", Ops.Latin1(decrypted));
            Assert.Contains("(Chapter 1)", Ops.Latin1(decrypted));
            Assert.Contains("(Operations <test>)", Ops.Latin1(decrypted));
            Assert.Equal(expected, Ops.Texts(decrypted));
            Assert.Equal(0, PdfRasterizer.Render(source, 0).DiffRatio(PdfRasterizer.Render(decrypted, 0)), 3);
        }
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Rc4_40)]
    [InlineData(EncryptionAlgorithm.Rc4_128)]
    [InlineData(EncryptionAlgorithm.Aes128)]
    [InlineData(EncryptionAlgorithm.Aes256)]
    public void Empty_user_password_opens_without_a_password(EncryptionAlgorithm algorithm)
    {
        var source = Ops.Pdf(2);
        var encrypted = PdfOperation.Load(source)
            .Encrypt(new EncryptionOptions { Algorithm = algorithm, OwnerPassword = "owner", AllowPrinting = false })
            .ToArray();
        Assert.Equal(Ops.Texts(source), Ops.Texts(encrypted));
        Assert.True(PdfOperation.Load(encrypted).IsEncrypted);
        Assert.Equal(2, PdfOperation.Load(encrypted, "owner").PageCount);

        var open = PdfOperation.Load(encrypted).RemoveRestrictions().ToArray();
        Assert.DoesNotContain("/Encrypt", Ops.Latin1(open));
        Assert.False(PdfOperation.Load(open).IsEncrypted);
        Assert.Equal(Ops.Texts(source), Ops.Texts(open));
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Rc4_128)]
    [InlineData(EncryptionAlgorithm.Aes256)]
    public void Encryption_is_kept_when_nothing_else_is_asked(EncryptionAlgorithm algorithm)
    {
        var source = Ops.Pdf(4);
        var encrypted = PdfOperation.Load(source)
            .Encrypt(new EncryptionOptions { Algorithm = algorithm, UserPassword = "user", OwnerPassword = "owner" })
            .ToArray();
        var changed = PdfOperation.Load(encrypted, "user").TakePages("3,1").MergeFile(Ops.Pdf(1, "Plain")).ToArray();
        Assert.Contains("/Encrypt", Ops.Latin1(changed));
        Assert.True(Ops.PdfiumRejects(changed));
        Assert.Equal(["Page 3", "Page 1", "Plain 1"], Ops.Texts(changed, "user"));
        Assert.Equal(["Page 3", "Page 1", "Plain 1"], Ops.Texts(changed, "owner"));

        // Encrypting again replaces the passwords.
        var again = PdfOperation.Load(changed, "owner").Encrypt(new EncryptionOptions { UserPassword = "new" }).ToArray();
        Assert.True(Ops.PdfiumRejects(again, "user"));
        Assert.Equal(3, Ops.Texts(again, "new").Length);
    }

    [Fact]
    public void Encrypted_files_can_be_merged_and_layered()
    {
        var secret = PdfOperation.Load(Ops.Pdf(2, "Secret"))
            .Encrypt(new EncryptionOptions { Algorithm = EncryptionAlgorithm.Aes128, UserPassword = "pw" })
            .ToArray();
        Assert.Throws<PdfPasswordException>(() => PdfOperation.Load(Ops.Pdf(1)).MergeFile(secret));
        var merged = PdfOperation.Load(Ops.Pdf(1)).MergeFile(secret, password: "pw").ToArray();
        Assert.Equal(["Page 1", "Secret 1", "Secret 2"], Ops.Texts(merged));

        var layered = PdfOperation.Load(Ops.Pdf(1)).OverlayFile(secret, new OverlayOptions { Password = "pw" }).ToArray();
        Assert.Contains("Secret 1", Ops.Texts(layered)[0]);
    }

    [Fact]
    public void Permissions_are_written()
    {
        static int P(EncryptionOptions options)
        {
            var pdf = PdfOperation.Load(Ops.Pdf(1)).Encrypt(options).UseObjectStreams(false).ToArray();
            return int.Parse(Regex.Match(Ops.Latin1(pdf), @"/P (-?\d+)").Groups[1].Value);
        }

        Assert.Equal(-4, P(new EncryptionOptions()));
        Assert.Equal(-4, P(new EncryptionOptions { Algorithm = EncryptionAlgorithm.Rc4_40 }));
        Assert.Equal(-3904, P(new EncryptionOptions
        {
            AllowPrinting = false, AllowModification = false, AllowContentExtraction = false, AllowAnnotation = false,
            AllowFillingForms = false, AllowAssembly = false, AllowAccessibilityExtraction = false,
        }));
        // Revision 2 has only the first four permissions.
        Assert.Equal(-64, P(new EncryptionOptions
        {
            Algorithm = EncryptionAlgorithm.Rc4_40,
            AllowPrinting = false, AllowModification = false, AllowContentExtraction = false, AllowAnnotation = false,
            AllowFillingForms = false,
        }));
        Assert.Equal(-4 - 4, P(new EncryptionOptions { AllowPrinting = false, AllowHighQualityPrinting = false }) | 2048);
        Assert.Equal(-4 - 2048, P(new EncryptionOptions { AllowHighQualityPrinting = false }));
        Assert.Equal(-4 - 16, P(new EncryptionOptions { AllowContentExtraction = false }));
        Assert.Equal(-4 - 8 - 1024, P(new EncryptionOptions { Algorithm = EncryptionAlgorithm.Aes128, AllowModification = false, AllowAssembly = false }));
        Assert.Equal(-4 - 32 - 256 - 512, P(new EncryptionOptions { Algorithm = EncryptionAlgorithm.Rc4_128, AllowAnnotation = false, AllowFillingForms = false, AllowAccessibilityExtraction = false }));
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Aes128, false, true)]
    [InlineData(EncryptionAlgorithm.Aes256, false, true)]
    [InlineData(EncryptionAlgorithm.Aes128, true, false)]
    [InlineData(EncryptionAlgorithm.Aes256, true, false)]
    [InlineData(EncryptionAlgorithm.Rc4_128, false, false)] // RC4 always encrypts the metadata
    public void Metadata_can_stay_readable(EncryptionAlgorithm algorithm, bool encryptMetadata, bool readable)
    {
        const string fragment = "<rdf:Description rdf:about=\"\" xmlns:ex=\"http://example.org/\"><ex:Marker>visible-marker</ex:Marker></rdf:Description>";
        var encrypted = PdfOperation.Load(Ops.Pdf(1))
            .ExtendMetadata(fragment)
            .Encrypt(new EncryptionOptions { Algorithm = algorithm, UserPassword = "user", EncryptMetadata = encryptMetadata })
            .ToArray();
        Assert.Equal(readable, Ops.Latin1(encrypted).Contains("visible-marker"));
        Assert.Equal(["Page 1"], Ops.Texts(encrypted, "user"));
        var decrypted = PdfOperation.Load(encrypted, "user").Decrypt().ToArray();
        Assert.Contains("visible-marker", Ops.Latin1(decrypted));
    }

    [Fact]
    public void Passwords_outside_ascii()
    {
        var source = Ops.Pdf(1);
        var aes = PdfOperation.Load(source).Encrypt(new EncryptionOptions { UserPassword = "pässwörd ✓ 密码" }).ToArray();
        // (Checked with qpdf by hand; the PDFium wrapper of the tests cannot pass such a password.)
        Assert.Equal(1, PdfOperation.Load(aes, "pässwörd ✓ 密码").PageCount);
        Assert.Throws<PdfPasswordException>(() => PdfOperation.Load(aes, "passwörd ✓ 密码"));

        var rc4 = PdfOperation.Load(source).Encrypt(new EncryptionOptions { Algorithm = EncryptionAlgorithm.Rc4_128, UserPassword = "pässwörd" }).ToArray();
        Assert.Equal(1, PdfOperation.Load(rc4, "pässwörd").PageCount);
        Assert.Throws<PdfPasswordException>(() => PdfOperation.Load(rc4, "passwörd"));

        // Longer than the 32 bytes the old algorithms use, and than the 127 bytes of AES-256.
        var longPassword = new string('x', 200);
        foreach (var algorithm in Enum.GetValues<EncryptionAlgorithm>())
        {
            var pdf = PdfOperation.Load(source).Encrypt(new EncryptionOptions { Algorithm = algorithm, UserPassword = longPassword }).ToArray();
            Assert.Equal(1, PdfOperation.Load(pdf, longPassword).PageCount);
            // AES-256 uses the first 127 bytes (PDFium does not cut the password itself; qpdf and the reader do).
            var forViewer = algorithm == EncryptionAlgorithm.Aes256 ? longPassword[..127] : longPassword;
            Assert.False(Ops.PdfiumRejects(pdf, forViewer), algorithm.ToString());
            Assert.Equal(1, PdfOperation.Load(pdf, forViewer).PageCount);
        }
    }

    [Fact]
    public void Header_version_fits_the_encryption()
    {
        static string Header(EncryptionAlgorithm algorithm) => Ops.Latin1(PdfOperation.Load(Ops.Pdf(1))
            .Encrypt(new EncryptionOptions { Algorithm = algorithm }).ToArray())[..8];
        Assert.Equal("%PDF-1.7", Header(EncryptionAlgorithm.Aes256));
        var pdf = Ops.Latin1(PdfOperation.Load(Ops.Pdf(1)).Encrypt(new EncryptionOptions()).UseObjectStreams(false).ToArray());
        Assert.Contains("/ExtensionLevel 8", pdf);
        Assert.Matches(@"/V 5\b", pdf);
        Assert.Matches(@"/R 6\b", pdf);
        Assert.Contains("/AESV3", pdf);
    }

    [Theory]
    [InlineData("qpdf-rc4-40.pdf")]
    [InlineData("qpdf-rc4-128.pdf")]
    [InlineData("qpdf-rc4-128-v4.pdf")]
    [InlineData("qpdf-aes-128.pdf")]
    [InlineData("qpdf-aes-256.pdf")]
    [InlineData("qpdf-aes-256-linearized.pdf")]
    public void Reads_files_encrypted_by_qpdf(string file)
    {
        var path = TestFiles.Data(Path.Combine("operations", file));
        Assert.Throws<PdfPasswordException>(() => PdfOperation.LoadFile(path));
        Assert.Throws<PdfPasswordException>(() => PdfOperation.LoadFile(path, "nope"));
        foreach (var password in (string[])["user", "owner"])
        {
            var operation = PdfOperation.LoadFile(path, password);
            Assert.True(operation.IsEncrypted);
            var plain = operation.Decrypt().UseObjectStreams(false).ToArray();
            Assert.Equal(["Interop 1", "Interop 2"], Ops.Texts(plain));
            Assert.Contains("(Chapter 2)", Ops.Latin1(plain));
            Assert.Contains("(Interop)", Ops.Latin1(plain));
        }
        // Kept encrypted: the passwords of qpdf still open the rewritten file.
        var kept = PdfOperation.LoadFile(path, "owner").TakePages("2").ToArray();
        Assert.Equal(["Interop 2"], Ops.Texts(kept, "user"));
        Assert.True(Ops.PdfiumRejects(kept, "nope"));
    }

    [Fact]
    public void Rc4_matches_the_published_test_vectors()
    {
        static string Encrypt(string key, string text)
        {
            var output = new byte[text.Length];
            Rc4.Apply(System.Text.Encoding.ASCII.GetBytes(key), System.Text.Encoding.ASCII.GetBytes(text), output);
            return Convert.ToHexString(output);
        }
        Assert.Equal("BBF316E8D940AF0AD3", Encrypt("Key", "Plaintext"));
        Assert.Equal("1021BF0420", Encrypt("Wiki", "pedia"));
        Assert.Equal("45A01F645FC35B383552544B9BF5", Encrypt("Secret", "Attack at dawn"));
    }

    [Fact]
    public void Unsupported_security_handlers_are_reported()
    {
        var pdf = new RawPdf();
        pdf.Object(1, "<</Type/Catalog/Pages 2 0 R>>");
        pdf.Object(2, $"<</Type/Pages/Kids[3 0 R]/Count 1{RawPdf.PageTreeAttributes}>>");
        pdf.Page(3, 2, "Hello");
        pdf.Object(5, "<</Filter/Adobe.PubSec/V 4>>");
        var bytes = pdf.Finish("/Root 1 0 R/Encrypt 5 0 R/ID[<00><00>]");
        var error = Assert.Throws<PdfOperationException>(() => PdfOperation.Load(bytes, "x"));
        Assert.IsNotType<PdfPasswordException>(error);
        Assert.Contains("Adobe.PubSec", error.Message);
    }
}
