using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Unchained.Ooxml.Xml;

namespace Unchained.Ooxml.Security;

/// <summary>
///     OOXML Agile Encryption per ECMA-376 Part 4 §3.4 and [MS-OFFCRYPTO] §2.3.4.
///     Uses AES-256-CBC with SHA-512 PBKDF key derivation. All crypto from BCL.
/// </summary>
public static class AgileEncryption
{
    internal const string SaltValueAttribute = "saltValue";
    internal const string SpinCountAttribute = "spinCount";

    private static readonly XNamespace PasswordNamespace = OoxmlNamespaces.MsKeyEncryptorPassword;
    private static readonly XName EncryptedKeyElement = PasswordNamespace + "encryptedKey";
    private static readonly XNamespace EncryptionNamespace = OoxmlNamespaces.MsEncryption;
    private static readonly XName KeyDataElement = EncryptionNamespace + "keyData";

    private const int SpinCount = 100_000;
    private const int KeyBytes = 32; // AES-256
    private const int SaltSize = 16;
    private const int BlockSize = 16; // AES block size
    private const int SegmentSize = 4096;
    // EncryptionInfo stream header for Agile Encryption (version 4.4)
    private static readonly byte[] EncryptionInfoHeader =
        [0x04, 0x00, 0x04, 0x00, 0x40, 0x00, 0x00, 0x00];

    // Block keys for password-based key encryptor (ECMA-376 Part 4 §3.4.4.5 / [MS-OFFCRYPTO] §2.3.4.13)
    private static readonly byte[] BlockKeyVerifierInput =
        [0xfe, 0xa7, 0xd2, 0x76, 0x3b, 0x4b, 0x9e, 0x79];
    private static readonly byte[] BlockKeyVerifierHash =
        [0xd7, 0xaa, 0x0f, 0x6d, 0x30, 0x61, 0x34, 0x4e];
    private static readonly byte[] BlockKeyEncryptedKey =
        [0x14, 0x6e, 0x0b, 0xe7, 0xab, 0xac, 0xd0, 0xd6];

    // Block keys for dataIntegrity HMAC ([MS-OFFCRYPTO] §2.3.4.14)
    private static readonly byte[] BlockKeyHmacKey =
        [0x5f, 0xb2, 0xad, 0x01, 0x0c, 0xb9, 0xe1, 0xf6];
    private static readonly byte[] BlockKeyHmacValue =
        [0xa0, 0x67, 0x7f, 0x02, 0xb2, 0x2c, 0x84, 0x33];

    // ── Public API ────────────────────────────────────────────────────────────

    /// <summary>
    ///     Returns <see langword="true" /> when the first 8 bytes are the OLE CFB magic.
    /// </summary>
    public static bool IsCfb(byte[] data)
    {
        if (data.Length < 8)
            return false;

        return data.AsSpan(0, 8).SequenceEqual(CfbDocument.Magic);
    }

    /// <summary>
    ///     Encrypts <paramref name="zipBytes" /> with Agile AES-256-CBC / SHA-512 encryption
    ///     and wraps the result in an OLE CFB document.
    /// </summary>
    public static byte[] Encrypt(byte[] zipBytes, string password)
    {
        var documentSalt = RandomBytes(SaltSize);
        var documentKey = RandomBytes(KeyBytes);
        var passwordSalt = RandomBytes(SaltSize);

        // Step 1: Compute the iterated password hash (shared across all block-key derivations)
        var iterHash = IteratedHash(password, passwordSalt, SpinCount);

        // Step 2: Derive three distinct keys from the iterated hash + block keys
        var keyForVerifierInput = HashTruncated(iterHash, BlockKeyVerifierInput, KeyBytes);
        var keyForVerifierHash = HashTruncated(iterHash, BlockKeyVerifierHash, KeyBytes);
        var keyForEncryptedKey = HashTruncated(iterHash, BlockKeyEncryptedKey, KeyBytes);

        // Step 3: Encrypt verifier and document key using the derived keys (IV = passwordSalt)
        var verifier = RandomBytes(SaltSize);
        var verifierHash = SHA512.HashData(verifier);
        var encryptedVerifierInput = AesCbcEncryptZeroPad(verifier, keyForVerifierInput, passwordSalt);
        var encryptedVerifierHash = AesCbcEncryptZeroPad(verifierHash, keyForVerifierHash, passwordSalt);
        var encryptedKeyValue = AesCbcEncryptZeroPad(documentKey, keyForEncryptedKey, passwordSalt);

        // Step 4: Encrypt the ZIP content in 4096-byte segments (each with its own IV)
        var encryptedPackage = EncryptPackage(zipBytes, documentKey, documentSalt);

        // Step 5: HMAC integrity — key/value encrypted with document key
        var hmacKey = RandomBytes(64);
        using var hmac = new HMACSHA512(hmacKey);
        var hmacValue = hmac.ComputeHash(encryptedPackage);
        var hmacKeyIv = HashTruncated(documentSalt, BlockKeyHmacKey, BlockSize);
        var hmacValueIv = HashTruncated(documentSalt, BlockKeyHmacValue, BlockSize);
        var encryptedHmacKey = AesCbcEncryptZeroPad(hmacKey, documentKey, hmacKeyIv);
        var encryptedHmacValue = AesCbcEncryptZeroPad(hmacValue, documentKey, hmacValueIv);

        // Step 6: Build EncryptionInfo XML and wrap in CFB
        var xmlBytes = BuildEncryptionInfoXml(
            documentSalt,
            passwordSalt,
            encryptedKeyValue,
            encryptedVerifierInput,
            encryptedVerifierHash,
            encryptedHmacKey,
            encryptedHmacValue
        );

        var encryptionInfoStream = new byte[EncryptionInfoHeader.Length + xmlBytes.Length];
        EncryptionInfoHeader.CopyTo(encryptionInfoStream, 0);
        xmlBytes.CopyTo(encryptionInfoStream, EncryptionInfoHeader.Length);

        return CfbDocument.Write(
            [
                ("EncryptionInfo", encryptionInfoStream),
                ("EncryptedPackage", encryptedPackage)
            ]
        );
    }

