using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;
using Unchained.Pdf.Parsing;

namespace Unchained.Pdf.Engine;

/// <summary>
///     Reads and cryptographically verifies digital signatures embedded in a PDF document.
///     Supports <c>adbe.pkcs7.detached</c> signatures per ISO 32000-1 §12.8.3 and document time-stamps
///     (<c>ETSI.RFC3161</c>, ETSI EN 319 142-1 §5.4.3).
/// </summary>
internal static class PdfSignatureVerifier
{
    internal static IReadOnlyList<PdfSignatureInfo> Verify(byte[] pdfBytes, PdfDocumentCore core)
    {
        var signatures = ReadSignatures(core);
        if (signatures.Count == 0)
            return [];

        // §12.8.2.2.1 — only the first signature of a document can certify it, and then for the whole file.
        var first = signatures.IndexOf(signatures.MinBy(static s => SignedLength(s.Value)));
        var results = new PdfSignatureInfo[signatures.Count];
        results[first] = Judge(first, Permission(signatures[first].Value, core));
        var certified = signatures.Count > 1 && results[first].IsSignedRevisionValid ? CertifiedPermission(pdfBytes, SignedLength(signatures[first].Value)) : 0;
        for (var i = 0; i < results.Length; i++)
        {
            if (i != first)
                results[i] = Judge(i, certified);
        }

        return results;

        PdfSignatureInfo Judge(int i, int permission) => VerifySignature(pdfBytes, signatures[i].Value, signatures[i].Name, core, permission);
    }

    // The values of the signed signature fields of the AcroForm.
    private static List<(string Name, PdfDictionary Value)> ReadSignatures(PdfDocumentCore core)
    {
        var result = new List<(string, PdfDictionary)>();
        Collect(ResolveAcroForm(core)?[PdfName.Fields], string.Empty, false, 0);
        return result;

        // /FT and /V are inheritable, and a field may be the child of another one (§12.7.3.1).
        void Collect(PdfObject? list, string prefix, bool isSignature, int depth)
        {
            foreach (var field in (core.ResolveAny(list) as PdfArray)?.Elements.Select(core.ResolveDict).OfType<PdfDictionary>() ?? [])
            {
                var name = (core.ResolveAny(field[PdfName.T]) as PdfString)?.ToText();
                var fullName = name is null ? prefix : prefix.Length > 0 ? $"{prefix}.{name}" : name;
                var isSignatureField = field.GetName(PdfName.FT.Value) is { } type ? type == PdfName.Sig.Value : isSignature;
                if (isSignatureField && core.ResolveDict(field[PdfName.V]) is { } value)
                    result.Add((fullName, value));
                else if (depth < 64)
                    Collect(field[PdfName.Kids], fullName, isSignatureField, depth + 1);
            }
        }
    }

    // How far into the file the signature reaches: the earlier it was applied, the shorter.
    private static long SignedLength(PdfDictionary sigValue) =>
        sigValue.Get<PdfArray>("ByteRange") is { Count: 4 } range && range[2].ReadInt(-1) is var off and >= 0 && range[3].ReadInt(-1) is var length and > 0
            ? (long)off + length
            : long.MaxValue;

    // Read from what the certification signed, so that a later update cannot widen it.
    private static int CertifiedPermission(byte[] pdfBytes, long length)
    {
        try
        {
            var core = PdfDocumentCore.Parse(pdfBytes.AsMemory(0, (int)length));
            var signatures = ReadSignatures(core);
            return signatures.Count == 0 ? 0 : Permission(signatures.MinBy(static s => SignedLength(s.Value)).Value, core);
        }
        catch (Exception e) when (e is PdfException or InvalidDataException or NotSupportedException or InvalidCastException)
        {
            return 0;
        }
    }

