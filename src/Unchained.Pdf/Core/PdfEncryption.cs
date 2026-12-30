using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Core;

/// <summary>
///     PDF Standard Security Handler cryptographic operations (ISO 32000-1 §7.6 and ISO 32000-2 §7.6).
///     Supports RC4-128 (V=2, R=3), AES-128 (V=4, R=4), and AES-256 (V=5, R=6) for reading;
///     AES-256 (V=5, R=6) for writing.
/// </summary>
internal static class PdfEncryption
{
    // PDF §7.6.3.3 password padding constant.
    private static readonly byte[] PasswordPadding =
    [
        0x28, 0xBF, 0x4E, 0x5E, 0x4E, 0x75, 0x8A, 0x41,
        0x64, 0x00, 0x4E, 0x56, 0xFF, 0xFA, 0x01, 0x08,
        0x2E, 0x2E, 0x00, 0xB6, 0xD0, 0x68, 0x3E, 0x80,
        0x2F, 0x0C, 0xA9, 0xFE, 0x64, 0x53, 0x69, 0x7A
    ];

    // ── Read path: derive context from /Encrypt dict + password ──────────────

    /// <summary>
    ///     Creates an <see cref="PdfEncryptionContext" /> for reading an encrypted document.
    ///     Returns <see langword="null" /> when the encryption handler or revision is unsupported.
    ///     Throws <see cref="PdfEncryptedException" /> when the password is invalid.
    /// </summary>
    internal static PdfEncryptionContext? CreateReadContext(PdfDictionary encryptDict, byte[] fileId, string password)
    {
        var filter = encryptDict.GetName(PdfName.Filter.Value);
        if (filter != "Standard")
            return null; // unsupported handler

        var v = (int)(encryptDict.Get<PdfInteger>(PdfName.V.Value)?.Value ?? 0);
        var r = (int)(encryptDict.Get<PdfInteger>(PdfName.R.Value)?.Value ?? 0);
        if (v is < 1 or > 5 or 3 || r is < 2 or > 6)
            return null; // revision not supported

        var permissionFlags = (int)(encryptDict.Get<PdfInteger>(PdfName.P.Value)?.Value ?? -3904);
        var encryptMetadata = encryptDict.Get<PdfBoolean>("EncryptMetadata")?.Value ?? true;

        var found = v == 5
            ? FindKeyV5(encryptDict, password, r)
            : FindKeyV2V4(
                encryptDict,
                fileId,
                password,
                v,
                r,
                permissionFlags,
                encryptMetadata
            );
        return found is not var (fileKey, isOwner)
            ? throw new PdfEncryptedException("Incorrect password for encrypted PDF.")
            : // The owner is not bound by the permissions (§7.6.3.1).
            new PdfEncryptionContext(fileKey, encryptDict, isOwner ? PdfPermissions.All : DecodePermissions(permissionFlags));
    }

    private static (byte[] Key, bool IsOwner)? FindKeyV5(PdfDictionary encryptDict, string password, int revision)
    {
        var user = GetStringBytes(encryptDict, "U");
        var owner = GetStringBytes(encryptDict, "O");
        var userKey = GetStringBytes(encryptDict, "UE");
        var ownerKey = GetStringBytes(encryptDict, "OE");
        if (user.Length < 48 || userKey.Length < 32)
            return null;

        // Some producers do not normalise the password, so the text as typed is tried too.
        foreach (var pw in (byte[][])[PreparePasswordV5(password), TruncateV5(password)])
        {
            // Older versions of this library wrote revision 6 files with the key derivation of revision 5.
            foreach (var hash in revision == 6 ? (HashV5[])[HashR6, HashR5] : [HashR5])
            {
                if (Find(hash, pw, user, userKey, []) is { } byUser)
                    return (byUser, false);
                if (owner.Length >= 48 && ownerKey.Length >= 32 && Find(hash, pw, owner, ownerKey, user[..48]) is { } byOwner)
                    return (byOwner, true);
            }
        }

        return null;

        // Bytes 0-31 are the hash, 32-39 the validation salt and 40-47 the key salt.
        static byte[]? Find(HashV5 hash, byte[] pw, byte[] entry, byte[] encryptedKey, byte[] userEntry) =>
            hash(pw, entry[32..40], userEntry).AsSpan().SequenceEqual(entry.AsSpan(0, 32))
                ? AesCbcNoPadding(hash(pw, entry[40..48], userEntry), encryptedKey[..32], false)
                : null;
    }