    /// <summary>
    ///     Decrypts an OOXML Agile-encrypted CFB document.
    /// </summary>
    /// <exception cref="OoXmlEncryptedException">
    ///     Thrown when the password is incorrect or the file is not valid.
    /// </exception>
    public static byte[] Decrypt(byte[] cfbBytes, string password)
    {
        Dictionary<string, byte[]> streams;
        try
        {
            streams = CfbDocument.Read(cfbBytes);
        }
        catch (OoXmlException ex)
        {
            throw new OoXmlEncryptedException("The file is not a valid OOXML encrypted file.", ex);
        }

        if (!streams.TryGetValue("EncryptionInfo", out var encryptionInfoStream))
            throw new OoXmlEncryptedException("EncryptionInfo stream not found.");

        if (!streams.TryGetValue("EncryptedPackage", out var encryptedPackage))
            throw new OoXmlEncryptedException("EncryptedPackage stream not found.");

        if (encryptionInfoStream.Length < 8)
            throw new OoXmlEncryptedException("EncryptionInfo stream too short.");

        // Parse encryption parameters (skip 8-byte version header)
        var xmlBytes = encryptionInfoStream.AsSpan(8);
        var (documentSalt, passwordSalt, spinCount, encryptedKeyValue,
            encryptedVerifierInput, encryptedVerifierHash) = ParseEncryptionInfo(xmlBytes);

        // Derive iterated hash and block-key keys
        var iterHash = IteratedHash(password, passwordSalt, spinCount);
        var keyForVerifierInput = HashTruncated(iterHash, BlockKeyVerifierInput, KeyBytes);
        var keyForVerifierHash = HashTruncated(iterHash, BlockKeyVerifierHash, KeyBytes);
        var keyForEncryptedKey = HashTruncated(iterHash, BlockKeyEncryptedKey, KeyBytes);

        // Verify password (constant-time comparison to prevent timing attacks)
        var verifier = AesCbcDecryptTruncate(encryptedVerifierInput, keyForVerifierInput, passwordSalt, SaltSize);
        var expectedHash = AesCbcDecryptTruncate(encryptedVerifierHash, keyForVerifierHash, passwordSalt, 64);
        var actualHash = SHA512.HashData(verifier);

        if (!CryptographicOperations.FixedTimeEquals(actualHash, expectedHash.AsSpan(0, Math.Min(64, expectedHash.Length))))
        {
            throw new OoXmlEncryptedException(
                "The supplied password is incorrect. Supply the correct password via OpenOptions.Password."
            );
        }

        // Decrypt the document key and the package
        var documentKey = AesCbcDecryptTruncate(encryptedKeyValue, keyForEncryptedKey, passwordSalt, KeyBytes);
        return DecryptPackage(encryptedPackage, documentKey, documentSalt);
    }

    // ── Key derivation ────────────────────────────────────────────────────────

    /// <summary>
    ///     Computes the iterated hash: H_0 = SHA512(salt + pwd_utf16le), then
    ///     H_i = SHA512(i_LE4 + H_{i-1}) for i = 0..spinCount-1.
    /// </summary>
    internal static byte[] IteratedHash(string password, byte[] salt, int spinCount)
    {
        var pwdBytes = Encoding.Unicode.GetBytes(password);
        var initial = new byte[salt.Length + pwdBytes.Length];
        salt.CopyTo(initial, 0);
        pwdBytes.CopyTo(initial, salt.Length);
        var h = SHA512.HashData(initial);

        var iterBuf = new byte[4 + h.Length];
        for (var i = 0; i < spinCount; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(iterBuf, i);
            h.CopyTo(iterBuf, 4);
            h = SHA512.HashData(iterBuf);
        }

        return h;
    }

