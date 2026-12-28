using System.Buffers;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Unchained.Drawing.Primitives.Extensions;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;
using Unchained.Pdf.Writing;

namespace Unchained.Pdf.Engine;

/// <summary>
///     Creates digitally signed PDF documents using PKCS#7 detached signatures
///     per ISO 32000-1 §12.8.3 (SubFilter <c>adbe.pkcs7.detached</c>).
///     <para>
///         Uses a two-pass approach: write the PDF with fixed-size placeholders, locate
///         their byte offsets, compute the signature over the two byte ranges, and patch
///         the placeholders in-place. Document size is preserved byte-for-byte.
///     </para>
/// </summary>
internal static class PdfSigner
{
    // Bytes reserved for the PKCS#7 DER signature blob. 8 KB is sufficient for
    // typical certificate chains (1–3 certs, RSA-2048 or EC-256).
    private const int SignatureReservedBytes = 8192;
    // Hex representation: 2 chars per byte, plus < and >
    private const int ContentsHexLen = (SignatureReservedBytes * 2) + 2; // <hex> total

    // Placeholder values written to /ByteRange before the true byte offsets are known;
    // replaced with actual values after the document is serialized.
    private const long ByteRangeSentinel0 = 1111111111L;
    private const long ByteRangeSentinel1 = 2222222222L;
    private const long ByteRangeSentinel2 = 3333333333L;
    private const long ByteRangeSentinel3 = 4444444444L;

    // PdfWriter format: [1111111111 2222222222 3333333333 4444444444]
    // = 1 + 10 + 1 + 10 + 1 + 10 + 1 + 10 + 1 = 45 chars
    private const int ByteRangePlaceholderLen = 45;

    // Sentinel integers for the /ByteRange array placeholder.
    // Four different 10-digit numbers give a unique, easily searchable byte sequence.
    private static readonly PdfArray ByteRangePlaceholder = new(
        [
            new PdfInteger(ByteRangeSentinel0),
            new PdfInteger(ByteRangeSentinel1),
            new PdfInteger(ByteRangeSentinel2),
            new PdfInteger(ByteRangeSentinel3)
        ]
    );

    // ── Public entry point ────────────────────────────────────────────────────

