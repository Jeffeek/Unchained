using Unchained.Pdf.Models;

namespace Unchained.Pdf.Core;

/// <summary>
///     Holds the active encryption key and algorithm for a PDF document.
///     Used both during reading (transparent decryption) and writing (transparent encryption).
/// </summary>
internal sealed class PdfEncryptionContext
{
    private readonly PdfDictionary? _cryptFilters;
    private readonly bool _encryptMetadata;
    private readonly byte[] _fileKey;
    private readonly Method _streamMethod;
    private readonly Method _stringMethod;

    /// <param name="fileKey">The file encryption key.</param>
    /// <param name="encryptDict">The <c>/Encrypt</c> dictionary, which selects the ciphers.</param>
    /// <param name="permissions">What the opened document allows.</param>
    internal PdfEncryptionContext(byte[] fileKey, PdfDictionary encryptDict, PdfPermissions permissions = PdfPermissions.All)
    {
        _fileKey = fileKey;
        Permissions = permissions;
        _encryptMetadata = encryptDict.Get<PdfBoolean>("EncryptMetadata")?.Value ?? true;
        if (encryptDict.Get<PdfInteger>(PdfName.V)?.Value >= 4)
        {
            _cryptFilters = encryptDict.Get<PdfDictionary>("CF");
            _streamMethod = FindMethod(encryptDict.GetName("StmF"));
            _stringMethod = FindMethod(encryptDict.GetName("StrF"));
        }
        else
            _streamMethod = _stringMethod = Method.Rc4;

        Algorithm = (_streamMethod == Method.Identity ? _stringMethod : _streamMethod) switch
        {
            Method.Aes256 => PdfEncryptionAlgorithm.Aes256,
            Method.Aes128 => PdfEncryptionAlgorithm.Aes128,
            _ => PdfEncryptionAlgorithm.Rc4_128
        };
    }

    /// <summary>Uses one algorithm for all strings and streams.</summary>
    internal PdfEncryptionContext(byte[] fileKey, PdfEncryptionAlgorithm algorithm, PdfPermissions permissions = PdfPermissions.All)
    {
        _fileKey = fileKey;
        _encryptMetadata = true;
        Algorithm = algorithm;
        Permissions = permissions;
        _streamMethod = _stringMethod = algorithm switch
        {
            PdfEncryptionAlgorithm.Aes256 => Method.Aes256,
            PdfEncryptionAlgorithm.Aes128 => Method.Aes128,
            _ => Method.Rc4
        };
    }

    /// <summary>The encryption algorithm in use.</summary>
    internal PdfEncryptionAlgorithm Algorithm { get; }

    /// <summary>The permissions of the opened document; everything for the owner.</summary>
    internal PdfPermissions Permissions { get; }

    // §7.6.5: a crypt filter that is not named means Identity, and /CF cannot redefine Identity.
    private Method FindMethod(string? name) => name is null or PdfConstants.IdentityName
        ? Method.Identity
        : _cryptFilters?.Get<PdfDictionary>(name)?.GetName("CFM") switch
        {
            "V2" => Method.Rc4,
            "AESV2" => Method.Aes128,
            "AESV3" => Method.Aes256,
            var method => throw new PdfEncryptedException($"Unsupported crypt filter /{name} (/CFM /{method}).")
        };

    // ── Data ──────────────────────────────────────────────────────────────────

    internal byte[] EncryptStream(ReadOnlySpan<byte> data, int objNum, int genNum) => Transform(data, _streamMethod, objNum, genNum, true);

    internal byte[] DecryptStream(ReadOnlySpan<byte> data, int objNum, int genNum) => Transform(data, _streamMethod, objNum, genNum, false);

    private byte[] Transform(ReadOnlySpan<byte> data, Method method, int objNum, int genNum, bool encrypt)
    {
        if (method == Method.Identity)
            return data.ToArray();

        var key = method == Method.Aes256 ? _fileKey : PdfEncryption.DeriveObjectKey(_fileKey, objNum, genNum, method == Method.Aes128);
        return method == Method.Rc4
            ? PdfEncryption.Rc4(key, data.ToArray())
            : encrypt
                ? PdfEncryption.AesEncryptCbcWithIv(key, data.ToArray())
                : PdfEncryption.AesDecryptCbc(key, data);
    }

    // ── Object-tree walk: decrypt all strings and streams ────────────────────

    /// <summary>
    ///     Returns a new <see cref="PdfIndirectObject" /> with all <see cref="PdfString" /> values
    ///     and <see cref="PdfStream" /> data decrypted. The object number and generation are used
    ///     to derive the per-object key for V≤4 algorithms.
    /// </summary>
    internal PdfIndirectObject DecryptObject(PdfIndirectObject obj)
    {
        var decrypted = DecryptValue(obj.Value, obj.ObjectNumber, obj.Generation);

        return decrypted == obj.Value ? obj : new PdfIndirectObject(obj.ObjectNumber, obj.Generation, decrypted);
    }

    /// <summary>
    ///     Returns a new <see cref="PdfIndirectObject" /> with all <see cref="PdfString" /> values
    ///     and <see cref="PdfStream" /> data encrypted. Used during the write path.
    /// </summary>
    /// <param name="obj">The object to encrypt.</param>
    /// <param name="generation">The generation it is written with, which is part of the key (§7.6.2); 0 in a new file.</param>
    internal PdfIndirectObject EncryptObject(PdfIndirectObject obj, int generation = 0)
    {
        var encrypted = EncryptValue(obj.Value, obj.ObjectNumber, generation);

        return encrypted == obj.Value ? obj : new PdfIndirectObject(obj.ObjectNumber, generation, encrypted);
    }