    /// <summary>
    ///     SHA512(first || second), truncated to <paramref name="length" /> bytes. Derives both the
    ///     block keys and the IVs.
    /// </summary>
    private static byte[] HashTruncated(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second, int length)
    {
        var input = new byte[first.Length + second.Length];
        first.CopyTo(input);
        second.CopyTo(input.AsSpan(first.Length));
        return SHA512.HashData(input)[..length];
    }

    // ── Package encryption / decryption ───────────────────────────────────────

    private static byte[] EncryptPackage(byte[] zipBytes, byte[] documentKey, byte[] salt)
    {
        var result = new MemoryStream();

        // 8-byte original size header
        var sizeBytes = new byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(sizeBytes, zipBytes.Length);
        result.Write(sizeBytes);

        var segmentCount = (zipBytes.Length + SegmentSize - 1) / SegmentSize;
        if (segmentCount == 0)
            segmentCount = 1; // always at least one segment

        for (var i = 0; i < segmentCount; i++)
        {
            var segStart = i * SegmentSize;
            var segLen = Math.Min(SegmentSize, zipBytes.Length - segStart);
            var paddedLen = PadTo16(segLen);
            var segment = new byte[paddedLen];
            Array.Copy(zipBytes, segStart, segment, 0, segLen);
            // trailing bytes are already 0

            var iv = SegmentIv(salt, i);
            result.Write(AesCbcEncryptNoPad(segment, documentKey, iv));
        }

        return result.ToArray();
    }

    private static byte[] DecryptPackage(byte[] encryptedPackage, byte[] documentKey, byte[] salt)
    {
        if (encryptedPackage.Length < 8)
            throw new OoXmlEncryptedException("EncryptedPackage too short.");

        var originalSize = (int)BinaryPrimitives.ReadInt64LittleEndian(encryptedPackage.AsSpan(0, 8));
        var result = new MemoryStream(originalSize);

        var pos = 8;
        var segIndex = 0;
        while (pos < encryptedPackage.Length)
        {
            var remaining = encryptedPackage.Length - pos;
            var segLen = Math.Min(SegmentSize, remaining);
            var paddedLen = PadTo16(segLen);

            var segment = new byte[paddedLen];
            var toCopy = Math.Min(paddedLen, remaining);
            Array.Copy(encryptedPackage, pos, segment, 0, toCopy);

            var iv = SegmentIv(salt, segIndex);
            result.Write(AesCbcDecryptNoPad(segment, documentKey, iv));

            pos += paddedLen; // advance by full padded size
            segIndex++;
        }

        var raw = result.ToArray();
        if (raw.Length > originalSize)
            Array.Resize(ref raw, originalSize);
        return raw;
    }

    private static byte[] SegmentIv(byte[] salt, int segmentIndex)
    {
        Span<byte> index = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(index, segmentIndex);
        return HashTruncated(salt, index, BlockSize);
    }

    // ── AES helpers ───────────────────────────────────────────────────────────

    private static byte[] AesCbcEncryptZeroPad(byte[] plaintext, byte[] key, byte[] iv)
    {
        var padded = new byte[PadTo16(plaintext.Length)];
        plaintext.CopyTo(padded, 0);
        return AesCbcEncryptNoPad(padded, key, iv);
    }

