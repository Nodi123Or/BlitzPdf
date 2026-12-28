using System.Formats.Asn1;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace BlitzPdf.Operations;

/// <summary>
/// A detached CMS signature (RFC 5652) with the attributes of PAdES baseline (ETSI EN 319 142-1): level B-B, and B-T
/// with a time stamp (RFC 3161).
/// </summary>
internal static class CmsSignature
{
    private const string Data = "1.2.840.113549.1.7.1", SignedData = "1.2.840.113549.1.7.2",
        ContentType = "1.2.840.113549.1.9.3", MessageDigest = "1.2.840.113549.1.9.4",
        SigningCertificateV2 = "1.2.840.113549.1.9.16.2.47", TimeStampToken = "1.2.840.113549.1.9.16.2.14", TimeStampInfo = "1.2.840.113549.1.9.16.1.4",
        Sha256 = "2.16.840.1.101.3.4.2.1", Sha384 = "2.16.840.1.101.3.4.2.2", Sha512 = "2.16.840.1.101.3.4.2.3",
        RsaKey = "1.2.840.113549.1.1.1", EcKey = "1.2.840.10045.2.1";

    /// <param name="content">Hash algorithm → hash of the signed bytes of the file.</param>
    public static byte[] Create(PdfSignatureOptions options, Func<HashAlgorithmName, byte[]> content)
    {
        var certificate = options.Certificate!;
        var hash = Algorithm(certificate, options);
        var attributes = Attributes(certificate, hash, content(hash));

        // The attributes are signed as a SET, and stored with another tag.
        var signature = SignData(options, attributes, hash);
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(SignedData);
            using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
            using (writer.PushSequence())
            {
                writer.WriteInteger(1);
                using (writer.PushSetOf())
                    Digest(writer, hash);
                using (writer.PushSequence())
                    writer.WriteObjectIdentifier(Data);
                using (writer.PushSetOf(new Asn1Tag(TagClass.ContextSpecific, 0)))
                {
                    var written = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var c in options.AdditionalCertificates.Prepend(certificate))
                        if (written.Add(c.Thumbprint))
                            writer.WriteEncodedValue(c.RawData);
                }
                using (writer.PushSetOf())
                using (writer.PushSequence())
                {
                    writer.WriteInteger(1);
                    using (writer.PushSequence())
                    {
                        writer.WriteEncodedValue(certificate.IssuerName.RawData);
                        writer.WriteInteger(certificate.SerialNumberBytes.Span);
                    }
                    Digest(writer, hash);
                    attributes[0] = 0xA0;
                    writer.WriteEncodedValue(attributes);
                    using (writer.PushSequence())
                    {
                        writer.WriteObjectIdentifier(SignatureAlgorithm(certificate, hash));
                        if (certificate.PublicKey.Oid.Value == RsaKey)
                            writer.WriteNull();
                    }
                    writer.WriteOctetString(signature);
                    if (options.TimestampServer is not null || options.TimestampRequest is not null)
                    {
                        using (writer.PushSetOf(new Asn1Tag(TagClass.ContextSpecific, 1)))
                        using (writer.PushSequence())
                        {
                            writer.WriteObjectIdentifier(TimeStampToken);
                            using (writer.PushSetOf())
                                writer.WriteEncodedValue(Timestamp(options, signature));
                        }
                    }
                }
            }
        }
        return writer.Encode();
    }

    /// <summary>The certificate can sign; otherwise an error that says what is missing.</summary>
    public static void Check(PdfSignatureOptions options)
    {
        var certificate = options.Certificate ?? throw new ArgumentException("A signature needs a Certificate.", nameof(options));
        if (certificate.PublicKey.Oid.Value is not (RsaKey or EcKey))
            throw new ArgumentException($"The certificate has a key of the kind {certificate.PublicKey.Oid.FriendlyName ?? certificate.PublicKey.Oid.Value}; signatures need an RSA or ECDSA key.", nameof(options));
        if (!certificate.HasPrivateKey && options.SignData is null)
            throw new ArgumentException("The certificate has no private key. Load it with its key (for example from a .pfx file), or set SignData when the key is in another place.", nameof(options));

        // Both times count: with only the given one, an expired certificate could still sign by dating the signature back.
        var (from, until) = (certificate.NotBefore.ToUniversalTime(), certificate.NotAfter.ToUniversalTime());
        foreach (var time in new[] { DateTimeOffset.UtcNow, options.SigningTime ?? DateTimeOffset.UtcNow })
        {
            var what = time.UtcDateTime > until ? "has expired" : time.UtcDateTime < from ? "is not valid yet" : null;
            if (what is not null)
                throw new ArgumentException(string.Create(CultureInfo.InvariantCulture,
                    $"The certificate {what}: it is valid from {from:yyyy-MM-dd HH:mm} to {until:yyyy-MM-dd HH:mm} UTC, and the time of signing is {time.UtcDateTime:yyyy-MM-dd HH:mm} UTC. Viewers would show the signature as invalid."), nameof(options));
        }
    }

    private static HashAlgorithmName Algorithm(X509Certificate2 certificate, PdfSignatureOptions options)
    {
        if (options.HashAlgorithm is { } chosen)
            return chosen;
        // An elliptic curve is used with a hash of its size.
        using var curve = certificate.GetECDsaPublicKey();
        return curve?.KeySize switch { > 384 => HashAlgorithmName.SHA512, > 256 => HashAlgorithmName.SHA384, _ => HashAlgorithmName.SHA256 };
    }

    private static byte[] SignData(PdfSignatureOptions options, byte[] data, HashAlgorithmName hash)
    {
        if (options.SignData is { } external)
            return external(data, hash) ?? throw new InvalidOperationException("SignData returned no signature.");
        using var rsa = options.Certificate!.GetRSAPrivateKey();
        if (rsa is not null)
            return rsa.SignData(data, hash, RSASignaturePadding.Pkcs1);
        using var ecdsa = options.Certificate!.GetECDsaPrivateKey();
        return ecdsa?.SignData(data, hash, DSASignatureFormat.Rfc3279DerSequence)
            ?? throw new PdfOperationException("The private key of the certificate cannot be used.");
    }

    private static string DigestOid(HashAlgorithmName hash) => hash.Name switch
    {
        "SHA256" => Sha256,
        "SHA384" => Sha384,
        "SHA512" => Sha512,
        _ => throw new PdfOperationException($"Signatures use SHA-256, SHA-384 or SHA-512, not {hash.Name}."),
    };

    private static string SignatureAlgorithm(X509Certificate2 certificate, HashAlgorithmName hash) => (certificate.PublicKey.Oid.Value == RsaKey, hash.Name) switch
    {
        (true, "SHA256") => "1.2.840.113549.1.1.11",
        (true, "SHA384") => "1.2.840.113549.1.1.12",
        (true, _) => "1.2.840.113549.1.1.13",
        (false, "SHA256") => "1.2.840.10045.4.3.2",
        (false, "SHA384") => "1.2.840.10045.4.3.3",
        _ => "1.2.840.10045.4.3.4",
    };

    private static void Digest(AsnWriter writer, HashAlgorithmName hash)
    {
        using (writer.PushSequence())
            writer.WriteObjectIdentifier(DigestOid(hash));
    }

    private static byte[] Attributes(X509Certificate2 certificate, HashAlgorithmName hash, byte[] digest)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSetOf())
        {
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier(ContentType);
                using (writer.PushSetOf())
                    writer.WriteObjectIdentifier(Data);
            }
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier(MessageDigest);
                using (writer.PushSetOf())
                    writer.WriteOctetString(digest);
            }
            // Which certificate signed: without it, another one with the same key could take its place (RFC 5035).
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier(SigningCertificateV2);
                using (writer.PushSetOf())
                using (writer.PushSequence())
                using (writer.PushSequence())
                using (writer.PushSequence())
                {
                    if (hash != HashAlgorithmName.SHA256) // the default is not written
                        Digest(writer, hash);
                    writer.WriteOctetString(HashOf(hash, certificate.RawData));
                    using (writer.PushSequence())
                    {
                        using (writer.PushSequence())
                        using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 4)))
                            writer.WriteEncodedValue(certificate.IssuerName.RawData);
                        writer.WriteInteger(certificate.SerialNumberBytes.Span);
                    }
                }
            }
        }
        return writer.Encode();
    }

    private static byte[] HashOf(HashAlgorithmName hash, byte[] data)
    {
        using var incremental = IncrementalHash.CreateHash(hash);
        incremental.AppendData(data);
        return incremental.GetHashAndReset();
    }

    // ---- Time stamps (RFC 3161) --------------------------------------------------------------------------------

    private static readonly Lazy<HttpClient> Http = new(() => new HttpClient
    {
        Timeout = TimeSpan.FromSeconds(30),
        MaxResponseContentBufferSize = 1 << 20, // a time stamp has a few kilobytes
    });

    private static byte[] Timestamp(PdfSignatureOptions options, byte[] signature)
    {
        var imprint = SHA256.HashData(signature);
        var nonce = RandomNumberGenerator.GetBytes(8);
        nonce[0] = (byte)(nonce[0] & 0x7F | 0x40); // positive, and always eight bytes
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteInteger(1);
            using (writer.PushSequence())
            {
                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier(Sha256);
                    writer.WriteNull();
                }
                writer.WriteOctetString(imprint);
            }
            writer.WriteInteger(nonce);
            writer.WriteBoolean(true); // with the certificate of the server
        }
        var request = writer.Encode();
        var response = options.TimestampRequest is { } own ? own(request) : Send(options.TimestampServer!, request);
        return Token(response, imprint, nonce);
    }

    private static byte[] Send(Uri server, byte[] request)
    {
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, server) { Content = new ByteArrayContent(request) };
            message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/timestamp-query");
            using var response = Http.Value.Send(message);
            response.EnsureSuccessStatusCode();
            using var body = response.Content.ReadAsStream();
            using var copy = new MemoryStream();
            body.CopyTo(copy);
            return copy.ToArray();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            throw new PdfOperationException($"The time stamp server {server} did not answer the request: {e.Message}", e);
        }
    }

    /// <summary>The token of a response, after checking that it was made for this signature.</summary>
    private static byte[] Token(byte[] response, byte[] imprint, byte[] nonce)
    {
        try
        {
            var body = new AsnReader(response, AsnEncodingRules.BER).ReadSequence();
            var status = body.ReadSequence();
            if (!status.TryReadInt32(out var code) || code is not (0 or 1))
                throw new PdfOperationException($"The time stamp server refused the request (status {code}).");
            var token = body.ReadEncodedValue().ToArray();

            var content = new AsnReader(token, AsnEncodingRules.BER).ReadSequence();
            if (content.ReadObjectIdentifier() != SignedData)
                throw new PdfOperationException("The answer of the time stamp server is not a time stamp.");
            var signed = content.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0)).ReadSequence();
            signed.ReadInteger();
            signed.ReadSetOf();
            var encapsulated = signed.ReadSequence();
            if (encapsulated.ReadObjectIdentifier() != TimeStampInfo)
                throw new PdfOperationException("The answer of the time stamp server is not a time stamp.");
            var info = new AsnReader(encapsulated.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0)).ReadOctetString(), AsnEncodingRules.BER).ReadSequence();
            info.ReadInteger();
            info.ReadObjectIdentifier();
            var stamped = info.ReadSequence();
            stamped.ReadSequence();
            if (!stamped.ReadOctetString().AsSpan().SequenceEqual(imprint))
                throw new PdfOperationException("The time stamp belongs to other data.");
            while (info.HasData)
            {
                if (info.PeekTag().HasSameClassAndValue(Asn1Tag.Integer) && info.PeekTag().TagClass == TagClass.Universal)
                {
                    // The serial number comes first, the nonce after the time.
                    var value = info.ReadIntegerBytes();
                    if (!info.HasData || info.PeekTag().TagClass == TagClass.ContextSpecific)
                        if (!value.Span.SequenceEqual(nonce))
                            throw new PdfOperationException("The time stamp is the answer to another request.");
                }
                else
                {
                    info.ReadEncodedValue();
                }
            }
            return token;
        }
        catch (AsnContentException e)
        {
            throw new PdfOperationException("The answer of the time stamp server cannot be read.", e);
        }
    }
}
