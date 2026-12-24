using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace BlitzPdf.Operations;

internal enum CryptMethod : byte
{
    None,
    Rc4,
    AesV2,
    AesV3,
}

/// <summary>
/// The standard security handler (ISO 32000-2, 7.6): opens files encrypted with RC4 (40–128 bit), AES-128 and AES-256
/// (revisions 2–6) and creates the encryption dictionary and keys for a new file.
/// </summary>
internal sealed class PdfCrypt
{
    private static ReadOnlySpan<byte> Padding =>
    [
        0x28, 0xBF, 0x4E, 0x5E, 0x4E, 0x75, 0x8A, 0x41, 0x64, 0x00, 0x4E, 0x56, 0xFF, 0xFA, 0x01, 0x08,
        0x2E, 0x2E, 0x00, 0xB6, 0xD0, 0x68, 0x3E, 0x80, 0x2F, 0x0C, 0xA9, 0xFE, 0x64, 0x53, 0x69, 0x7A,
    ];

    private readonly byte[] _fileKey;
    private readonly Aes? _aes;
    // The key of the object used last: the strings of one object share it.
    private int _cachedNumber = -1;
    private int _cachedGeneration;
    private bool _cachedAes;
    private byte[] _cachedKey = [];
    private byte[]? _aesKey;

    public CryptMethod StreamMethod { get; }
    public CryptMethod StringMethod { get; }
    public bool EncryptMetadata { get; }

    /// <summary>The encryption dictionary that belongs to the key (written to the trailer).</summary>
    public PdfDict Dictionary { get; }

    /// <summary>The first file identifier, which the key of revisions 2–4 depends on.</summary>
    public byte[] Id0 { get; }

    /// <summary>The file was opened with the owner password (or the user password is also the owner password).</summary>
    public bool OwnerAuthenticated { get; private init; }

    private PdfCrypt(byte[] fileKey, CryptMethod streamMethod, CryptMethod stringMethod, bool encryptMetadata, PdfDict dictionary, byte[] id0)
    {
        _fileKey = fileKey;
        StreamMethod = streamMethod;
        StringMethod = stringMethod;
        EncryptMetadata = encryptMetadata;
        Dictionary = dictionary;
        Id0 = id0;
        if (streamMethod >= CryptMethod.AesV2 || stringMethod >= CryptMethod.AesV2)
            _aes = Aes.Create();
    }

    // ---------------------------------------------------------------- data

    private byte[] ObjectKey(int number, int generation, bool aes)
    {
        if (number == _cachedNumber && generation == _cachedGeneration && aes == _cachedAes)
            return _cachedKey;
        Span<byte> input = stackalloc byte[_fileKey.Length + 9];
        _fileKey.CopyTo(input);
        var n = _fileKey.Length;
        input[n++] = (byte)number;
        input[n++] = (byte)(number >> 8);
        input[n++] = (byte)(number >> 16);
        input[n++] = (byte)generation;
        input[n++] = (byte)(generation >> 8);
        if (aes)
        {
            "sAlT"u8.CopyTo(input[n..]);
            n += 4;
        }
        Span<byte> hash = stackalloc byte[16];
        MD5.HashData(input[..n], hash);
        _cachedKey = hash[..Math.Min(_fileKey.Length + 5, 16)].ToArray();
        _cachedNumber = number;
        _cachedGeneration = generation;
        _cachedAes = aes;
        return _cachedKey;
    }

    private byte[] KeyFor(CryptMethod method, int number, int generation) =>
        method == CryptMethod.AesV3 ? _fileKey : ObjectKey(number, generation, method == CryptMethod.AesV2);

    private Aes AesFor(CryptMethod method, int number, int generation)
    {
        var key = KeyFor(method, number, generation);
        if (!ReferenceEquals(key, _aesKey))
        {
            _aes!.Key = key;
            _aesKey = key;
        }
        return _aes!;
    }

    public byte[] DecryptString(int number, int generation, byte[] data) => Decrypt(StringMethod, number, generation, data) ?? data;

    /// <summary>The decrypted stream data, or null when the stream is not encrypted.</summary>
    public byte[]? DecryptStream(PdfStm stream, int number, int generation, ReadOnlySpan<byte> data)
    {
        var method = StreamMethod;
        if (stream.CryptFilter is { } filter)
            method = FilterMethod(Dictionary, filter, method);
        else if (IsPlainStream(stream.Dict))
            return null;
        return Decrypt(method, number, generation, data);
    }