    private static byte[] AesCbcEncryptNoPad(byte[] plaintext, byte[] key, byte[] iv)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.EncryptCbc(plaintext, iv, PaddingMode.None);
    }

    private static byte[] AesCbcDecryptNoPad(byte[] ciphertext, byte[] key, byte[] iv)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        aes.IV = iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.None;
        using var dec = aes.CreateDecryptor();
        return dec.TransformFinalBlock(ciphertext, 0, ciphertext.Length);
    }

    private static byte[] AesCbcDecryptTruncate(
        byte[] ciphertext,
        byte[] key,
        byte[] iv,
        int expectedLength
    )
    {
        var padded = new byte[PadTo16(ciphertext.Length)];
        ciphertext.CopyTo(padded, 0);
        var decrypted = AesCbcDecryptNoPad(padded, key, iv);
        if (decrypted.Length > expectedLength)
            Array.Resize(ref decrypted, expectedLength);
        return decrypted;
    }

    // ── EncryptionInfo XML ────────────────────────────────────────────────────

    private static byte[] BuildEncryptionInfoXml(
        byte[] documentSalt,
        byte[] passwordSalt,
        byte[] encryptedKeyValue,
        byte[] encryptedVerifierInput,
        byte[] encryptedVerifierHash,
        byte[] encryptedHmacKey,
        byte[] encryptedHmacValue
    )
    {
        var enc = XNamespace.Get(OoxmlNamespaces.MsEncryption);
        var pwd = XNamespace.Get(OoxmlNamespaces.MsKeyEncryptorPassword);

        var encEl = new XElement(
            enc + "encryption",
            new XAttribute(XNamespace.Xmlns + "p", pwd.NamespaceName)
        );

        encEl.Add(
            new XElement(
                KeyDataElement,
                new XAttribute("saltSize", SaltSize),
                new XAttribute("blockSize", BlockSize),
                new XAttribute("keyBits", KeyBytes * 8),
                new XAttribute("hashSize", 64),
                new XAttribute("cipherAlgorithm", "AES"),
                new XAttribute("cipherChaining", "ChainingModeCBC"),
                new XAttribute("hashAlgorithm", "SHA512"),
                new XAttribute(AgileEncryption.SaltValueAttribute, Convert.ToBase64String(documentSalt))
            )
        );

        encEl.Add(
            new XElement(
                enc + "dataIntegrity",
                new XAttribute("encryptedHmacKey", Convert.ToBase64String(encryptedHmacKey)),
                new XAttribute("encryptedHmacValue", Convert.ToBase64String(encryptedHmacValue))
            )
        );

        var keyEncryptor = new XElement(
            enc + "keyEncryptor",
            new XAttribute("uri", OoxmlNamespaces.MsKeyEncryptorPassword)
        );
        keyEncryptor.Add(
            new XElement(
                EncryptedKeyElement,
                new XAttribute(AgileEncryption.SpinCountAttribute, SpinCount),
                new XAttribute("saltSize", SaltSize),
                new XAttribute("blockSize", BlockSize),
                new XAttribute("keyBits", KeyBytes * 8),
                new XAttribute("hashSize", 64),
                new XAttribute("cipherAlgorithm", "AES"),
                new XAttribute("cipherChaining", "ChainingModeCBC"),
                new XAttribute("hashAlgorithm", "SHA512"),
                new XAttribute(AgileEncryption.SaltValueAttribute, Convert.ToBase64String(passwordSalt)),
                new XAttribute("encryptedVerifierHashInput", Convert.ToBase64String(encryptedVerifierInput)),
                new XAttribute("encryptedVerifierHashValue", Convert.ToBase64String(encryptedVerifierHash)),
                new XAttribute("encryptedKeyValue", Convert.ToBase64String(encryptedKeyValue))
            )
        );

        encEl.Add(new XElement(enc + "keyEncryptors", keyEncryptor));

        return Encoding.UTF8.GetBytes(
            new XDocument(OoXmlHelper.Declaration(), encEl).ToString()
        );
    }

    private static (byte[] documentSalt, byte[] passwordSalt, int spinCount,
        byte[] encryptedKeyValue, byte[] encryptedVerifierInput,
        byte[] encryptedVerifierHash)
        ParseEncryptionInfo(ReadOnlySpan<byte> xmlSpan)
    {
        var doc = XDocument.Parse(Encoding.UTF8.GetString(xmlSpan));

        var keyDataEl = doc.Root?.Element(KeyDataElement)
                        ?? throw new OoXmlEncryptedException("Missing keyData element.");
        var encKeyEl = doc.Root?.Descendants(EncryptedKeyElement).FirstOrDefault()
                       ?? throw new OoXmlEncryptedException("Missing encryptedKey element.");

        return (
            documentSalt: B64(keyDataEl, AgileEncryption.SaltValueAttribute),
            passwordSalt: B64(encKeyEl, AgileEncryption.SaltValueAttribute),
            spinCount: (int?)encKeyEl.Attribute(AgileEncryption.SpinCountAttribute) ?? SpinCount,
            encryptedKeyValue: B64(encKeyEl, "encryptedKeyValue"),
            encryptedVerifierInput: B64(encKeyEl, "encryptedVerifierHashInput"),
            // Earlier versions of this library wrote the name without "Value".
            encryptedVerifierHash: B64(encKeyEl, encKeyEl.Attribute("encryptedVerifierHashValue") == null ? "encryptedVerifierHash" : "encryptedVerifierHashValue"));

        static byte[] B64(XElement el, string attr) =>
            Convert.FromBase64String(
                (string?)el.Attribute(attr)
                ?? throw new OoXmlEncryptedException($"Missing attribute: {attr}")
            );
    }

    // ── Utility ───────────────────────────────────────────────────────────────

    private static byte[] RandomBytes(int count)
    {
        var bytes = new byte[count];
        RandomNumberGenerator.Fill(bytes);
        return bytes;
    }

    private static int PadTo16(int length) => (length + 15) & ~15;
}