    private static (byte[] Key, bool IsOwner)? FindKeyV2V4(
        PdfDictionary encryptDict,
        byte[] fileId,
        string password,
        int version,
        int revision,
        int permissionFlags,
        bool encryptMetadata
    )
    {
        var owner = GetStringBytes(encryptDict, "O");
        var user = GetStringBytes(encryptDict, "U");
        if (owner.Length < 32 || user.Length < (revision == 2 ? 32 : 16))
            return null;

        var bits = version == 4 ? 128 : encryptDict.Get<PdfInteger>(PdfName.Length.Value)?.Value ?? 40;
        var keyLength = version == 1 || revision == 2 ? 5 : (int)Math.Clamp(bits / 8, 5, 16);

        // An empty user password means that the file opens without one, whatever was typed.
        foreach (var pw in PasswordsV2V4(password).Append([]))
        {
            if (FromUser(pw) is { } byUser)
                return (byUser, false);
            if (FromUser(DecryptUserPassword(pw, owner, revision, keyLength)) is { } byOwner)
                return (byOwner, true);
        }

        return null;

        byte[]? FromUser(byte[] pw)
        {
            var key = DeriveKeyV2V4(pw, owner, permissionFlags, fileId, revision, keyLength, encryptMetadata);
            var length = revision == 2 ? 32 : 16;
            return ComputeUserEntry(key, fileId, revision).AsSpan(0, length).SequenceEqual(user.AsSpan(0, length)) ? key : null;
        }
    }

    // ── Write path: generate /Encrypt dict + context for AES-256 ─────────────

    /// <summary>
    ///     Creates a write-path <see cref="PdfEncryptionContext" /> and the corresponding
    ///     <c>/Encrypt</c> dictionary for AES-256 (V=5, R=6).
    /// </summary>
    internal static (PdfEncryptionContext Context, PdfDictionary EncryptDict) CreateWriteContext(EncryptionOptions opts, byte[] fileId)
    {
        var permissionFlags = EncodePermissions(opts.Permissions);
        var ownerPassword = opts.OwnerPassword.Length > 0 ? opts.OwnerPassword : opts.UserPassword;
        var entries = new Dictionary<string, PdfObject>
        {
            [PdfName.Filter.Value] = PdfName.Standard,
            [PdfName.P.Value] = new PdfInteger(permissionFlags)
        };

        byte[] fileKey;
        if (opts.Algorithm == PdfEncryptionAlgorithm.Aes256)
        {
            fileKey = RandomNumberGenerator.GetBytes(32);
            var (user, userKey) = CreateEntryV5(PreparePasswordV5(opts.UserPassword), fileKey, []);
            var (owner, ownerKey) = CreateEntryV5(PreparePasswordV5(ownerPassword), fileKey, user);
            Add(5, 6, 256, owner, user);
            entries[PdfName.OE.Value] = new PdfString(ownerKey, true);
            entries[PdfName.UE.Value] = new PdfString(userKey, true);
            entries["Perms"] = new PdfString(ComputePerms(fileKey, permissionFlags), true);
            AddCryptFilter("AESV3", 32);
        }
        else
        {
            var isAes = opts.Algorithm == PdfEncryptionAlgorithm.Aes128;
            var (version, revision) = isAes ? (4, 4) : (2, 3);
            var userPassword = PasswordsV2V4(opts.UserPassword).First();
            var owner = EncryptUserPassword(PasswordsV2V4(ownerPassword).First(), userPassword);
            fileKey = DeriveKeyV2V4(userPassword, owner, permissionFlags, fileId, revision, 16, true);
            Add(version, revision, 128, owner, ComputeUserEntry(fileKey, fileId, revision));
            if (isAes)
                AddCryptFilter("AESV2", 16);
        }

        var encryptDict = new PdfDictionary(entries);
        return (new PdfEncryptionContext(fileKey, opts.Algorithm), encryptDict);

        // Binary values are written as hex strings.
        void Add(int version, int revision, int keyBits, byte[] owner, byte[] user)
        {
            entries[PdfName.V.Value] = new PdfInteger(version);
            entries[PdfName.R.Value] = new PdfInteger(revision);
            entries[PdfName.Length.Value] = new PdfInteger(keyBits);
            entries[PdfName.O.Value] = new PdfString(owner, true);
            entries[PdfName.U.Value] = new PdfString(user, true);
        }

        void AddCryptFilter(string method, int keyBytes)
        {
            entries["StmF"] = PdfName.StdCF;
            entries["StrF"] = PdfName.StdCF;
            entries["CF"] = new PdfDictionary(
                new Dictionary<string, PdfObject>
                {
                    [PdfName.StdCF.Value] = new PdfDictionary(
                        new Dictionary<string, PdfObject>
                        {
                            ["CFM"] = PdfName.Get(method),
                            ["AuthEvent"] = PdfName.DocOpen,
                            [PdfName.Length.Value] = new PdfInteger(keyBytes)
                        }
                    )
                }
            );
        }
    }

