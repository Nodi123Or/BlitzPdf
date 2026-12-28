using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using BlitzPdf.Operations;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Operations;

/// <summary>Digital signatures, checked with the CMS and time stamp classes of .NET.</summary>
public class PdfSignatureTests
{
    private static readonly DateTimeOffset Time = new(2026, 5, 4, 13, 30, 0, TimeSpan.FromHours(2));

    private static readonly X509Certificate2 Rsa = Certificate(RSA.Create(2048), "Ana Kovač");

    private static X509Certificate2 Certificate(AsymmetricAlgorithm key, string name, bool timestamps = false, DateTimeOffset? from = null, DateTimeOffset? until = null)
    {
        var subject = new X500DistinguishedName("CN=" + name);
        var request = key is RSA rsa
            ? new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            : new CertificateRequest(subject, (ECDsa)key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        if (timestamps)
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.8")], true));
        // Valid at the fixed time of the signatures and today.
        var now = DateTimeOffset.UtcNow;
        return request.CreateSelfSigned(from ?? (Time < now ? Time : now).AddDays(-1), until ?? now.AddYears(1));
    }

    private static PdfSignatureOptions Options(X509Certificate2? certificate = null) => new() { Certificate = certificate ?? Rsa, SigningTime = Time };

    private static byte[] Document(int pages = 1)
    {
        var document = new PdfDocument();
        for (var i = 1; i <= pages; i++)
        {
            var text = $"Contract {i}";
            document.AddPage(p => p.Content.Text(text));
        }
        return document.ToArray();
    }

    private sealed record Found(string Name, PdfDict Value, SignedCms Cms, bool WholeFile)
    {
        public string Text(string key) => PdfText.Decode((Value.Get(key) as PdfStr)?.Value);
    }

    /// <summary>Every signature of the file; throws if one does not match the bytes it covers.</summary>
    private static List<Found> Check(byte[] pdf, string? password = null)
    {
        var reader = new PdfReader(pdf, password);
        var result = new List<Found>();
        foreach (var field in FormTree.Read(reader.Catalog, reader.Pages))
        {
            if (field.Kind != PdfFormFieldKind.Signature || field.Inherited("V") is not PdfDict value)
                continue;
            var range = value.GetArr("ByteRange")!;
            var (a, length, b, rest) = ((int)range.Number(0), (int)range.Number(1), (int)range.Number(2), (int)range.Number(3));
            Assert.Equal(0, a);
            Assert.Equal((byte)'<', pdf[length]);
            Assert.Equal((byte)'>', pdf[b - 1]);
            var hex = System.Text.Encoding.ASCII.GetString(pdf, length + 1, b - length - 2);
            AsnDecoder.ReadEncodedValue(Convert.FromHexString(hex), AsnEncodingRules.BER, out _, out _, out var used);
            byte[] signed = [.. pdf.AsSpan(0, length), .. pdf.AsSpan(b, rest)];
            var cms = new SignedCms(new ContentInfo(signed), detached: true);
            cms.Decode(Convert.FromHexString(hex)[..used]);
            cms.CheckSignature(verifySignatureOnly: true);
            result.Add(new Found(field.Name, value, cms, b + rest == pdf.Length));
        }
        return result;
    }

    [Fact]
    public void Signature_covers_the_whole_file_and_names_the_signer()
    {
        var original = Document();
        var options = Options();
        options.Reason = "Odobreno – ž";
        options.Location = "Sarajevo";
        options.ContactInfo = "office@example.org";
        var pdf = PdfOperation.Load(original).Sign(options).ToArray();

        var signature = Assert.Single(Check(pdf));
        Assert.Equal("Signature1", signature.Name);
        Assert.True(signature.WholeFile);
        Assert.Equal(Rsa.Thumbprint, signature.Cms.SignerInfos[0].Certificate!.Thumbprint);
        Assert.Equal("Ana Kovač", signature.Text("Name"));
        Assert.Equal("Odobreno – ž", signature.Text("Reason"));
        Assert.Equal("Sarajevo", signature.Text("Location"));
        Assert.Equal("D:20260504133000+02'00'", signature.Text("M"));
        Assert.True(pdf.AsSpan().StartsWith(original), "The file was not extended but written anew.");
        Assert.Equal(["Contract 1"], [PdfRasterizer.PageText(pdf, 0).Trim()]);
        // Nothing was changed, so nothing but the new objects is added.
        Assert.Equal(PdfRasterizer.Render(original, 0, 1).Bgra, PdfRasterizer.Render(pdf, 0, 1, annotations: true).Bgra);
    }

    [Fact]
    public void Changed_byte_makes_the_signature_invalid()
    {
        var pdf = PdfOperation.Load(Document()).Sign(Options()).ToArray();
        pdf[200] ^= 1;
        Assert.ThrowsAny<Exception>(() => Check(pdf));
    }

    [Fact]
    public void Later_signature_keeps_the_earlier_one_valid()
    {
        var first = PdfOperation.Load(Document()).Sign(Options()).ToArray();
        var second = PdfOperation.Load(first).Sign(Options(Certificate(ECDsa.Create(ECCurve.NamedCurves.nistP256), "Second"))).ToArray();
        Assert.True(second.AsSpan().StartsWith(first));
        var found = Check(second);
        Assert.Equal(["Signature1", "Signature2"], found.Select(f => f.Name));
        Assert.Equal([false, true], found.Select(f => f.WholeFile));

        // The same in one step.
        Assert.Equal(3, Check(PdfOperation.Load(second).Sign(Options()).ToArray()).Count);
        Assert.Equal(2, Check(PdfOperation.Load(Document()).Sign(Options()).Sign(Options()).ToArray()).Count);
    }

    [Theory]
    [InlineData(256, "SHA256")]
    [InlineData(384, "SHA384")]
    [InlineData(521, "SHA512")]
    public void Elliptic_curves_use_the_hash_of_their_size(int size, string hash)
    {
        var curve = size switch { 256 => ECCurve.NamedCurves.nistP256, 384 => ECCurve.NamedCurves.nistP384, _ => ECCurve.NamedCurves.nistP521 };
        var pdf = PdfOperation.Load(Document()).Sign(Options(Certificate(ECDsa.Create(curve), "EC"))).ToArray();
        var signer = Assert.Single(Check(pdf)).Cms.SignerInfos[0];
        Assert.Equal(hash switch { "SHA256" => "2.16.840.1.101.3.4.2.1", "SHA384" => "2.16.840.1.101.3.4.2.2", _ => "2.16.840.1.101.3.4.2.3" }, signer.DigestAlgorithm.Value);
    }

    [Fact]
    public void Chosen_hash_and_the_certificates_of_the_chain_are_used()
    {
        var other = Certificate(RSA.Create(2048), "Issuer");
        var options = Options();
        options.HashAlgorithm = HashAlgorithmName.SHA512;
        options.AdditionalCertificates = [other, Rsa];
        var cms = Assert.Single(Check(PdfOperation.Load(Document()).Sign(options).ToArray())).Cms;
        Assert.Equal("2.16.840.1.101.3.4.2.3", cms.SignerInfos[0].DigestAlgorithm.Value);
        Assert.Equal(2, cms.Certificates.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Files_with_and_without_object_streams_are_extended(bool objectStreams)
    {
        var file = PdfOperation.Load(Document(3)).UseObjectStreams(objectStreams).ToArray();
        var pdf = PdfOperation.Load(file).Sign(Options()).ToArray();
        Assert.True(pdf.AsSpan().StartsWith(file));
        Assert.Single(Check(pdf));
        Assert.Equal(3, PdfRasterizer.PageCount(pdf));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Encrypted_files_can_be_signed(bool aes256)
    {
        var options = Options();
        options.Reason = "secret reason";
        options.Place = new PdfSignaturePlace(1, 50, 50, 200, 50);
        var encryption = new EncryptionOptions { UserPassword = "user", OwnerPassword = "owner", Algorithm = aes256 ? EncryptionAlgorithm.Aes256 : EncryptionAlgorithm.Aes128 };
        var pdf = PdfOperation.Load(Document()).Encrypt(encryption).Sign(options).ToArray();
        Assert.Equal("secret reason", Assert.Single(Check(pdf, "user")).Text("Reason"));
        Assert.Equal(-1, pdf.AsSpan().IndexOf("secret reason"u8));

        var again = PdfOperation.Load(pdf, "user").Sign(Options()).ToArray();
        Assert.True(again.AsSpan().StartsWith(pdf));
        Assert.Equal(2, Check(again, "user").Count);
    }

    [Fact]
    public void Other_operations_come_first_whatever_the_order_of_the_calls()
    {
        var pdf = PdfOperation.Load(Document(3)).Sign(Options()).TakePages("2").ToArray();
        Assert.True(Assert.Single(Check(pdf)).WholeFile);
        Assert.Equal("Contract 2", PdfRasterizer.PageText(pdf, 0).Trim());
        Assert.Equal(1, PdfRasterizer.PageCount(pdf));
    }

    [Fact]
    public void Changing_a_signed_document_and_signing_it_again_is_refused()
    {
        var signed = PdfOperation.Load(Document(2)).Sign(Options()).ToArray();
        var error = Assert.Throws<PdfOperationException>(() => PdfOperation.Load(signed).TakePages("1").Sign(Options()).ToArray());
        Assert.Contains("signed already", error.Message);
        Assert.Single(Check(PdfOperation.Load(signed).FlattenForm().Sign(Options()).ToArray()));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void Appearance_is_drawn_upright_at_its_place(int rotate)
    {
        var file = new RawPdf()
            .Object(1, "<</Type/Catalog/Pages 2 0 R>>")
            .Object(2, "<</Type/Pages/Kids[3 0 R]/Count 1>>")
            .Object(3, $"<</Type/Page/Parent 2 0 R/MediaBox[20 30 320 430]/Rotate {rotate}/Resources<<>>>>")
            .Finish();
        var options = Options();
        options.Place = new PdfSignaturePlace(1, 40, 60, 100, 50);
        options.Appearance = box => box.Row(row =>
        {
            row.Relative().Background(Color.FromHex("#FF0000"));
            row.Relative().Background(Color.FromHex("#0000FF"));
        });
        var pdf = PdfOperation.Load(file).Sign(options).ToArray();
        Assert.Single(Check(pdf));
        var page = PdfRasterizer.Render(pdf, 0, 2, annotations: true);
        Assert.Equal((255, 0, 0), page.Pixel(2 * 50, 2 * 85));
        Assert.Equal((0, 0, 255), page.Pixel(2 * 130, 2 * 85));
        Assert.Equal((255, 255, 255), page.Pixel(2 * 35, 2 * 85));
        Assert.Equal((255, 255, 255), page.Pixel(2 * 145, 2 * 85));
        Assert.Equal((255, 255, 255), page.Pixel(2 * 90, 2 * 55));
        Assert.Equal((255, 255, 255), page.Pixel(2 * 90, 2 * 115));
    }

    [Fact]
    public void Signature_in_a_tagged_document_is_part_of_the_structure()
    {
        var document = new PdfDocument { Tagged = true }.AddPage(p => p.Content.SemanticHeading1().Text("Contract"));
        var options = Options();
        options.Place = new PdfSignaturePlace(1, 50, 200, 200, 60);
        var pdf = PdfOperation.Load(document).Sign(options).ToArray();
        Assert.Single(Check(pdf));

        var reader = new PdfReader(pdf, null);
        var page = (PdfDict)reader.Pages[0].Resolve();
        Assert.Equal("S", page.GetName("Tabs"));
        var widget = FormTree.Read(reader.Catalog, reader.Pages)[0].Widgets[0];
        Assert.Equal("Signature: Ana Kovač", PdfText.Decode((widget.Get("TU") as PdfStr)?.Value));
        var root = reader.Catalog.GetDict("StructTreeRoot")!;
        var elements = (root.Get("K") is PdfArr array ? (PdfDict)array[0].Resolve() : root.GetDict("K")!).GetArr("K")!;
        var form = (PdfDict)elements[elements.Count - 1].Resolve();
        Assert.Equal("Form", form.GetName("S"));
        Assert.Same(widget, form.GetDict("K")!.GetDict("Obj"));
        Assert.True(root.GetInt("ParentTreeNextKey") > widget.GetInt("StructParent"));
    }

    [Fact]
    public void Default_appearance_contains_the_signer_and_the_reason()
    {
        var options = Options();
        options.Reason = "Approved";
        options.Place = new PdfSignaturePlace(1, 50, 200, 200, 60);
        var pdf = PdfOperation.Load(Document()).Sign(options).ToArray();
        // Flattened, the text of the signature is part of the page.
        var text = PdfRasterizer.PageText(PdfOperation.Load(pdf).FlattenForm().ToArray(), 0);
        Assert.Contains("Digitally signed by Ana Kovač", text);
        Assert.Contains("2026-05-04 13:30:00 +02:00", text);
        Assert.Contains("Reason: Approved", text);
    }

    [Fact]
    public void Empty_field_of_the_form_is_signed_and_a_signed_one_is_not()
    {
        var form = new RawPdf()
            .Object(1, "<</Type/Catalog/Pages 2 0 R/AcroForm 5 0 R>>")
            .Object(2, "<</Type/Pages/Kids[3 0 R]/Count 1>>")
            .Object(3, "<</Type/Page/Parent 2 0 R/MediaBox[0 0 300 400]/Resources<<>>/Annots[4 0 R 6 0 R]>>")
            .Object(4, "<</Type/Annot/Subtype/Widget/FT/Sig/T(buyer)/Rect[50 50 150 100]>>")
            .Object(5, "<</Fields[4 0 R 6 0 R]/NeedAppearances true>>")
            .Object(6, "<</Type/Annot/Subtype/Widget/FT/Tx/T(note)/Rect[50 150 150 170]>>")
            .Finish();
        PdfSignatureOptions For(string field)
        {
            var options = Options();
            options.FieldName = field;
            options.Appearance = box => box.Background(Color.FromHex("#00FF00"));
            return options;
        }
        var pdf = PdfOperation.Load(form).Sign(For("buyer")).ToArray();
        Assert.True(pdf.AsSpan().StartsWith(form));
        Assert.Equal("buyer", Assert.Single(Check(pdf)).Name);
        Assert.Equal((0, 255, 0), PdfRasterizer.Render(pdf, 0, 1, annotations: true).Pixel(100, 325));
        Assert.Contains("signed already", Assert.Throws<PdfOperationException>(() => PdfOperation.Load(pdf).Sign(For("buyer")).ToArray()).Message);
        Assert.Contains("not a signature field", Assert.Throws<PdfOperationException>(() => PdfOperation.Load(form).Sign(For("note")).ToArray()).Message);
        Assert.Equal(["buyer", "seller"], Check(PdfOperation.Load(pdf).Sign(For("seller")).ToArray()).Select(f => f.Name));
    }

    [Fact]
    public void Filled_form_can_be_signed()
    {
        var form = new RawPdf()
            .Object(1, "<</Type/Catalog/Pages 2 0 R/AcroForm<</Fields[4 0 R 5 0 R]>>>>")
            .Object(2, "<</Type/Pages/Kids[3 0 R]/Count 1>>")
            .Object(3, "<</Type/Page/Parent 2 0 R/MediaBox[0 0 300 400]/Resources<<>>/Annots[4 0 R 5 0 R]>>")
            .Object(4, "<</Type/Annot/Subtype/Widget/FT/Tx/T(name)/Rect[50 150 150 170]>>")
            .Object(5, "<</Type/Annot/Subtype/Widget/FT/Sig/T(sig)/Rect[50 50 150 100]>>")
            .Finish();
        var options = Options();
        options.FieldName = "sig";
        var pdf = PdfOperation.Load(form).SetField("name", "Ivo").Sign(options).ToArray();
        Assert.Equal("sig", Assert.Single(Check(pdf)).Name);
        Assert.Equal("Ivo", PdfOperation.Load(pdf).FormFields.Single(f => f.Name == "name").Value);
    }

    [Fact]
    public void Key_in_another_place_signs_through_a_function()
    {
        using var publicOnly = X509CertificateLoader.LoadCertificate(Rsa.RawData);
        Assert.Contains("private key", Assert.Throws<ArgumentException>(() => PdfOperation.Load(Document()).Sign(Options(publicOnly))).Message);
        var options = Options(publicOnly);
        options.SignData = (data, hash) => Rsa.GetRSAPrivateKey()!.SignData(data, hash, RSASignaturePadding.Pkcs1);
        Assert.Single(Check(PdfOperation.Load(Document()).Sign(options).ToArray()));
    }

    // ---- Time stamps ----------------------------------------------------------------------------------------

    /// <summary>Whole seconds, within the time in which the certificates are valid.</summary>
    private static readonly DateTimeOffset StampTime = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

    /// <summary>A small time stamp server: answers a request like a real one.</summary>
    private static byte[] Answer(byte[] request, X509Certificate2 server, bool wrongImprint = false, bool wrongNonce = false, int status = 0)
    {
        Assert.True(Rfc3161TimestampRequest.TryDecode(request, out var asked, out _));
        var info = new AsnWriter(AsnEncodingRules.DER);
        using (info.PushSequence())
        {
            info.WriteInteger(1);
            info.WriteObjectIdentifier("1.2.3.4");
            using (info.PushSequence())
            {
                using (info.PushSequence())
                    info.WriteObjectIdentifier(asked!.HashAlgorithmId.Value!);
                info.WriteOctetString(wrongImprint ? new byte[32] : asked.GetMessageHash().Span);
            }
            info.WriteInteger(4711);
            info.WriteGeneralizedTime(StampTime);
            info.WriteInteger(wrongNonce ? new byte[] { 1 } : asked.GetNonce()!.Value.Span);
        }
        var cms = new SignedCms(new ContentInfo(new Oid("1.2.840.113549.1.9.16.1.4"), info.Encode()));
        var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, server) { DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1"), IncludeOption = X509IncludeOption.EndCertOnly };
        var certificateId = new AsnWriter(AsnEncodingRules.DER);
        using (certificateId.PushSequence())
        using (certificateId.PushSequence())
        using (certificateId.PushSequence())
            certificateId.WriteOctetString(SHA256.HashData(server.RawData));
        signer.SignedAttributes.Add(new AsnEncodedData("1.2.840.113549.1.9.16.2.47", certificateId.Encode()));
        cms.ComputeSignature(signer);
        var response = new AsnWriter(AsnEncodingRules.DER);
        using (response.PushSequence())
        {
            using (response.PushSequence())
                response.WriteInteger(status);
            if (status == 0)
                response.WriteEncodedValue(cms.Encode());
        }
        return response.Encode();
    }

    [Fact]
    public void Time_stamp_confirms_the_signature()
    {
        using var server = Certificate(RSA.Create(2048), "Time", timestamps: true);
        var options = Options();
        options.TimestampRequest = request => Answer(request, server);
        var signer = Assert.Single(Check(PdfOperation.Load(Document()).Sign(options).ToArray())).Cms.SignerInfos[0];
        var token = Assert.Single(signer.UnsignedAttributes.Cast<CryptographicAttributeObject>(), a => a.Oid.Value == "1.2.840.113549.1.9.16.2.14").Values[0].RawData;
        Assert.True(Rfc3161TimestampToken.TryDecode(token, out var stamp, out _));
        Assert.True(stamp!.VerifySignatureForSignerInfo(signer, out _));
        Assert.Equal(StampTime, stamp.TokenInfo.Timestamp);
    }

    [Fact]
    public void Time_stamp_that_does_not_belong_to_the_signature_is_refused()
    {
        using var server = Certificate(RSA.Create(2048), "Time", timestamps: true);
        string Error(Func<byte[], byte[]> answer)
        {
            var options = Options();
            options.TimestampRequest = answer;
            return Assert.Throws<PdfOperationException>(() => PdfOperation.Load(Document()).Sign(options).ToArray()).Message;
        }
        Assert.Contains("other data", Error(r => Answer(r, server, wrongImprint: true)));
        Assert.Contains("another request", Error(r => Answer(r, server, wrongNonce: true)));
        Assert.Contains("status 2", Error(r => Answer(r, server, status: 2)));
        Assert.Contains("cannot be read", Error(_ => "<html>"u8.ToArray()));
    }

    [Fact]
    public void Large_answer_of_the_time_stamp_server_gets_more_room()
    {
        using var server = Certificate(RSA.Create(2048), new string('x', 9000) , timestamps: true);
        var options = Options();
        options.TimestampRequest = request => Answer(request, server);
        Assert.Single(Check(PdfOperation.Load(Document()).Sign(options).ToArray()));
    }

    // ---- Wrong use -------------------------------------------------------------------------------------------

    [Fact]
    public void Wrong_options_are_reported()
    {
        var operation = PdfOperation.Load(Document());
        Assert.Throws<ArgumentException>(() => operation.Sign(new PdfSignatureOptions()));
        var options = Options();
        options.Place = new PdfSignaturePlace(1, 0, 0, 0, 10);
        Assert.Throws<ArgumentException>(() => operation.Sign(options));
        options.Place = new PdfSignaturePlace(2, 0, 0, 10, 10);
        Assert.Contains("page 2", Assert.Throws<PdfOperationException>(() => PdfOperation.Load(Document()).Sign(options).ToArray()).Message);
        options.Place = new PdfSignaturePlace(1, 0, 0, 10, 10);
        options.Appearance = box => box.MinHeight(500).Text("x");
        Assert.Contains("appearance", Assert.Throws<PdfOperationException>(() => PdfOperation.Load(Document()).Sign(options).ToArray()).Message);
        var md5 = Options();
        md5.HashAlgorithm = HashAlgorithmName.MD5;
        Assert.Contains("SHA-256", Assert.Throws<PdfOperationException>(() => PdfOperation.Load(Document()).Sign(md5).ToArray()).Message);
    }

    [Fact]
    public void Certificate_that_has_expired_or_is_not_valid_yet_is_refused()
    {
        var now = DateTimeOffset.UtcNow;
        var expired = Certificate(RSA.Create(2048), "Old", from: now.AddYears(-2), until: now.AddDays(-1));
        var early = Certificate(RSA.Create(2048), "New", from: now.AddDays(1));
        var operation = PdfOperation.Load(Document());

        Assert.Contains("has expired", Assert.Throws<ArgumentException>(() => operation.Sign(new() { Certificate = expired })).Message);
        Assert.Contains("is not valid yet", Assert.Throws<ArgumentException>(() => operation.Sign(new() { Certificate = early })).Message);
        // A date inside the validity does not help, and a valid certificate cannot sign for a time outside its own.
        Assert.Contains("has expired", Assert.Throws<ArgumentException>(() => operation.Sign(new() { Certificate = expired, SigningTime = now.AddYears(-1) })).Message);
        Assert.Contains("is not valid yet", Assert.Throws<ArgumentException>(() => operation.Sign(new() { Certificate = Rsa, SigningTime = Time.AddYears(-1) })).Message);
        Assert.Contains("has expired", Assert.Throws<ArgumentException>(() => operation.Sign(new() { Certificate = Rsa, SigningTime = now.AddYears(2) })).Message);
    }

    [Fact]
    public void Certificate_that_expires_between_the_call_and_writing_is_refused()
    {
        var options = Options();
        var operation = PdfOperation.Load(Document()).Sign(options);
        var now = DateTimeOffset.UtcNow;
        options.Certificate = Certificate(RSA.Create(2048), "Old", from: now.AddYears(-2), until: now.AddDays(-1));
        Assert.Contains("has expired", Assert.Throws<ArgumentException>(() => operation.ToArray()).Message);
    }

    /// <summary>A signed document whose signature has rules for later changes (the rules are read, not checked, by the library).</summary>
    private static byte[] WithRules(string rules, string catalog = "", string field = "") => System.Text.Encoding.Latin1.GetBytes($"""
        %PDF-1.7
        1 0 obj<</Type/Catalog/Pages 2 0 R/AcroForm<</SigFlags 3/Fields[4 0 R 6 0 R]>>{catalog}>>endobj
        2 0 obj<</Type/Pages/Count 1/Kids[3 0 R]>>endobj
        3 0 obj<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]/Annots[4 0 R 6 0 R]>>endobj
        4 0 obj<</Type/Annot/Subtype/Widget/FT/Sig/T(Author)/V 5 0 R/Rect[0 0 0 0]/P 3 0 R{field}>>endobj
        5 0 obj<</Type/Sig/Filter/Adobe.PPKLite/SubFilter/adbe.pkcs7.detached/Contents<00>/ByteRange[0 1 2 3]{rules}>>endobj
        6 0 obj<</Type/Annot/Subtype/Widget/FT/Sig/T(Customer)/Rect[0 0 0 0]/P 3 0 R>>endobj
        """ + "\n");

    private static byte[] Appendable(byte[] objects)
    {
        // A cross-reference table, so that the file can be extended.
        var text = System.Text.Encoding.Latin1.GetString(objects).ReplaceLineEndings("\n");
        var table = new System.Text.StringBuilder("xref\n0 7\n0000000000 65535 f \n");
        for (var i = 1; i <= 6; i++)
            table.Append($"{text.IndexOf($"\n{i} 0 obj", StringComparison.Ordinal) + 1:D10} 00000 n \n");
        return System.Text.Encoding.Latin1.GetBytes($"{text}{table}trailer<</Size 7/Root 1 0 R>>\nstartxref\n{text.Length}\n%%EOF\n");
    }

    private static string DocMdp(string permission) =>
        $"/Reference[<</Type/SigRef/TransformMethod/DocMDP/TransformParams<</Type/TransformParams{permission}/V/1.2>>>>]";

    [Theory]
    [InlineData("/P 1", "/Perms<</DocMDP 5 0 R>>", "")] // certified, no changes allowed
    [InlineData("/P 1", "", "")] // an approval that locks the document
    [InlineData("/P 2", "", "/Lock<</Type/SigFieldLock/Action/All/P 1>>")]
    public void Document_that_forbids_changes_is_not_signed(string permission, string catalog, string field)
    {
        var file = Appendable(WithRules(DocMdp(permission), catalog, field));
        foreach (var name in new[] { null, "Customer" })
        {
            var options = Options();
            options.FieldName = name;
            var error = Assert.Throws<PdfOperationException>(() => PdfOperation.Load(file).Sign(options).ToArray());
            Assert.Contains("'Author' forbids all later changes (DocMDP, level 1)", error.Message);
        }
    }

    [Theory]
    [InlineData("/P 2")]
    [InlineData("/P 3")]
    [InlineData("")] // the default is 2
    public void Certified_document_that_allows_signatures_is_signed(string permission)
    {
        var file = Appendable(WithRules(DocMdp(permission), "/Perms<</DocMDP 5 0 R>>"));
        foreach (var name in new[] { null, "Customer" })
        {
            var options = Options();
            options.FieldName = name;
            var pdf = PdfOperation.Load(file).Sign(options).ToArray();
            Assert.True(pdf.AsSpan().StartsWith(file));
            var reader = new PdfReader(pdf, null);
            Assert.Equal(2, FormTree.Read(reader.Catalog, reader.Pages).Count(f => f.Inherited("V") is PdfDict));
        }
    }

    [Theory]
    [InlineData("/Action/All", true)]
    [InlineData("/Action/Include/Fields[(Customer)]", true)]
    [InlineData("/Action/Include/Fields[(Other)]", false)]
    [InlineData("/Action/Exclude/Fields[(Customer)]", false)]
    public void Field_locked_by_an_earlier_signature_is_not_signed(string rule, bool locked)
    {
        var file = Appendable(WithRules($"/Reference[<</TransformMethod/FieldMDP/TransformParams<<{rule}/V/1.2>>>>]"));
        var options = Options();
        options.FieldName = "Customer";
        var operation = PdfOperation.Load(file).Sign(options);
        if (locked)
            Assert.Contains("'Customer' cannot be signed", Assert.Throws<PdfOperationException>(() => operation.ToArray()).Message);
        else
            Assert.True(operation.ToArray().AsSpan().StartsWith(file));
    }

    [Fact]
    public void Damaged_file_is_written_anew_and_signed()
    {
        var file = Document();
        var damaged = file[..^30]; // without startxref
        Assert.Single(Check(PdfOperation.Load(damaged).Sign(Options()).ToArray()));
    }
}