    private static PdfSignatureInfo VerifySignature(byte[] pdfBytes, PdfDictionary sigValue, string fieldName, PdfDocumentCore core, int certified)
    {
        // Extract /ByteRange: [off0 len0 off1 len1]
        var byteRange = sigValue.Get<PdfArray>("ByteRange");
        if (byteRange is not { Count: 4 })
            return Invalid(fieldName, "Missing or malformed /ByteRange.");

        var off0 = byteRange[0].ReadInt(-1);
        var len0 = byteRange[1].ReadInt(-1);
        var off1 = byteRange[2].ReadInt(-1);
        var len1 = byteRange[3].ReadInt(-1);

        if (off0 < 0 || len0 <= 0 || off1 < 0 || len1 <= 0 ||
            (long)off0 + len0 > off1 || (long)off1 + len1 > pdfBytes.Length)
            return Invalid(fieldName, "ByteRange values are out of bounds.");

        // Extract /Contents (the PKCS#7 DER blob stored as a hex string)
        var contentsStr = sigValue.Get<PdfString>("Contents");
        if (contentsStr is null)
            return Invalid(fieldName, "Missing /Contents.");

        // The value is zero-padded to fill the reserved space. A real DER signature can itself end
        // in 0x00, so the padding is removed by the length the DER structure declares.
        var contentsBytes = TrimDerPadding(contentsStr.Bytes.ToArray());

        // Reconstruct the signed byte ranges (everything except the /Contents hex literal)
        var signedContent = new byte[len0 + len1];
        pdfBytes.AsSpan(off0, len0).CopyTo(signedContent);
        pdfBytes.AsSpan(off1, len1).CopyTo(signedContent.AsSpan(len0));

        // Extract metadata
        var reason = ReadString(sigValue, "Reason");
        var location = ReadString(sigValue, "Location");
        var signingTime = PdfDate.Parse(ReadString(sigValue, "M"));

        // Anything besides this signature's own value in the gap would be unsigned content.
        if (off0 != 0 || !GapHoldsOnlyContents(pdfBytes, len0, off1, contentsStr))
        {
            return new PdfSignatureInfo
            {
                FieldName = fieldName,
                Reason = reason,
                Location = location,
                SigningTime = signingTime,
                ValidationError = "The /ByteRange leaves bytes other than the signature value unsigned."
            };
        }

        // Cryptographic verification
        var own = Permission(sigValue, core);
        return VerifyCms(
            sigValue.GetName(PdfName.SubFilter.Value) == "ETSI.RFC3161",
            signedContent,
            contentsBytes,
            fieldName,
            reason,
            location,
            signingTime,
            (long)off1 + len1 == pdfBytes.Length,
            () => SignatureUpdates.OnlyAddSignatures(pdfBytes.AsMemory(0, off1 + len1), core, own == 1, own == 1 ? 0 : certified)
        );
    }

    // §12.8.2.2, Table 254 — 0 without DocMDP; /P is 2 when it is missing. A value that is not known allows nothing.
    internal static int Permission(PdfDictionary sigValue, PdfDocumentCore core) =>
        (core.ResolveAny(sigValue["Reference"]) as PdfArray)?.Elements.Select(core.ResolveDict)
        .Where(static r => r?.GetName("TransformMethod") == "DocMDP")
        .Select(r => core.ResolveAny(core.ResolveDict(r!["TransformParams"])?["P"]) switch
            {
                null => 2,
                PdfInteger { Value: 2 or 3 } p => (int)p.Value,
                _ => 1
            }
        )
        .DefaultIfEmpty()
        .Min() ?? 0;

    /// <summary>Whether any object of the file is a signature.</summary>
    internal static bool HasSignature(ReadOnlyMemory<byte> file, string? password = null)
    {
        try
        {
            return HasSignature(PdfDocumentCore.Parse(file, password));
        }
        catch (PdfException)
        {
            return false; // a damaged file has to be rewritten anyway
        }
    }

    internal static bool HasSignature(PdfDocumentCore core) => core.CollectObjects().Any(static o => o.Value is PdfDictionary d && d[PdfName.ByteRange] is not null);

    private static bool GapHoldsOnlyContents(byte[] pdfBytes, int start, int end, PdfString contents)
    {
        try
        {
            var lexer = new Lexer(pdfBytes, start);
            var value = new PdfParser(pdfBytes).ReadValue(lexer);
            return pdfBytes[start] is (byte)'<' or (byte)'(' && lexer.Position == end &&
                   value is PdfString s && s.Bytes.Span.SequenceEqual(contents.Bytes.Span);
        }
        catch (PdfException)
        {
            return false;
        }
    }

