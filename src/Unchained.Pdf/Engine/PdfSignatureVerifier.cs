using System.Formats.Asn1;
using System.Globalization;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;
using Unchained.Pdf.Parsing;

namespace Unchained.Pdf.Engine;

/// <summary>
///     Reads and cryptographically verifies digital signatures embedded in a PDF document.
///     Supports <c>adbe.pkcs7.detached</c> signatures per ISO 32000-1 §12.8.3.
/// </summary>
internal static class PdfSignatureVerifier
{
    internal static IReadOnlyList<PdfSignatureInfo> Verify(byte[] pdfBytes, PdfDocumentCore core)
    {
        var results = new List<PdfSignatureInfo>();

        // Find all signature fields in the AcroForm
        var acroForm = ResolveAcroForm(core);
        if (acroForm is null)
            return results;

        Collect(acroForm[PdfName.Fields], string.Empty, false, 0);
        return results;

        // /FT and /V are inheritable, and a field may be the child of another one (§12.7.3.1).
        void Collect(PdfObject? list, string prefix, bool isSignature, int depth)
        {
            foreach (var field in (core.ResolveAny(list) as PdfArray)?.Elements.Select(core.ResolveDict).OfType<PdfDictionary>() ?? [])
            {
                var name = (core.ResolveAny(field[PdfName.T]) as PdfString)?.ToText();
                var fullName = name is null ? prefix : prefix.Length > 0 ? $"{prefix}.{name}" : name;
                var isSignatureField = field.GetName(PdfName.FT.Value) is { } type ? type == PdfName.Sig.Value : isSignature;
                if (isSignatureField && core.ResolveDict(field[PdfName.V]) is { } value)
                    results.Add(VerifySignature(pdfBytes, value, fullName, core));
                else if (depth < 64)
                    Collect(field[PdfName.Kids], fullName, isSignatureField, depth + 1);
            }
        }
    }

    private static PdfSignatureInfo VerifySignature(byte[] pdfBytes, PdfDictionary sigValue, string fieldName, PdfDocumentCore core)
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
        var signingTime = ReadPdfDate(ReadString(sigValue, "M"));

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
        return VerifyCms(
            signedContent,
            contentsBytes,
            fieldName,
            reason,
            location,
            signingTime,
            (long)off1 + len1 == pdfBytes.Length,
            () => SignatureUpdates.OnlyAddSignatures(pdfBytes.AsMemory(0, off1 + len1), core)
        );
    }

    /// <summary>Whether any object of the file is a signature.</summary>
    internal static bool HasSignature(ReadOnlyMemory<byte> file)
    {
        try
        {
            return PdfDocumentCore.Parse(file).CollectObjects().Any(static o => o.Value is PdfDictionary d && d[PdfName.ByteRange] is not null);
        }
        catch (PdfException)
        {
            return false; // a damaged file has to be rewritten anyway
        }
    }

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
            var contentInfo = new ContentInfo(signedContent);
            var cms = new SignedCms(contentInfo, true);
            cms.Decode(contentsBytes);

            // GetNameInfo(SimpleName) returns empty on macOS with MachineKeySet certs in .NET 9.
            // Parse CN directly from the SubjectName string as a reliable cross-platform approach.
            signerCert = cms.SignerInfos.Count > 0 ? cms.SignerInfos[0].Certificate : null;
            var signerName = signerCert is null ? string.Empty : ExtractCN(signerCert);

            // Verify the signature. CheckSignature(verifySignatureOnly: true) validates both
            // the message-digest attribute against the provided content AND the RSA/ECDSA
            // signature over the signed attributes — using the same internal hash computation
            // as ComputeSignature. A separate manual hash check would use the raw byte array
            // directly, which can disagree with how ContentInfo encodes the content internally
            // on certain platforms (arm64/net9), causing spurious verification failures.
            cms.CheckSignature(true);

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

    // ReSharper disable once CommentTypo
    // Parse PDF date string D:YYYYMMDDHHmmSSZ
    private static DateTimeOffset? ReadPdfDate(string? dateStr)
    {
        if (dateStr is null || !dateStr.StartsWith("D:", StringComparison.Ordinal))
            return null;

        var s = dateStr[2..];
        return s.Length < 14
            ? null
            : DateTimeOffset.TryParseExact(
                s[..14],
                "yyyyMMddHHmmss",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal,
                out var result
            )
                ? result
                : null;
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