    /// <summary>Cross-reference streams are never encrypted, and metadata only when the dictionary says so.</summary>
    public bool IsPlainStream(PdfDict dict)
    {
        var type = dict.GetName("Type");
        return type == "XRef" || (type == "Metadata" && !EncryptMetadata);
    }

    private byte[]? Decrypt(CryptMethod method, int number, int generation, ReadOnlySpan<byte> data)
    {
        switch (method)
        {
            case CryptMethod.None:
                return null;
            case CryptMethod.Rc4:
            {
                var result = new byte[data.Length];
                Rc4.Apply(KeyFor(method, number, generation), data, result);
                return result;
            }
            default:
            {
                if (data.Length < 32)
                    return []; // IV + at least one block
                var aes = AesFor(method, number, generation);
                var body = data[16..];
                body = body[..(body.Length & ~15)];
                try
                {
                    return aes.DecryptCbc(body, data[..16], PaddingMode.PKCS7);
                }
                catch (CryptographicException)
                {
                    // Invalid padding (written by a faulty producer): keep the data, like viewers do.
                    return aes.DecryptCbc(body, data[..16], PaddingMode.None);
                }
            }
        }
    }

    public byte[] Encrypt(CryptMethod method, int number, ReadOnlySpan<byte> data)
    {
        switch (method)
        {
            case CryptMethod.None:
                return data.ToArray();
            case CryptMethod.Rc4:
            {
                var result = new byte[data.Length];
                Rc4.Apply(KeyFor(method, number, 0), data, result);
                return result;
            }
            default:
            {
                var aes = AesFor(method, number, 0);
                var result = new byte[16 + (data.Length / 16 + 1) * 16];
                RandomNumberGenerator.Fill(result.AsSpan(0, 16));
                aes.EncryptCbc(data, result.AsSpan(0, 16), result.AsSpan(16), PaddingMode.PKCS7);
                return result;
            }
        }
    }

    // ---------------------------------------------------------------- opening