    private PdfObject DecryptValue(PdfObject value, int objNum, int gen) => value switch
    {
        PdfString s => new PdfString(Transform(s.Bytes.Span, _stringMethod, objNum, gen, false), s.IsHex),
        PdfStream st => DecryptPdfStream(st, objNum, gen),
        PdfDictionary d => DecryptDictionary(d, objNum, gen),
        PdfArray a => DecryptArray(a, objNum, gen),
        _ => value
    };

    private PdfObject EncryptValue(PdfObject value, int objNum, int gen) => value switch
    {
        // Always use hex encoding for encrypted strings: binary AES output is not safe
        // in literal (parenthesis) strings due to potential null-byte and escape issues.
        PdfString s => new PdfString(Transform(s.Bytes.Span, _stringMethod, objNum, gen, true), true),
        PdfStream st => EncryptPdfStream(st, objNum, gen),
        PdfDictionary d => EncryptDictionary(d, objNum, gen),
        PdfArray a => EncryptArray(a, objNum, gen),
        _ => value
    };

    private PdfStream DecryptPdfStream(PdfStream stream, int objNum, int gen)
    {
        // A cross-reference stream is never encrypted (§7.5.8.2).
        if (stream.Dictionary.IsType("XRef"))
            return stream;

        var method = IsPlainMetadata(stream) ? Method.Identity : _streamMethod;
        var entries = new Dictionary<string, PdfObject>(DecryptDictionary(stream.Dictionary, objNum, gen).Entries);

        // The stream can name its own crypt filter (§7.4.10). It is undone here, so it is not part of the filters any more.
        var filter = entries.GetValueOrDefault(PdfName.Filter.Value);
        if (((filter as PdfArray)?.Elements.FirstOrDefault() ?? filter) is PdfName { Value: PdfConstants.FilterCrypt })
        {
            var parameters = entries.GetValueOrDefault(PdfName.DecodeParms.Value);
            method = FindMethod((((parameters as PdfArray)?.Elements.FirstOrDefault() ?? parameters) as PdfDictionary)?.GetName(PdfName.Name.Value));
            _ = entries.Remove(PdfName.DecodeParms.Value);
            entries[PdfName.Filter.Value] = new PdfArray([.. (filter as PdfArray)?.Elements.Skip(1) ?? []]);
            if (parameters is PdfArray { Count: > 1 } a)
                entries[PdfName.DecodeParms.Value] = new PdfArray([.. a.Elements.Skip(1)]);
        }

        return new PdfStream(new PdfDictionary(entries), Transform(stream.Data.Span, method, objNum, gen, false));
    }

    private PdfStream EncryptPdfStream(PdfStream stream, int objNum, int gen) =>
        new(EncryptDictionary(stream.Dictionary, objNum, gen), IsPlainMetadata(stream) ? stream.Data.ToArray() : EncryptStream(stream.Data.Span, objNum, gen));

    private bool IsPlainMetadata(PdfStream stream) => !_encryptMetadata && stream.Dictionary.IsType(PdfName.Metadata.Value);

    // The value of a signature is written after encryption and stays readable (ISO 32000-2 §7.6.2).
    private static bool IsSignatureValue(PdfDictionary dict, string key) => key == PdfName.Contents.Value && dict[PdfName.ByteRange] is not null;

    private PdfDictionary DecryptDictionary(PdfDictionary dict, int objNum, int gen)
    {
        var changed = false;
        var entries = new Dictionary<string, PdfObject>(dict.Entries.Count);
        foreach (var (k, v) in dict.Entries)
        {
            var newV = IsSignatureValue(dict, k) ? v : DecryptValue(v, objNum, gen);
            entries[k] = newV;

            if (!ReferenceEquals(newV, v))
                changed = true;
        }

        return changed ? new PdfDictionary(entries) : dict;
    }

    private PdfDictionary EncryptDictionary(PdfDictionary dict, int objNum, int gen)
    {
        var changed = false;
        var entries = new Dictionary<string, PdfObject>(dict.Entries.Count);
        foreach (var (k, v) in dict.Entries)
        {
            var newV = IsSignatureValue(dict, k) ? v : EncryptValue(v, objNum, gen);
            entries[k] = newV;
            if (!ReferenceEquals(newV, v))
                changed = true;
        }

        return changed ? new PdfDictionary(entries) : dict;
    }

    private PdfArray DecryptArray(PdfArray array, int objNum, int gen)
    {
        var elements = array.Elements.Select(e => DecryptValue(e, objNum, gen)).ToArray();
        return elements.Zip(array.Elements, ReferenceEquals).All(static x => x)
            ? array
            : new PdfArray(elements);
    }

    private PdfArray EncryptArray(PdfArray array, int objNum, int gen)
    {
        var elements = array.Elements.Select(e => EncryptValue(e, objNum, gen)).ToArray();
        return elements.Zip(array.Elements, ReferenceEquals).All(static x => x)
            ? array
            : new PdfArray(elements);
    }

    private enum Method { Identity, Rc4, Aes128, Aes256 }
}
