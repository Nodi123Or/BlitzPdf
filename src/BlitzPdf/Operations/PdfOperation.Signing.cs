using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using BlitzPdf.Operations;

namespace BlitzPdf;

/// <summary>A digital signature for <see cref="PdfOperation.Sign"/>.</summary>
public sealed class PdfSignatureOptions
{
    /// <summary>The certificate of the signer with its private key (RSA or ECDSA).</summary>
    public X509Certificate2? Certificate { get; set; }

    /// <summary>
    /// The certificates between the signer's and the root, stored in the file so that the signature can be checked
    /// without looking for them.
    /// </summary>
    public IReadOnlyList<X509Certificate2> AdditionalCertificates { get; set; } = [];

    /// <summary>
    /// Signs with a key that <see cref="Certificate"/> does not contain (a smart card, a cloud service): gets the data
    /// and the hash algorithm, and returns the RSA signature (PKCS #1) or the ECDSA signature (DER).
    /// </summary>
    public Func<byte[], HashAlgorithmName, byte[]>? SignData { get; set; }

    /// <summary>SHA-256, SHA-384 or SHA-512; null = SHA-256, or the one that fits the curve of an ECDSA key.</summary>
    public HashAlgorithmName? HashAlgorithm { get; set; }

    /// <summary>
    /// A time stamp server (RFC 3161), which confirms when the document was signed. It gets a hash of the signature,
    /// not the document. Null = the signature only has the time of this computer.
    /// </summary>
    public Uri? TimestampServer { get; set; }

    /// <summary>
    /// Instead of <see cref="TimestampServer"/>, for a server with a login: sends the request (application/timestamp-query)
    /// and returns the answer (application/timestamp-reply).
    /// </summary>
    public Func<byte[], byte[]>? TimestampRequest { get; set; }

    /// <summary>The time of signing; null = now. The certificate must be valid at this time, and also now.</summary>
    public DateTimeOffset? SigningTime { get; set; }

    /// <summary>The name of the signer; null = the name in the certificate.</summary>
    public string? Name { get; set; }

    /// <summary>Why the document is signed.</summary>
    public string? Reason { get; set; }

    /// <summary>Where the document is signed.</summary>
    public string? Location { get; set; }

    /// <summary>How to reach the signer.</summary>
    public string? ContactInfo { get; set; }

    /// <summary>
    /// The signature field. An empty field with this name is used where the form has it; otherwise a new one is added.
    /// Null = a new field.
    /// </summary>
    public string? FieldName { get; set; }

    /// <summary>
    /// Draws the signature on a page: the page (starting at 1) and the place in points from the top left corner. Null =
    /// the signature is only listed by the viewer. An existing field has its own place.
    /// </summary>
    public PdfSignaturePlace? Place { get; set; }

    /// <summary>What is drawn at the place; null = name, reason, location and time as text.</summary>
    public Action<Box>? Appearance { get; set; }
}

/// <summary>Where a signature is drawn; see <see cref="PdfSignatureOptions.Place"/>.</summary>
/// <param name="Page">The page, starting at 1.</param>
/// <param name="X">Distance from the left edge of the page in points.</param>
/// <param name="Y">Distance from the top edge of the page in points.</param>
/// <param name="Width">Width in points.</param>
/// <param name="Height">Height in points.</param>
public sealed record PdfSignaturePlace(int Page, double X, double Y, double Width, double Height);

public sealed partial class PdfOperation
{
    private readonly List<PdfSignatureOptions> _signatures = [];

    /// <summary>
    /// Signs the document (PAdES, ISO 32000: viewers show that it was not changed, and by whom it was signed). The
    /// signature is made when the result is written, after all other operations, whatever the order of the calls. Several
    /// calls give several signatures.
    /// <code>
    /// PdfOperation.LoadFile("contract.pdf")
    ///     .Sign(new PdfSignatureOptions
    ///     {
    ///         Certificate = X509CertificateLoader.LoadPkcs12FromFile("signer.pfx", password),
    ///         Reason = "Approved",
    ///         Place = new PdfSignaturePlace(Page: 1, X: 350, Y: 700, Width: 180, Height: 60),
    ///     })
    ///     .Save("contract-signed.pdf");
    /// </code>
    /// A document that is only signed is extended and not written anew, so earlier signatures stay valid. Together with
    /// other operations that is not possible: signing then fails if the document has a signature already. It also fails
    /// (<see cref="PdfOperationException"/>, when the result is written) if an earlier signature forbids all later changes.
    /// </summary>
    /// <remarks>Experimental: details may still change until version 1.0.</remarks>
    /// <exception cref="ArgumentException">There is no certificate, it cannot sign, or it has expired or is not valid yet.</exception>
    public PdfOperation Sign(PdfSignatureOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        CmsSignature.Check(options);
        if (options.Place is { } place && !(place.Width > 0 && place.Height > 0 && double.IsFinite(place.X + place.Y + place.Width + place.Height)))
            throw new ArgumentException("The place of a signature needs a width and a height.", nameof(options));
        _signatures.Add(options);
        return this;
    }

    /// <summary>Set by every operation that changes the document in a way that needs a new file.</summary>
    private bool _changed;

    private PdfOperation Changed()
    {
        _changed = true;
        return this;
    }

    private void WriteSigned(Stream output, CancellationToken cancellationToken)
    {
        byte[] file;
        var password = _password;
        if (!_changed && _primary.CanAppend)
        {
            file = _original;
        }
        else
        {
            if (Guarded(() => FormTree.Read(_primary.Catalog, _pages)).Any(f => f.Kind == PdfFormFieldKind.Signature && f.Inherited("V") is PdfDict))
                throw new PdfOperationException("The document is signed already, and the other operations would make that signature invalid. " +
                    "Sign it without other operations, or remove the signature first with FlattenForm.");
            using var memory = new MemoryStream();
            WriteFile(memory, cancellationToken);
            file = memory.ToArray();
            if (_encrypt is not null)
                password = string.IsNullOrEmpty(_encrypt.OwnerPassword) ? _encrypt.UserPassword : _encrypt.OwnerPassword;
        }
        foreach (var signature in _signatures)
        {
            cancellationToken.ThrowIfCancellationRequested();
            file = SignatureWriter.Append(file, password, signature);
        }
        output.Write(file);
    }
}