    /// <summary>Authenticates the password (as user, then as owner password) and derives the file key.</summary>
    public static PdfCrypt Open(PdfDict dict, byte[] id0, string? password)
    {
        if (dict.GetName("Filter") is { } handler && handler != "Standard")
            throw new PdfOperationException($"The PDF is encrypted with the unsupported security handler /{handler}.");

        var v = (int)dict.GetInt("V");
        var r = (int)dict.GetInt("R");
        var o = dict.GetBytes("O") ?? [];
        var u = dict.GetBytes("U") ?? [];
        var p = unchecked((int)dict.GetInt("P"));
        var encryptMetadata = dict.GetBool("EncryptMetadata", true);
        password ??= "";

        CryptMethod streamMethod, stringMethod;
        int keyLength;
        switch (v)
        {
            case 1:
                streamMethod = stringMethod = CryptMethod.Rc4;
                keyLength = 5;
                break;
            case 2 or 3:
                streamMethod = stringMethod = CryptMethod.Rc4;
                keyLength = (int)Math.Clamp(dict.GetInt("Length", 40) / 8, 5, 16);
                break;
            case 4 or 5:
                streamMethod = FilterMethod(dict, dict.GetName("StmF") ?? "Identity", CryptMethod.None);
                stringMethod = FilterMethod(dict, dict.GetName("StrF") ?? "Identity", CryptMethod.None);
                keyLength = v == 5 ? 32 : 16;
                if (v == 4 && dict.Get("Length") is PdfInt bits && bits.Value is >= 40 and <= 128)
                    keyLength = (int)bits.Value / 8;
                break;
            default:
                throw new PdfOperationException($"The PDF uses the unsupported encryption version {v}.");
        }
        if (r is < 2 or > 6)
            throw new PdfOperationException($"The PDF uses the unsupported encryption revision {r}.");
        if (r == 2)
            keyLength = 5;

        if (r >= 5)
        {
            if (o.Length < 48 || u.Length < 48)
                throw new PdfOperationException("The encryption dictionary of the PDF is damaged.");
            var oe = dict.GetBytes("OE") ?? [];
            var ue = dict.GetBytes("UE") ?? [];
            var pw = Utf8Password(password);
            byte[]? key = null;
            var owner = false;
            if (Hash(r, pw, u.AsSpan(32, 8), default).AsSpan().SequenceEqual(u.AsSpan(0, 32)) && ue.Length >= 32)
                key = AesNoPadding(Hash(r, pw, u.AsSpan(40, 8), default), ue.AsSpan(0, 32), encrypt: false);
            if (Hash(r, pw, o.AsSpan(32, 8), u.AsSpan(0, 48)).AsSpan().SequenceEqual(o.AsSpan(0, 32)) && oe.Length >= 32)
            {
                key = AesNoPadding(Hash(r, pw, o.AsSpan(40, 8), u.AsSpan(0, 48)), oe.AsSpan(0, 32), encrypt: false);
                owner = true;
            }
            if (key is null)
                throw WrongPassword(password);
            return new PdfCrypt(key, streamMethod, stringMethod, encryptMetadata, dict, id0) { OwnerAuthenticated = owner };
        }

        if (o.Length < 32 || u.Length < 32)
            throw new PdfOperationException("The encryption dictionary of the PDF is damaged.");
        o = o[..32];
        // The password is in PDFDocEncoding; some producers used UTF-8 for characters outside ASCII, so that is tried too.
        var padded = PadPassword(password);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var fileKey = ComputeKey(padded, o, p, id0, r, keyLength, encryptMetadata);
            if (UserMatches(fileKey, u, id0, r))
                return new PdfCrypt(fileKey, streamMethod, stringMethod, encryptMetadata, dict, id0);

            // Owner password: it decrypts /O to the (padded) user password.
            var userPadded = (byte[])o.Clone();
            var ownerKey = OwnerKey(padded, r, keyLength);
            if (r == 2)
                Rc4.Apply(ownerKey, userPadded, userPadded);
            else
            {
                var xored = new byte[ownerKey.Length];
                for (var i = 19; i >= 0; i--)
                {
                    for (var k = 0; k < xored.Length; k++)
                        xored[k] = (byte)(ownerKey[k] ^ i);
                    Rc4.Apply(xored, userPadded, userPadded);
                }
            }
            fileKey = ComputeKey(userPadded, o, p, id0, r, keyLength, encryptMetadata);
            if (UserMatches(fileKey, u, id0, r))
                return new PdfCrypt(fileKey, streamMethod, stringMethod, encryptMetadata, dict, id0) { OwnerAuthenticated = true };

            if (attempt == 0 && Ascii.IsValid(password))
                break;
            var utf8 = Encoding.UTF8.GetBytes(password);
            padded = new byte[32];
            utf8.AsSpan(0, Math.Min(32, utf8.Length)).CopyTo(padded);
            if (utf8.Length < 32)
                Padding[..(32 - utf8.Length)].CopyTo(padded.AsSpan(utf8.Length));
        }
        throw WrongPassword(password);
    }

    private static PdfPasswordException WrongPassword(string password) => new(password.Length == 0
        ? "The PDF is encrypted and needs a password."
        : "The password is not correct for this PDF.");

    private static CryptMethod FilterMethod(PdfDict encrypt, string filter, CryptMethod fallback)
    {
        if (filter == "Identity")
            return CryptMethod.None;
        var cf = encrypt.GetDict("CF")?.GetDict(filter);
        return cf?.GetName("CFM") switch
        {
            "V2" => CryptMethod.Rc4,
            "AESV2" => CryptMethod.AesV2,
            "AESV3" => CryptMethod.AesV3,
            "None" => CryptMethod.None,
            null => fallback,
            var other => throw new PdfOperationException($"The PDF uses the unsupported crypt filter method /{other}."),
        };
    }

    private static bool UserMatches(byte[] fileKey, byte[] u, byte[] id0, int r)
    {
        var expected = ComputeU(fileKey, id0, r);
        return r == 2
            ? expected.AsSpan().SequenceEqual(u.AsSpan(0, 32))
            : expected.AsSpan(0, 16).SequenceEqual(u.AsSpan(0, 16));
    }

    // ---------------------------------------------------------------- algorithms of revisions 2–4

    private static byte[] PadPassword(string password)
    {
        var result = new byte[32];
        var n = 0;
        foreach (var c in password)
        {
            if (n == 32)
                break;
            result[n++] = c <= 0xFF ? (byte)c : (byte)'?';
        }
        Padding[..(32 - n)].CopyTo(result.AsSpan(n));
        return result;
    }

    /// <summary>Algorithm 2: the file encryption key from the padded user password.</summary>
    private static byte[] ComputeKey(byte[] paddedUser, byte[] o, int p, byte[] id0, int r, int keyLength, bool encryptMetadata)
    {
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        md5.AppendData(paddedUser);
        md5.AppendData(o);
        Span<byte> pBytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(pBytes, p);
        md5.AppendData(pBytes);
        md5.AppendData(id0);
        if (r >= 4 && !encryptMetadata)
            md5.AppendData([0xFF, 0xFF, 0xFF, 0xFF]);
        Span<byte> hash = stackalloc byte[16];
        md5.GetHashAndReset(hash);
        if (r >= 3)
        {
            Span<byte> next = stackalloc byte[16];
            for (var i = 0; i < 50; i++)
            {
                MD5.HashData(hash[..keyLength], next);
                next.CopyTo(hash);
            }
        }
        return hash[..keyLength].ToArray();
    }

    /// <summary>Algorithm 3, steps a–d: the RC4 key that protects /O.</summary>
    private static byte[] OwnerKey(byte[] paddedOwner, int r, int keyLength)
    {
        Span<byte> hash = stackalloc byte[16];
        MD5.HashData(paddedOwner, hash);
        if (r >= 3)
        {
            Span<byte> next = stackalloc byte[16];
            for (var i = 0; i < 50; i++)
            {
                MD5.HashData(hash, next);
                next.CopyTo(hash);
            }
        }
        return hash[..keyLength].ToArray();
    }

    private static byte[] ComputeO(byte[] paddedOwner, byte[] paddedUser, int r, int keyLength)
    {
        var key = OwnerKey(paddedOwner, r, keyLength);
        var result = (byte[])paddedUser.Clone();
        Rc4.Apply(key, result, result);
        if (r >= 3)
        {
            var xored = new byte[key.Length];
            for (var i = 1; i <= 19; i++)
            {
                for (var k = 0; k < xored.Length; k++)
                    xored[k] = (byte)(key[k] ^ i);
                Rc4.Apply(xored, result, result);
            }
        }
        return result;
    }

    /// <summary>Algorithms 4 and 5: /U for a file key.</summary>
    private static byte[] ComputeU(byte[] fileKey, byte[] id0, int r)
    {
        var result = new byte[32];
        if (r == 2)
        {
            Rc4.Apply(fileKey, Padding, result);
            return result;
        }
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        md5.AppendData(Padding);
        md5.AppendData(id0);
        var hash = result.AsSpan(0, 16);
        md5.GetHashAndReset(hash);
        var xored = new byte[fileKey.Length];
        for (var i = 0; i <= 19; i++)
        {
            for (var k = 0; k < xored.Length; k++)
                xored[k] = (byte)(fileKey[k] ^ i);
            Rc4.Apply(xored, hash, hash);
        }
        return result; // the last 16 bytes are arbitrary padding
    }

    // ---------------------------------------------------------------- algorithms of revisions 5 and 6

    private static byte[] Utf8Password(string password)
    {
        var bytes = Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormKC));
        return bytes.Length > 127 ? bytes[..127] : bytes;
    }

    /// <summary>Algorithm 2.B (revision 6) or the plain SHA-256 of revision 5.</summary>
    private static byte[] Hash(int r, ReadOnlySpan<byte> password, ReadOnlySpan<byte> salt, ReadOnlySpan<byte> userData)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(password);
        sha.AppendData(salt);
        sha.AppendData(userData);
        var k = sha.GetHashAndReset();
        if (r < 6)
            return k;

        using var aes = Aes.Create();
        var block = new byte[password.Length + 64 + userData.Length];
        var k1 = new byte[block.Length * 64];
        var e = new byte[k1.Length];
        var kLength = 32;
        Span<byte> kBuffer = stackalloc byte[64];
        k.CopyTo(kBuffer);
        for (var round = 1; ; round++)
        {
            var blockLength = password.Length + kLength + userData.Length;
            password.CopyTo(block);
            kBuffer[..kLength].CopyTo(block.AsSpan(password.Length));
            userData.CopyTo(block.AsSpan(password.Length + kLength));
            var total = blockLength * 64;
            for (var i = 0; i < 64; i++)
                block.AsSpan(0, blockLength).CopyTo(k1.AsSpan(i * blockLength));

            aes.Key = kBuffer[..16].ToArray();
            aes.EncryptCbc(k1.AsSpan(0, total), kBuffer.Slice(16, 16), e.AsSpan(0, total), PaddingMode.None);

            var sum = 0;
            for (var i = 0; i < 16; i++)
                sum += e[i];
            var data = e.AsSpan(0, total);
            switch (sum % 3)
            {
                case 0:
                    SHA256.HashData(data, kBuffer);
                    kLength = 32;
                    break;
                case 1:
                    SHA384.HashData(data, kBuffer);
                    kLength = 48;
                    break;
                default:
                    SHA512.HashData(data, kBuffer);
                    kLength = 64;
                    break;
            }
            if (round >= 64 && e[total - 1] <= round - 32)
                break;
        }
        return kBuffer[..32].ToArray();
    }

    private static byte[] AesNoPadding(byte[] key, ReadOnlySpan<byte> data, bool encrypt)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        Span<byte> iv = stackalloc byte[16];
        iv.Clear();
        return encrypt ? aes.EncryptCbc(data, iv, PaddingMode.None) : aes.DecryptCbc(data, iv, PaddingMode.None);
    }

    // ---------------------------------------------------------------- creating

    /// <summary>Creates the key and the encryption dictionary for a new file with the first identifier <paramref name="id0"/>.</summary>
    public static PdfCrypt Create(EncryptionOptions options, byte[] id0)
    {
        var user = options.UserPassword ?? "";
        var owner = string.IsNullOrEmpty(options.OwnerPassword) ? user : options.OwnerPassword;
        var algorithm = options.Algorithm;
        var p = PermissionBits(options, algorithm);
        var dict = new PdfDict(12);
        dict.Set("Filter", PdfName.Of("Standard"));

        if (algorithm == EncryptionAlgorithm.Aes256)
        {
            var userBytes = Utf8Password(user);
            var ownerBytes = Utf8Password(owner);
            var fileKey = RandomNumberGenerator.GetBytes(32);
            var salts = RandomNumberGenerator.GetBytes(32);

            var u = new byte[48];
            Hash(6, userBytes, salts.AsSpan(0, 8), default).CopyTo(u, 0);
            salts.AsSpan(0, 16).CopyTo(u.AsSpan(32));
            var ue = AesNoPadding(Hash(6, userBytes, salts.AsSpan(8, 8), default), fileKey, encrypt: true);

            var o = new byte[48];
            Hash(6, ownerBytes, salts.AsSpan(16, 8), u).CopyTo(o, 0);
            salts.AsSpan(16, 16).CopyTo(o.AsSpan(32));
            var oe = AesNoPadding(Hash(6, ownerBytes, salts.AsSpan(24, 8), u), fileKey, encrypt: true);

            var perms = new byte[16];
            BinaryPrimitives.WriteInt32LittleEndian(perms, p);
            perms[4] = perms[5] = perms[6] = perms[7] = 0xFF;
            perms[8] = options.EncryptMetadata ? (byte)'T' : (byte)'F';
            perms[9] = (byte)'a';
            perms[10] = (byte)'d';
            perms[11] = (byte)'b';
            RandomNumberGenerator.Fill(perms.AsSpan(12));
            using (var aes = Aes.Create())
            {
                aes.Key = fileKey;
                perms = aes.EncryptEcb(perms, PaddingMode.None);
            }

            dict.Set("V", PdfInt.Of(5));
            dict.Set("R", PdfInt.Of(6));
            dict.Set("Length", PdfInt.Of(256));
            dict.Set("CF", CryptFilters("AESV3", 32));
            dict.Set("StmF", PdfName.Of("StdCF"));
            dict.Set("StrF", PdfName.Of("StdCF"));
            dict.Set("O", new PdfStr(o, true));
            dict.Set("U", new PdfStr(u, true));
            dict.Set("OE", new PdfStr(oe, true));
            dict.Set("UE", new PdfStr(ue, true));
            dict.Set("Perms", new PdfStr(perms, true));
            dict.Set("P", PdfInt.Of(p));
            if (!options.EncryptMetadata)
                dict.Set("EncryptMetadata", PdfBool.False);
            return new PdfCrypt(fileKey, CryptMethod.AesV3, CryptMethod.AesV3, options.EncryptMetadata, dict, id0) { OwnerAuthenticated = true };
        }

        var (v, r, keyLength, method) = algorithm switch
        {
            EncryptionAlgorithm.Rc4_40 => (1, 2, 5, CryptMethod.Rc4),
            EncryptionAlgorithm.Rc4_128 => (2, 3, 16, CryptMethod.Rc4),
            EncryptionAlgorithm.Aes128 => (4, 4, 16, CryptMethod.AesV2),
            _ => throw new ArgumentOutOfRangeException(nameof(options), algorithm, "Unknown encryption algorithm."),
        };
        var encryptMetadata = r < 4 || options.EncryptMetadata;
        var paddedUser = PadPassword(user);
        var oValue = ComputeO(PadPassword(owner), paddedUser, r, keyLength);
        var key = ComputeKey(paddedUser, oValue, p, id0, r, keyLength, encryptMetadata);
        var uValue = ComputeU(key, id0, r);

        dict.Set("V", PdfInt.Of(v));
        dict.Set("R", PdfInt.Of(r));
        if (r >= 3)
            dict.Set("Length", PdfInt.Of(keyLength * 8));
        if (r == 4)
        {
            dict.Set("CF", CryptFilters("AESV2", 16));
            dict.Set("StmF", PdfName.Of("StdCF"));
            dict.Set("StrF", PdfName.Of("StdCF"));
            if (!encryptMetadata)
                dict.Set("EncryptMetadata", PdfBool.False);
        }
        dict.Set("O", new PdfStr(oValue, true));
        dict.Set("U", new PdfStr(uValue, true));
        dict.Set("P", PdfInt.Of(p));
        return new PdfCrypt(key, method, method, encryptMetadata, dict, id0) { OwnerAuthenticated = true };
    }

    private static PdfDict CryptFilters(string method, int length)
    {
        var filter = new PdfDict(3);
        filter.Set("AuthEvent", PdfName.Of("DocOpen"));
        filter.Set("CFM", PdfName.Of(method));
        filter.Set("Length", PdfInt.Of(length));
        var cf = new PdfDict(1);
        cf.Set("StdCF", filter);
        return cf;
    }

    private static int PermissionBits(EncryptionOptions o, EncryptionAlgorithm algorithm)
    {
        // Bits 1–2 are 0, 7–8 and 13–32 are 1 (table 22).
        var p = 0xFFFFF0C0u;
        if (o.AllowPrinting) p |= 1u << 2;
        if (o.AllowModification) p |= 1u << 3;
        if (o.AllowContentExtraction) p |= 1u << 4;
        if (o.AllowAnnotation) p |= 1u << 5;
        if (algorithm == EncryptionAlgorithm.Rc4_40)
            p |= 0xF00u; // revision 2 knows only the four permissions above
        else
        {
            if (o.AllowFillingForms) p |= 1u << 8;
            if (o.AllowAccessibilityExtraction) p |= 1u << 9;
            if (o.AllowAssembly) p |= 1u << 10;
            if (o.AllowPrinting && o.AllowHighQualityPrinting) p |= 1u << 11;
        }
        return unchecked((int)p);
    }
}

/// <summary>The RC4 stream cipher (not part of the BCL).</summary>
internal static class Rc4
{
    /// <summary>Encrypts or decrypts (the same operation); <paramref name="output"/> may be the input.</summary>
    public static void Apply(ReadOnlySpan<byte> key, ReadOnlySpan<byte> input, Span<byte> output)
    {
        Span<byte> s = stackalloc byte[256];
        for (var i = 0; i < 256; i++)
            s[i] = (byte)i;
        var j = 0;
        for (var i = 0; i < 256; i++)
        {
            j = (j + s[i] + key[i % key.Length]) & 0xFF;
            (s[i], s[j]) = (s[j], s[i]);
        }
        int x = 0, y = 0;
        for (var n = 0; n < input.Length; n++)
        {
            x = (x + 1) & 0xFF;
            y = (y + s[x]) & 0xFF;
            (s[x], s[y]) = (s[y], s[x]);
            output[n] = (byte)(input[n] ^ s[(s[x] + s[y]) & 0xFF]);
        }
    }
}