    // ── AES-256 (V=5) ─────────────────────────────────────────────────────────

    private delegate byte[] HashV5(byte[] password, byte[] salt, byte[] userEntry);

    private static byte[] HashR5(byte[] password, byte[] salt, byte[] userEntry) => SHA256.HashData([.. password, .. salt, .. userEntry]);

    /// <summary>
    ///     The password hash of revision 6 (ISO 32000-2 §7.6.4.3.4, Algorithm 2.B). The standard is not free;
    ///     public descriptions: https://github.com/foliojs/pdfkit/pull/1890 and, for the exact stop rule,
    ///     https://github.com/veraPDF/veraPDF-library/issues/1632.
    /// </summary>
    private static byte[] HashR6(byte[] password, byte[] salt, byte[] userEntry)
    {
        var key = HashR5(password, salt, userEntry);
        using var aes = Aes.Create();
        for (var round = 1;; round++)
        {
            var block = (byte[])[.. password, .. key, .. userEntry];
            var input = new byte[block.Length * 64];
            for (var i = 0; i < 64; i++)
                block.CopyTo(input, i * block.Length);

            aes.Key = key[..16];
            var encrypted = aes.EncryptCbc(input, key.AsSpan(16, 16), PaddingMode.None);

            // The first 16 bytes as a number modulo 3 equal their sum modulo 3, because 256 % 3 is 1.
            var sum = 0;
            for (var i = 0; i < 16; i++)
                sum += encrypted[i];
            key = (sum % 3) switch
            {
                0 => SHA256.HashData(encrypted),
                1 => SHA384.HashData(encrypted),
                _ => SHA512.HashData(encrypted)
            };

            if (round >= 64 && encrypted[^1] <= round - 32)
                return key[..32];
        }
    }

    private static (byte[] Entry, byte[] EncryptedKey) CreateEntryV5(byte[] password, byte[] fileKey, byte[] userEntry)
    {
        var validationSalt = RandomNumberGenerator.GetBytes(8);
        var keySalt = RandomNumberGenerator.GetBytes(8);
        return (
            [.. HashR6(password, validationSalt, userEntry), .. validationSalt, .. keySalt],
            AesCbcNoPadding(HashR6(password, keySalt, userEntry), fileKey, true)
        );
    }