    internal static byte[] Sign(PdfDocumentAdapter document, X509Certificate2 certificate, SignatureOptions opts)
    {
        var core = document.Core;
        if (core.IsEncrypted)
            throw new InvalidOperationException("Cannot sign an encrypted PDF. Sign before encrypting, or decrypt first.");

        // ── Step 1: collect existing objects ──────────────────────────────────
        var (objects, maxObj) = MutationHelper.CollectWithMax(core);

        // ── Step 2: create signature objects ──────────────────────────────────
        var sigValueNum = maxObj + 1;
        var sigFieldNum = FindUnsignedField(objects, core, opts.FieldName) ?? maxObj + 2;
        var sigValueRef = new PdfIndirectReference(sigValueNum, 0);
        var sigFieldRef = new PdfIndirectReference(sigFieldNum, 0);

        var now = opts.SigningTime ?? DateTimeOffset.UtcNow;

        var sigValueDict = BuildSignatureValueDict(opts, now);

        // ── Step 3: sign the prepared field, or add one to the form ───────────
        if (objects.FindIndex(o => o.ObjectNumber == sigFieldNum) is var index and >= 0)
            objects[index] = new PdfIndirectObject(sigFieldNum, 0, new PdfDictionary(new Dictionary<string, PdfObject>(((PdfDictionary)objects[index].Value).Entries) { [PdfName.V.Value] = sigValueRef }));
        else
        {
            UpdateForm(objects, core, sigFieldRef);
            objects.Add(new PdfIndirectObject(sigFieldNum, 0, BuildSignatureFieldDict(sigValueRef, UniqueFieldName(core, opts.FieldName))));
        }

        // ── Step 4: assemble all objects and write first pass ─────────────────
        objects.Add(new PdfIndirectObject(sigValueNum, 0, sigValueDict));

        // Rewriting a signed file would destroy the signatures in it (§7.5.6, §12.8.1).
        var trailer = BuildTrailer(objects, core);
        var isUpdate = !document.Original.IsEmpty && PdfSignatureVerifier.HasSignature(document.Original);
        var buf = isUpdate ? IncrementalUpdate.Write(document.Original, objects, trailer) : WriteObjects(objects, trailer);
        var newBytes = isUpdate ? document.Original.Length : 0;

        // ── Step 5: locate the /Contents placeholder (<0000…0000>) ───────────
        var contentsStart = FindContentsPlaceholder(buf, newBytes);
        if (contentsStart < 0)
            throw new InvalidOperationException("Signature /Contents placeholder not found in serialized PDF.");

        // contentsStart = index of '<', contentsEnd = index after '>'
        var contentsEnd = contentsStart + ContentsHexLen;

        // ── Step 6: patch /ByteRange with actual byte offsets ─────────────────
        const long off0 = 0;
        long len0 = contentsStart;
        long off1 = contentsEnd, len1 = buf.Length - contentsEnd;

        PatchByteRange(buf.AsSpan(newBytes), off0, len0, off1, len1);

        // ── Step 7: hash the two byte ranges ──────────────────────────────────
        var hashInput = new byte[len0 + len1];
        buf.AsSpan(0, (int)len0).CopyTo(hashInput);
        buf.AsSpan((int)off1, (int)len1).CopyTo(hashInput.AsSpan((int)len0));

        // ── Step 8: create PKCS#7 detached signature ──────────────────────────
        // Pass the same `now` used for /M so the Pkcs9SigningTime attribute and the
        // /M dictionary entry are always identical — a single UtcNow call for the
        // whole Sign operation eliminates any cross-second-boundary inconsistency.
        var signatureBytes = CreatePkcs7Signature(hashInput, certificate, opts, now);
        if (signatureBytes.Length > SignatureReservedBytes)
        {
            throw new InvalidOperationException(
                $"PKCS#7 signature ({signatureBytes.Length} bytes) exceeds reserved space ({SignatureReservedBytes} bytes). " +
                "Increase SignatureReservedBytes or reduce certificate chain depth."
            );
        }

        // ── Step 9: patch /Contents with the actual signature ─────────────────
        PatchContents(buf, contentsStart, signatureBytes);

        return buf;
    }

    // ── Object builders ───────────────────────────────────────────────────────

    private static PdfDictionary BuildSignatureValueDict(SignatureOptions opts, DateTimeOffset now)
    {
        var entries = new Dictionary<string, PdfObject>
        {
            [PdfName.Type.Value] = PdfName.Sig,
            [PdfName.Filter.Value] = PdfName.AdobePPKLite,
            // ReSharper disable once StringLiteralTypo
            [PdfName.SubFilter.Value] = PdfName.AdbePkcs7Detached,
            // Placeholder array — patched in Step 6
            [PdfName.ByteRange.Value] = ByteRangePlaceholder,
            // Placeholder hex-zero string — patched in Step 9
            [PdfName.Contents.Value] = new PdfString(new byte[SignatureReservedBytes], true),
            [PdfName.M.Value] = PdfString.FromLatin1(FormatPdfDate(now))
        };

        if (opts.Reason is not null)
            entries[PdfName.Reason.Value] = PdfString.FromText(opts.Reason);
        if (opts.Location is not null)
            entries[PdfName.Location.Value] = PdfString.FromText(opts.Location);
        if (opts.ContactInfo is not null)
            entries[PdfName.ContactInfo.Value] = PdfString.FromText(opts.ContactInfo);

        return new PdfDictionary(entries);
    }

    private static PdfDictionary BuildSignatureFieldDict(PdfObject sigValueRef, string fieldName) =>
        new(
            new Dictionary<string, PdfObject>
            {
                [PdfName.FT.Value] = PdfName.Sig,
                [PdfName.Type.Value] = PdfName.Annot,
                [PdfName.Subtype.Value] = PdfName.Widget,
                [PdfName.T.Value] = PdfString.FromText(fieldName),
                [PdfName.V.Value] = sigValueRef,
                // Zero-size invisible widget — no visual appearance required
                [PdfName.Rect.Value] = new PdfArray(
                    [
                        new PdfInteger(0), new PdfInteger(0),
                        new PdfInteger(0), new PdfInteger(0)
                    ]
                ),
                [PdfName.F.Value] = new PdfInteger(4) // Print flag
            }
        );