    private static PdfSignatureInfo VerifyCms(
        bool isTimeStamp,
        byte[] signedContent,
        byte[] contentsBytes,
        string fieldName,
        string? reason,
        string? location,
        DateTimeOffset? signingTime,
        bool coversWholeDocument,
        Func<bool> onlySignaturesAdded
    )
    {
        X509Certificate2? signerCert = null;

        try
        {
            SignedCms cms;
            if (isTimeStamp)
            {
                // /Contents is an RFC 3161 token: it signs the hash of the byte ranges and the time, not the bytes themselves.
                if (!Rfc3161TimestampToken.TryDecode(contentsBytes, out var token, out var length) || length != contentsBytes.Length)
                    throw new CryptographicException("/Contents is not a time-stamp token.");
                if (!token.VerifySignatureForData(signedContent, out signerCert))
                    throw new CryptographicException("The time-stamp token does not match the signed bytes.");

                signingTime = token.TokenInfo.Timestamp;
                cms = token.AsSignedCms();
            }
            else
            {
                cms = new SignedCms(new ContentInfo(signedContent), true);
                cms.Decode(contentsBytes);
                signerCert = cms.SignerInfos.Count > 0 ? cms.SignerInfos[0].Certificate : null;

                // Verify the signature. CheckSignature(verifySignatureOnly: true) validates both
                // the message-digest attribute against the provided content AND the RSA/ECDSA
                // signature over the signed attributes — using the same internal hash computation
                // as ComputeSignature. A separate manual hash check would use the raw byte array
                // directly, which can disagree with how ContentInfo encodes the content internally
                // on certain platforms (arm64/net9), causing spurious verification failures.
                cms.CheckSignature(true);
            }

            // GetNameInfo(SimpleName) returns empty on macOS with MachineKeySet certs in .NET 9.
            // Parse CN directly from the SubjectName string as a reliable cross-platform approach.
            var signerName = signerCert is null ? string.Empty : ExtractCN(signerCert);

            // Step 3: verify the certificate chain (separately — failure here is not a document integrity failure)
            bool certValid;
            try
            {
                cms.CheckSignature(false);
                certValid = true;
            }
            catch
            {
                certValid = false;
            }

            var isUnchanged = coversWholeDocument || onlySignaturesAdded();
            return new PdfSignatureInfo
            {
                FieldName = fieldName,
                SignerName = signerName,
                Reason = reason,
                Location = location,
                SigningTime = signingTime,
                IsSignatureValid = isUnchanged,
                IsSignedRevisionValid = true,
                CoversWholeDocument = coversWholeDocument,
                ValidationError = isUnchanged ? null : "The file was changed after this signature was applied.",
                IsCertificateValid = certValid,
                Certificate = signerCert
            };
        }
        catch (Exception ex)
        {
            return new PdfSignatureInfo
            {
                FieldName = fieldName,
                Reason = reason,
                Location = location,
                SigningTime = signingTime,
                IsSignatureValid = false,
                CoversWholeDocument = coversWholeDocument,
                IsCertificateValid = false,
                ValidationError = ex.Message,
                Certificate = signerCert
            };
        }
    }

    // Extracts the Common Name from a certificate's SubjectName.
    // Parses the string form of the DN (e.g. "CN=Alice Smith, O=Foo") rather than using
    // GetNameInfo(SimpleName) which is unreliable on macOS with MachineKeySet certs in .NET 9.
    private static string ExtractCN(X509Certificate2 cert)
    {
        var dn = cert.SubjectName.Name;
        foreach (var trimmed in dn.Split(',')
                     .Select(static part => part.Trim())
                     .Where(static trimmed => trimmed.StartsWith("CN=", StringComparison.OrdinalIgnoreCase)))
            return trimmed[3..].Trim();

        return cert.GetNameInfo(X509NameType.SimpleName, false);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static PdfDictionary? ResolveAcroForm(PdfDocumentCore core)
    {
        try
        {
            var acroFormObj = core.Catalog[PdfName.AcroForm.Value];
            return Resolve<PdfDictionary>(acroFormObj, core);
        }
        catch (PdfException) { return null; }
    }

    private static T? Resolve<T>(PdfObject? obj, PdfDocumentCore core)
        where T : PdfObject => obj switch
    {
        T direct => direct,
        PdfIndirectReference r => core.ResolveIndirect(r.ObjectNumber).Value as T,
        _ => null
    };

    private static string? ReadString(PdfDictionary dict, string key) =>
        dict.Get<PdfString>(key) is { } s
            ? s.ToText()
            : null;

    // Returns the bytes up to the end of the first top-level DER/BER structure, discarding
    // only the zero padding that follows it. Falls back to legacy trailing-zero trimming if
    // the content is not parseable as a single ASN.1 value.
    private static byte[] TrimDerPadding(byte[] result)
    {
        try
        {
            var reader = new AsnReader(result, AsnEncodingRules.BER);
            var encoded = reader.PeekEncodedValue();
            // encoded is a slice of `result`; its Length is the true blob size (header + content).
            if (encoded.Length > 0 && encoded.Length <= result.Length)
                return result[..encoded.Length];
        }
        catch (AsnContentException)
        {
            // Not valid ASN.1 (corrupt/truncated /Contents) — fall through to legacy behaviour.
        }

        var len = result.Length;
        while (len > 0 && result[len - 1] == 0)
            len--;

        return result[..len];
    }

    private static PdfSignatureInfo Invalid(string fieldName, string reason, X509Certificate2? cert = null) =>
        new()
        {
            FieldName = fieldName,
            IsSignatureValid = false,
            IsCertificateValid = false,
            ValidationError = reason,
            Certificate = cert
        };
}