    private static byte[] ComputePerms(byte[] fileKey, int permissionFlags)
    {
        // P (little endian), 0xFFFFFFFF, 'T' for encrypted metadata, "adb", four free bytes.
        byte[] plain = [0, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, .. "Tadb"u8, .. RandomNumberGenerator.GetBytes(4)];
        BinaryPrimitives.WriteInt32LittleEndian(plain, permissionFlags);
        using var aes = Aes.Create();
        aes.Key = fileKey;
        return aes.EncryptEcb(plain, PaddingMode.None);
    }

    // ── RC4 and AES-128 (V=1..4) ──────────────────────────────────────────────

    // §7.6.3.3, Algorithm 2.
    private static byte[] DeriveKeyV2V4(
        byte[] password,
        byte[] ownerEntry,
        int permissionFlags,
        byte[] fileId,
        int revision,
        int keyLength,
        bool encryptMetadata
    )
    {
        var flags = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(flags, permissionFlags);
        byte[] metadata = revision >= 4 && !encryptMetadata ? [0xFF, 0xFF, 0xFF, 0xFF] : [];
        return RepeatMd5(MD5.HashData([.. Pad(password), .. ownerEntry[..32], .. flags, .. fileId, .. metadata]), revision, keyLength);
    }

    private static byte[] RepeatMd5(byte[] hash, int revision, int keyLength)
    {
        for (var i = 0; revision >= 3 && i < 50; i++)
            hash = MD5.HashData(hash.AsSpan(0, keyLength));
        return hash[..keyLength];
    }

    // §7.6.3.4, Algorithms 4 and 5. For revision 3 and later only the first 16 bytes count.
    private static byte[] ComputeUserEntry(byte[] key, byte[] fileId, int revision) => revision == 2
        ? Rc4(key, PasswordPadding)
        : [.. Rc4Rounds(key, MD5.HashData([.. PasswordPadding, .. fileId]), Enumerable.Range(0, 20)), .. new byte[16]];

    // §7.6.3.4, Algorithm 3, for revision 3 and later.
    private static byte[] EncryptUserPassword(byte[] ownerPassword, byte[] userPassword) =>
        Rc4Rounds(RepeatMd5(MD5.HashData(Pad(ownerPassword)), 3, 16), Pad(userPassword), Enumerable.Range(0, 20));

    // §7.6.3.4, Algorithm 7: the owner password gives the user password back.
    private static byte[] DecryptUserPassword(byte[] ownerPassword, byte[] ownerEntry, int revision, int keyLength) => Rc4Rounds(
        RepeatMd5(MD5.HashData(Pad(ownerPassword)), revision, keyLength),
        ownerEntry[..32],
        revision == 2 ? [0] : Enumerable.Range(0, 20).Reverse()
    );

    private static byte[] Rc4Rounds(byte[] key, byte[] data, IEnumerable<int> rounds) =>
        rounds.Aggregate(data, (current, i) => Rc4([.. key.Select(b => (byte)(b ^ i))], current));

    private static byte[] Pad(byte[] password) => [.. ((byte[])[.. password, .. PasswordPadding]).AsSpan(0, 32)];

    // ── Per-object key (V≤4) ─────────────────────────────────────────────────

    // §7.6.2, Algorithm 1.
    internal static byte[] DeriveObjectKey(byte[] fileKey, int objNum, int genNum, bool isAes)
    {
        byte[] input =
        [
            .. fileKey, (byte)objNum, (byte)(objNum >> 8), (byte)(objNum >> 16), (byte)genNum, (byte)(genNum >> 8),
            .. isAes ? "sAlT"u8 : []
        ];
        return MD5.HashData(input)[..Math.Min(16, fileKey.Length + 5)];
    }

    // ── AES helpers ───────────────────────────────────────────────────────────