    // ── Form mutation ─────────────────────────────────────────────────────────

    // A signature field that was prepared for this signature, on top level and without a value (§12.7.4.5).
    private static int? FindUnsignedField(List<PdfIndirectObject> objects, PdfDocumentCore core, string name)
    {
        foreach (var reference in RootFields(core).OfType<PdfIndirectReference>())
        {
            if (objects.Any(o => o.ObjectNumber == reference.ObjectNumber) && core.ResolveDict(reference) is { } field &&
                field.GetName(PdfName.FT.Value) == PdfName.Sig.Value && core.ResolveAny(field[PdfName.V]) is null or PdfNull && ReadName(core, field) == name)
                return reference.ObjectNumber;
        }

        return null;
    }

    // Two fields must not share a name (§12.7.3.2).
    private static string UniqueFieldName(PdfDocumentCore core, string name)
    {
        var names = RootFields(core).Select(core.ResolveDict).OfType<PdfDictionary>().Select(f => ReadName(core, f)).ToHashSet();
        var result = name;
        for (var i = 2; names.Contains(result); i++)
            result = $"{name}_{i}";
        return result;
    }

    private static string? ReadName(PdfDocumentCore core, PdfDictionary field) => (core.ResolveAny(field[PdfName.T]) as PdfString)?.ToText();

    private static IReadOnlyList<PdfObject> RootFields(PdfDocumentCore core) =>
        (core.ResolveAny(core.ResolveDict(core.Catalog[PdfName.AcroForm])?["Fields"]) as PdfArray)?.Elements ?? [];

    private static void UpdateForm(List<PdfIndirectObject> objects, PdfDocumentCore core, PdfObject sigFieldRef)
    {
        // Change the form where it is stored: in an object of its own or in the catalog.
        var form = core.Catalog[PdfName.AcroForm];
        var formDict = core.ResolveDict(form);
        var entries = new Dictionary<string, PdfObject>(formDict?.Entries ?? new Dictionary<string, PdfObject>())
        {
            ["Fields"] = new PdfArray([.. RootFields(core), sigFieldRef]),
            // Bit 1 = signatures exist, bit 2 = append only (Table 219).
            ["SigFlags"] = new PdfInteger(core.ResolveAny(formDict?["SigFlags"]).ReadInt() | 3)
        };

        if (form is PdfIndirectReference reference && formDict is not null)
            Replace(reference.ObjectNumber, new PdfDictionary(entries));
        else
        {
            Replace(
                MutationHelper.GetRootRef(core.Trailer).ObjectNumber,
                new PdfDictionary(new Dictionary<string, PdfObject>(core.Catalog.Entries) { [PdfName.AcroForm.Value] = new PdfDictionary(entries) })
            );
        }

        void Replace(int number, PdfObject value) => objects[objects.FindIndex(o => o.ObjectNumber == number)] = new PdfIndirectObject(number, 0, value);
    }

    // ── Serialization ─────────────────────────────────────────────────────────

    private static PdfDictionary BuildTrailer(IReadOnlyCollection<PdfIndirectObject> objects, PdfDocumentCore core)
    {
        var maxObj = objects.Count > 0 ? objects.Max(static o => o.ObjectNumber) : 0;
        var entries = new Dictionary<string, PdfObject>
        {
            [PdfName.Size.Value] = new PdfInteger(maxObj + 1),
            [PdfName.Root.Value] = core.Trailer[PdfName.Root]!
        };
        if (core.Trailer[PdfName.Info] is { } info)
            entries[PdfName.Info.Value] = info;
        if (core.Trailer[PdfName.ID] is { } id)
            entries[PdfName.ID.Value] = id;

        return new PdfDictionary(entries);
    }

    private static byte[] WriteObjects(IReadOnlyList<PdfIndirectObject> objects, PdfDictionary trailer)
    {
        var buf = new ArrayBufferWriter<byte>();
        using var writer = new PdfWriter(buf);
        writer.Write(objects, trailer);

        return buf.WrittenMemory.ToArray();
    }