    /// <summary>AES-CBC decrypt with the given key and IV. Returns plaintext with PKCS#7 removed.</summary>
    /// <summary>Decrypts data that starts with its initialisation vector (§7.6.2).</summary>
    internal static byte[] AesDecryptCbc(byte[] key, ReadOnlySpan<byte> data)
    {
        // Damaged data must not make the whole document unreadable, so decrypt what is there.
        var length = (data.Length - 16) / 16 * 16;
        if (length <= 0)
            return [];

        using var aes = Aes.Create();
        aes.Key = key;
        var plain = aes.DecryptCbc(data.Slice(16, length), data[..16], PaddingMode.None);
        var padding = plain[^1];
        return padding is >= 1 and <= 16 && !plain.AsSpan(plain.Length - padding).ContainsAnyExcept(padding) ? plain[..^padding] : plain;
    }

    internal static byte[] AesEncryptCbcWithIv(byte[] key, byte[] data)
    {
        var iv = RandomNumberGenerator.GetBytes(16);
        using var aes = Aes.Create();
        aes.Key = key;
        aes.IV = iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        var cipher = aes.EncryptCbc(data, iv);

        return [.. iv, .. cipher];
    }

    private static byte[] AesCbcNoPadding(byte[] key, byte[] data, bool encrypt)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return encrypt ? aes.EncryptCbc(data, new byte[16], PaddingMode.None) : aes.DecryptCbc(data, new byte[16], PaddingMode.None);
    }

    // ── RC4 ───────────────────────────────────────────────────────────────────

    internal static byte[] Rc4(byte[] key, byte[] data)
    {
        var s = new byte[256];
        for (var i = 0; i < 256; i++)
            s[i] = (byte)i;
        var j = 0;

        for (var i = 0; i < 256; i++)
        {
            j = (j + s[i] + key[i % key.Length]) & 0xFF;
            (s[i], s[j]) = (s[j], s[i]);
        }

        var result = new byte[data.Length];
        int x = 0, y = 0;
        for (var i = 0; i < data.Length; i++)
        {
            x = (x + 1) & 0xFF;
            y = (y + s[x]) & 0xFF;
            (s[x], s[y]) = (s[y], s[x]);
            result[i] = (byte)(data[i] ^ s[(s[x] + s[y]) & 0xFF]);
        }

        return result;
    }

    // ── Misc helpers ──────────────────────────────────────────────────────────

    // SASLprep (RFC 4013) without its checks: odd spaces become spaces, invisible characters go, then NFKC.
    private static byte[] PreparePasswordV5(string password) => TruncateV5(
        Nfkc.Normalize(
            string.Concat(
                password
                    .Where(static c => c is not ('\u00AD' or '\u034F' or '\u1806' or >= '\u180B' and <= '\u180D' or (>= '\u200B' and <= '\u200D') or '\u2060' or >= '\uFE00' and <= '\uFE0F' or '\uFEFF'))
                    .Select(static c => char.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator ? ' ' : c)
            )
        )
    );

    private static byte[] TruncateV5(string password)
    {
        var bytes = Encoding.UTF8.GetBytes(password);
        return bytes.Length <= 127 ? bytes : bytes[..127];
    }

    // These revisions define bytes, not an encoding: Latin-1 is what most products use, UTF-8 the rest.
    private static IEnumerable<byte[]> PasswordsV2V4(string password)
    {
        if (password.All(static c => c <= '\u00FF'))
            yield return Encoding.Latin1.GetBytes(password);
        yield return Encoding.UTF8.GetBytes(password);
    }

    private static int EncodePermissions(PdfPermissions perms)
    {
        // PDF permission int: upper bits 1..30 = reserved as 1, lower 32 bits encode permissions.
        // The standard value has bits 1-2 set to 1, and bits 7-8 set to 1 (reserved).
        const int reservedBits = unchecked((int)0xFFFFF0C0); // bits 7-8 and 13-32 = 1
        return reservedBits | (int)perms;
    }

    // Extract only the bits defined in PdfPermissions from the raw /P integer.
    private static PdfPermissions DecodePermissions(int pFlags) =>
        (PdfPermissions)(pFlags & (int)PdfPermissions.All);

    private static byte[] GetStringBytes(PdfDictionary dict, string key) =>
        dict.Get<PdfString>(key)?.Bytes.ToArray() ?? [];
}