    // ── Placeholder location ──────────────────────────────────────────────────

    // Searches for '<' followed by (SignatureReservedBytes * 2) hex zero chars followed by '>'.
    // Uses a short prefix scan to avoid full O(n²) search.
    private static int FindContentsPlaceholder(byte[] buf, int start)
    {
        // Search for '<' (0x3C) + at least 8 '0' chars (0x30) — unique enough as an anchor
        var anchor = "<00000000"u8;
        for (var i = start; i <= buf.Length - ContentsHexLen; i++)
        {
            if (!buf.AsSpan(i, anchor.Length).SequenceEqual(anchor))
                continue;

            // Verify full placeholder: '<' + (ReservedBytes*2) zeros + '>'
            if (buf[i] != '<')
                continue;

            var allZeros = true;
            for (var j = 1; j <= SignatureReservedBytes * 2; j++)
            {
                if (buf[i + j] == (byte)'0')
                    continue;

                allZeros = false;
                break;
            }

            if (!allZeros)
                continue;

            if (buf[i + (SignatureReservedBytes * 2) + 1] != '>')
                continue;

            return i;
        }

        return -1;
    }

    // ── Patching ──────────────────────────────────────────────────────────────

    // Replaces the sentinel [1111111111 2222222222 3333333333 4444444444] with actual values.
    // ReSharper disable BadListLineBreaks
    private static void PatchByteRange(
            Span<byte> buf,
            long off0,
            long len0,
            long off1,
            long len1
        )
        // ReSharper restore BadListLineBreaks
    {
        // Build the replacement string, padded to ByteRangePlaceholderLen
        var replacement = $"[{off0} {len0} {off1} {len1}]";
        replacement = replacement.PadRight(ByteRangePlaceholderLen);
        var replacementBytes = Encoding.ASCII.GetBytes(replacement);

        // Sentinel bytes to search for
        var sentinel = $"[{ByteRangeSentinel0} {ByteRangeSentinel1} {ByteRangeSentinel2} {ByteRangeSentinel3}]";
        var sentinelBytes = Encoding.ASCII.GetBytes(sentinel);

        var idx = buf.IndexOf(sentinelBytes);
        if (idx < 0)
            throw new InvalidOperationException("/ByteRange placeholder not found in serialized PDF.");

        replacementBytes.CopyTo(buf[idx..]);
    }

    // Hex-encodes the signature bytes into the <0000...> placeholder.
    // Remaining zeros pad the rest of the reserved space.
    private static void PatchContents(IList<byte> buf, int contentsStart, IEnumerable<byte> signatureBytes)
    {
        // contentsStart = index of '<'
        // contentsStart + 1 = first hex char
        var pos = contentsStart + 1;

        foreach (var hex in signatureBytes.Select(static t => t.ToHex2()))
        {
            buf[pos++] = (byte)hex[0];
            buf[pos++] = (byte)hex[1];
        }
        // Remaining bytes are already '0' from the placeholder — no need to clear.
    }

    // ── PKCS#7 / CMS ─────────────────────────────────────────────────────────

    private static byte[] CreatePkcs7Signature(
        byte[] content,
        X509Certificate2 certificate,
        SignatureOptions opts,
        DateTimeOffset now
    )
    {
        var contentInfo = new ContentInfo(content);
        var cms = new SignedCms(contentInfo, true);

        var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, certificate)
        {
            DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1"), // SHA-256
            IncludeOption = opts.CertificateIncludeOption
        };

        // Use the same timestamp that was written to /M so the Pkcs9SigningTime
        // attribute is always consistent with the /M entry in the sig dictionary.
        _ = signer.SignedAttributes.Add(new Pkcs9SigningTime(now.UtcDateTime));

        cms.ComputeSignature(signer);

        return cms.Encode();
    }

    // ── Utilities ─────────────────────────────────────────────────────────────

    // ReSharper disable once CommentTypo
    // PDF date format: D:YYYYMMDDHHmmSSZ (UTC)
    private static string FormatPdfDate(DateTimeOffset dt)
    {
        var u = dt.UtcDateTime;
        return $"D:{u:yyyyMMddHHmmss}Z";
    }
}
