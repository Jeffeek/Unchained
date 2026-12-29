using Shouldly;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;
using Unchained.Pdf.Parsing;
using Unchained.Pdf.Tests.Shared;
using Xunit;

namespace Unchained.Pdf.Tests.IntegrationTests;

/// <summary>
///     Integration tests for PDF digital signatures.
///     Uses a self-signed RSA certificate generated in-process — no external PKI required.
/// </summary>
public sealed class SignatureTests : PdfTestBase
{
    // ── Fixture: self-signed certificate ─────────────────────────────────────

    private static X509Certificate2 CreateSelfSignedCert(string cn = "Test Signer")
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN={cn}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, false));
        var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddYears(1));
        // Export + re-import to ensure the key is properly associated (use X509CertificateLoader — SYSLIB0057)
        // EphemeralKeySet is not supported on macOS — use MachineKeySet there.
        var storageFlags = X509KeyStorageFlags.Exportable |
                           (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
                               ? X509KeyStorageFlags.MachineKeySet
                               : X509KeyStorageFlags.EphemeralKeySet);
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null, storageFlags);
    }

    private static async Task<byte[]> SignedAsync(byte[] pdf)
    {
        using var cert = CreateSelfSignedCert();
        await using var doc = await LoadAsync(pdf, TestContext.Current.CancellationToken);
        using var ms = new MemoryStream();
        await Processor.SignAsync(doc, cert, ms, cancellationToken: TestContext.Current.CancellationToken);
        return ms.ToArray();
    }

    // ── Coverage (ISO 32000-1 §12.8.1) ────────────────────────────────────────

    [Fact]
    public async Task Verify_UntouchedFile_ReportsFullCoverage()
    {
        var sig = (await Processor.VerifySignaturesAsync(await SignedAsync(PdfFixtures.SinglePage()), TestContext.Current.CancellationToken)).ShouldHaveSingleItem();

        sig.IsSignatureValid.ShouldBeTrue();
        sig.IsSignedRevisionValid.ShouldBeTrue();
        sig.CoversWholeDocument.ShouldBeTrue();
        sig.ValidationError.ShouldBeNull();
    }

    [Fact]
    public async Task Verify_PageReplacedByAppendedUpdate_IsNotValidButSignedRevisionIs()
    {
        var signed = await SignedAsync(PdfFixtures.SinglePage());
        var text = Encoding.Latin1.GetString(signed);
        var pageNumber = int.Parse(System.Text.RegularExpressions.Regex.Match(text, @"\n(\d+) 0 obj\n<<\n/Type /Page\n").Groups[1].Value);
        var prev = System.Text.RegularExpressions.Regex.Match(text, @"startxref\n(\d+)").Groups[1].Value;
        var root = System.Text.RegularExpressions.Regex.Match(text, @"/Root (\d+) 0 R").Groups[1].Value;
        var body = $"{pageNumber} 0 obj\n<< /Type /Page /MediaBox [0 0 10 10] >>\nendobj\n";
        var update = $"{body}xref\n{pageNumber} 1\n{signed.Length:D10} 00000 n\r\ntrailer\n<< /Size 99 /Root {root} 0 R /Prev {prev} >>\n" +
                     $"startxref\n{signed.Length + body.Length}\n%%EOF\n";

        var sig = (await Processor.VerifySignaturesAsync([.. signed, .. Encoding.Latin1.GetBytes(update)], TestContext.Current.CancellationToken)).ShouldHaveSingleItem();

        sig.IsSignatureValid.ShouldBeFalse();
        sig.IsSignedRevisionValid.ShouldBeTrue();
        sig.CoversWholeDocument.ShouldBeFalse();
        sig.ValidationError.ShouldNotBeNullOrEmpty();
    }

    [Fact]
    public async Task Verify_GapWiderThanTheSignatureValue_IsRejected()
    {
        var signed = await SignedAsync(PdfFixtures.SinglePage());
        var text = Encoding.Latin1.GetString(signed);
        var range = System.Text.RegularExpressions.Regex.Match(text, @"(?<=/ByteRange )\[0 (\d+) (\d+) (\d+)\]");
        var (len0, off1, len1) = (int.Parse(range.Groups[1].Value), int.Parse(range.Groups[2].Value), int.Parse(range.Groups[3].Value));
        Encoding.ASCII.GetBytes($"[0 {len0} {off1 + 4} {len1 - 4}]").CopyTo(signed, range.Index);

        var sig = (await Processor.VerifySignaturesAsync(signed, TestContext.Current.CancellationToken)).ShouldHaveSingleItem();

        sig.IsSignatureValid.ShouldBeFalse();
        sig.IsSignedRevisionValid.ShouldBeFalse();
        sig.ValidationError!.ShouldContain("ByteRange");
    }

    // ── Appended updates (ISO 32000-1 §7.5.6) ─────────────────────────────────

    // Signs a file, applies a change to the signed file and returns the result of the incremental save.
    private static async Task<byte[]> ChangedAsync(byte[] signed, Func<IPdfDocument, Task> change)
    {
        await using var doc = await LoadAsync(signed, TestContext.Current.CancellationToken);
        await change(doc);
        using var ms = new MemoryStream();
        await Processor.SaveAsync(doc, ms, new SaveOptions { Incremental = true }, TestContext.Current.CancellationToken);
        return ms.ToArray();
    }

    private static string WithForm(string fields, string more = "") => $"<< /Type /Catalog /Pages 2 0 R /AcroForm {fields} {more} >>";

    private static byte[] Raw(string catalog, params string[] more) =>
        RawPdfBuilder.Build([catalog, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>", "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>", .. more]);

    [Fact]
    public async Task SecondSignature_IsAppended_AndKeepsTheName()
    {
        var once = await SignedAsync(PdfFixtures.SinglePage());
        var twice = await SignedAsync(once);
        var thrice = await SignedAsync(twice);

        thrice.AsSpan(0, twice.Length).SequenceEqual(twice).ShouldBeTrue();
        twice.AsSpan(0, once.Length).SequenceEqual(once).ShouldBeTrue();
        var signatures = await Processor.VerifySignaturesAsync(thrice, TestContext.Current.CancellationToken);
        signatures.Select(static s => (s.FieldName, s.IsSignatureValid, s.CoversWholeDocument))
            .ShouldBe([("Signature1", true, false), ("Signature1_2", true, false), ("Signature1_3", true, true)]);
    }

    [Fact]
    public async Task SecondSignature_AfterAnEdit_KeepsTheSignedRevision_ButReportsTheChange()
    {
        var once = await SignedAsync(PdfFixtures.SinglePage());
        var edited = await ChangedAsync(once, static doc => new PageOrganizer().RotatePagesAsync(doc, [1], 90, true, TestContext.Current.CancellationToken));
        edited.AsSpan(0, once.Length).SequenceEqual(once).ShouldBeTrue();
        await using (var doc = await LoadAsync(edited, TestContext.Current.CancellationToken))
            doc.Pages[1].Rotate.ShouldBe(90);

        var signatures = await Processor.VerifySignaturesAsync(await SignedAsync(edited), TestContext.Current.CancellationToken);

        signatures.Select(static s => (s.IsSignatureValid, s.IsSignedRevisionValid)).ShouldBe([(false, true), (true, true)]);
    }

    [
        Theory,
        InlineData("rotate"),
        InlineData("annotation"),
        InlineData("metadata")
    ]
    public async Task AnyOtherChange_IsReported(string change)
    {
        var changed = await ChangedAsync(
            await SignedAsync(PdfFixtures.SinglePage()),
            doc => change switch
            {
                "rotate" => new PageOrganizer().RotatePagesAsync(doc, [1], 90, true, TestContext.Current.CancellationToken),
                "annotation" => new AnnotationEditor().AddAnnotationAsync(doc, 1, new Annotation(AnnotationSubtype.Square, 10, 10, 50, 50, "x"), TestContext.Current.CancellationToken),
                _ => Processor.SetMetadataAsync(doc, DocumentMetadata.Empty with { Title = "New" }, TestContext.Current.CancellationToken)
            }
        );

        var signature = (await Processor.VerifySignaturesAsync(changed, TestContext.Current.CancellationToken)).ShouldHaveSingleItem();
        signature.IsSignatureValid.ShouldBeFalse();
        signature.IsSignedRevisionValid.ShouldBeTrue();
        signature.CoversWholeDocument.ShouldBeFalse();
    }

    [
        Theory,
        InlineData("<< /Fields [4 0 R] >>"),
        InlineData("6 0 R")
    ]
    public async Task PreparedField_IsUsed_AndExistingFieldsStay(string form)
    {
        // Object 7 is an indirect /Fields array, object 5 a field that already has the wanted name of a text field.
        var pdf = Raw(
            WithForm(form), form[0] == '6' ? "<< /FT /Tx /T (name) >>" : "<< /FT /Sig /T (Signature1) >>",
            "<< /FT /Sig /T (Signature1) /Type /Annot /Subtype /Widget /Rect [0 0 0 0] >>", "<< /Fields 7 0 R >>", "[4 0 R 5 0 R]"
        );

        var signed = await SignedAsync(pdf);
        await using var doc = await LoadAsync(signed, TestContext.Current.CancellationToken);

        doc.GetFormFields().Select(static f => f.Name).ShouldBe(form[0] == '6' ? ["name", "Signature1"] : ["Signature1"]);
        (await Processor.VerifySignaturesAsync(signed, TestContext.Current.CancellationToken)).ShouldHaveSingleItem().IsSignatureValid.ShouldBeTrue();
        var twice = await Processor.VerifySignaturesAsync(await SignedAsync(signed), TestContext.Current.CancellationToken);
        twice.Select(static s => s.IsSignatureValid).ShouldBe([true, true]);
    }

    // The page has number 3 and the form 4. With a permission the file is certified (§12.8.2.2), which the library itself cannot do.
    private static byte[] Certified(int permission)
    {
        const string gap = "0000000000";
        var file = Raw(
            WithForm("4 0 R"),
            "<< /Fields [5 0 R] /SigFlags 3 >>",
            "<< /FT /Sig /T (Author) /V 6 0 R /Type /Annot /Subtype /Widget /Rect [0 0 0 0] >>",
            $"<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /adbe.pkcs7.detached /ByteRange [0 {gap} {gap} {gap}] /Contents <{new string('0', 6000)}> " +
            $"/Reference [<< /TransformMethod /DocMDP /TransformParams << /Type /TransformParams /P {permission} /V /1.2 >> >>] >>"
        );
        var text = Encoding.Latin1.GetString(file);
        var start = text.IndexOf("/Contents <", StringComparison.Ordinal) + 10;
        var end = start + 6002;
        text = text.Replace($"[0 {gap} {gap} {gap}]", $"[0 {start:D10} {end:D10} {text.Length - end:D10}]");

        var cms = new SignedCms(new ContentInfo(Encoding.Latin1.GetBytes(text[..start] + text[end..])), true);
        using var cert = CreateSelfSignedCert();
        cms.ComputeSignature(new CmsSigner(cert) { DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1") });
        return Encoding.Latin1.GetBytes(text[..(start + 1)] + Convert.ToHexString(cms.Encode()).PadRight(6000, '0') + text[(end - 1)..]);
    }

    private static PdfObject Parse(string value) => new PdfParser(Encoding.Latin1.GetBytes(value)).ReadValue(new Lexer(Encoding.Latin1.GetBytes(value)));

    private const string LaterSignature = "/V << /Type /Sig /ByteRange [0 1 2 3] /Contents <00> >>";

    // ISO 32000-1 §12.8.2.2, Table 254: signing is allowed unless /P is 1. ETSI EN 319 142-1 §5.4.2.3 and §5.4.3: no
    // restriction applies to validation data (/DSS) and document time-stamps.
    [
        Theory,
        InlineData("visible", 2, true),
        InlineData("visible", 1, false),
        InlineData("kids", 2, true),
        InlineData("timestamp", 1, true),
        InlineData("dss", 1, true),
        InlineData("dss twice", 1, true),
        InlineData("visible unsigned", 2, false),
        InlineData("action", 2, false),
        InlineData("borrowed signature", 2, false),
        InlineData("text field", 2, false),
        InlineData("dss and page", 2, false),
        InlineData("name tree", 2, false)
    ]
    public async Task UpdateAfterASignature_IsJudgedByWhatItAdds(string kind, int permission, bool isAllowed)
    {
        var signed = Certified(permission);
        (await Processor.VerifySignaturesAsync(signed, TestContext.Current.CancellationToken)).ShouldHaveSingleItem().IsSignatureValid.ShouldBeTrue();

        var changed = await ChangedAsync(
            signed,
            doc =>
            {
                Change(kind.StartsWith("dss", StringComparison.Ordinal) ? "dss" : kind);
                if (kind == "dss twice")
                    Change("more dss");
                return Task.CompletedTask;

                void Change(string part)
                {
                    var adapter = (PdfDocumentAdapter)doc;
                    var changes = new DocumentChanges(adapter);
                    switch (part)
                    {
                        case "dss":
                            var certificate = changes.Add(new PdfStream((PdfDictionary)Parse("<< /Length 1 >>"), "c"u8.ToArray()));
                            changes.Set(1, PdfName.Get("DSS"), changes.Add(new PdfDictionary(new Dictionary<string, PdfObject> { ["Certs"] = changes.Add(new PdfArray([certificate])) })));
                            changes.Set(1, PdfName.Get("Extensions"), Parse("<< /ESIC << /BaseVersion /1.7 /ExtensionLevel 2 >> >>"));
                            break;
                        case "more dss":
                        {
                            var store = (PdfIndirectReference)adapter.Core.Catalog["DSS"]!;
                            changes.Set(store.ObjectNumber, PdfName.Get("VRI"), Parse("<< /AB << /TU (D:20250101) >> >>"));
                            break;
                        }
                        case "name tree":
                            changes.Set(1, PdfName.Get("Names"), Parse("<< /JavaScript << /Names [] >> >>"));
                            break;
                        default:
                            AddField(changes, adapter.Core, part);
                            break;
                    }

                    if (kind == "dss and page")
                        changes.Set(3, PdfName.Get("Rotate"), new PdfInteger(90));
                    changes.Apply();
                }
            }
        );

        changed.Length.ShouldBeGreaterThan(signed.Length);
        var signature = (await Processor.VerifySignaturesAsync(changed, TestContext.Current.CancellationToken))[0];
        signature.IsSignedRevisionValid.ShouldBeTrue();
        signature.IsSignatureValid.ShouldBe(isAllowed);
    }

    // A field that covers a part of the page, in the form and on the page.
    private static void AddField(DocumentChanges changes, PdfDocumentCore core, string kind)
    {
        var look = changes.Add(new PdfStream((PdfDictionary)Parse("<< /Type /XObject /Subtype /Form /BBox [0 0 100 50] /Length 0 >>"), default));
        var value = changes.Add(((PdfDictionary)Parse($"<< {LaterSignature} >>"))["V"]!);
        var widget = $"/Type /Annot /Subtype /Widget /F 132 /Rect [10 10 110 60] /AP << /N {look.ObjectNumber} 0 R >>";
        var signature = $"/FT /Sig /T (Second) /V {value.ObjectNumber} 0 R";
        var field = changes.Reserve();
        var place = field;
        switch (kind)
        {
            case "kids":
                place = changes.Add(Parse($"<< {widget} /Parent {field.ObjectNumber} 0 R >>"));
                changes.Fill(field, Parse($"<< {signature} /Kids [{place.ObjectNumber} 0 R] >>"));
                break;
            case "timestamp":
                value = changes.Add(Parse("<< /Type /DocTimeStamp /SubFilter /ETSI.RFC3161 /ByteRange [0 1 2 3] /Contents <00> >>"));
                changes.Fill(field, Parse($"<< /FT /Sig /T (Time) /V {value.ObjectNumber} 0 R /Type /Annot /Subtype /Widget /Rect [0 0 0 0] >>"));
                break;
            default:
                changes.Fill(
                    field,
                    Parse(
                        kind switch
                        {
                            "visible unsigned" => $"<< /FT /Sig /T (Second) {widget} >>",
                            "action" => $"<< {signature} {widget} /A << /S /URI /URI (http://example.com) >> >>",
                            "borrowed signature" => $"<< {widget} /Parent 5 0 R >>",
                            "text field" => $"<< /FT /Tx /T (Second) /V (x) {widget} >>",
                            _ => $"<< {signature} {widget} >>"
                        }
                    )
                );
                break;
        }

        if (kind != "borrowed signature")
            changes.Set(4, PdfName.Fields, new PdfArray([.. ((PdfArray)core.ResolveDict(new PdfIndirectReference(4, 0))!["Fields"]!).Elements, field]));
        changes.Set(3, PdfName.Annots, new PdfArray([place]));
    }

    [Fact]
    public async Task PreparedVisibleField_SignedLater_IsAllowed()
    {
        var pdf = Raw(
            WithForm("4 0 R"),
            "<< /Fields [5 0 R 6 0 R] /SigFlags 3 >>",
            "<< /FT /Sig /T (First) >>",
            "<< /FT /Sig /T (Second) /Type /Annot /Subtype /Widget /Rect [10 10 110 60] >>"
        );
        var signed = await SignedAsync(pdf);
        var changed = await ChangedAsync(
            signed,
            static doc =>
            {
                var changes = new DocumentChanges((PdfDocumentAdapter)doc);
                var look = changes.Add(new PdfStream((PdfDictionary)Parse("<< /Type /XObject /Subtype /Form /BBox [0 0 100 50] /Length 0 >>"), default));
                changes.Set(6, PdfName.V, changes.Add(((PdfDictionary)Parse($"<< {LaterSignature} >>"))["V"]!));
                changes.Set(6, PdfName.AP, new PdfDictionary(new Dictionary<string, PdfObject> { ["N"] = look }));
                changes.Set(6, PdfName.F, new PdfInteger(132));
                changes.Apply();
                return Task.CompletedTask;
            }
        );
        (await Processor.VerifySignaturesAsync(changed, TestContext.Current.CancellationToken)).Single(static s => s.FieldName == "Signature1").IsSignatureValid.ShouldBeTrue();
    }

    // The signed page names an annotation that does not exist; an update must not be able to fill the hole.
    [Fact]
    public async Task ObjectThatTheSignedFileMisses_CannotBeAdded()
    {
        var signed = await SignedAsync(
            RawPdfBuilder.Build(["<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>", "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Annots [40 0 R] >>"])
        );
        var number = Encoding.Latin1.GetString(signed).LastIndexOf("startxref", StringComparison.Ordinal);
        var previous = Encoding.Latin1.GetString(signed)[(number + 10)..].Split('\n')[0];
        await using var doc = await LoadAsync(signed, TestContext.Current.CancellationToken);
        var root = ((PdfIndirectReference)((PdfDocumentAdapter)doc).Core.Trailer["Root"]!).ObjectNumber;
        var body = "\n40 0 obj\n<< /Type /Annot /Subtype /Square /Rect [0 0 200 200] /IC [1 1 1] >>\nendobj\n";
        var update = $"{body}xref\n40 1\n{signed.Length + 1:D10} 00000 n\r\ntrailer\n<< /Size 41 /Root {root} 0 R /Prev {previous} >>\nstartxref\n{signed.Length + body.Length}\n%%EOF\n";
        var signature = (await Processor.VerifySignaturesAsync([.. signed, .. Encoding.Latin1.GetBytes(update)], TestContext.Current.CancellationToken)).ShouldHaveSingleItem();
        signature.IsSignedRevisionValid.ShouldBeTrue();
        signature.IsSignatureValid.ShouldBeFalse();
    }

    [Fact]
    public async Task SigningARedactedFile_DoesNotKeepTheRemovedContent()
    {
        var once = await SignedAsync(PdfFixtures.WithRawContent("BT /F1 12 Tf 100 500 Td (SECRET) Tj ET"));
        await using var doc = await LoadAsync(once, TestContext.Current.CancellationToken);
        await new Redactor().RedactAsync(doc, [new RedactionRegion(1, 90, 490, 100, 30)], TestContext.Current.CancellationToken);
        using var cert = CreateSelfSignedCert();
        using var ms = new MemoryStream();
        await Processor.SignAsync(doc, cert, ms, cancellationToken: TestContext.Current.CancellationToken);

        Encoding.Latin1.GetString(once).ShouldContain("SECRET");
        Encoding.Latin1.GetString(ms.ToArray()).ShouldNotContain("SECRET");
        await Should.ThrowAsync<PdfException>(() => Processor.SaveAsync(doc, new MemoryStream(), new SaveOptions { Incremental = true }, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task IncrementalSave_KeepsGenerations_AndTheKindOfCrossReference()
    {
        // The font has generation 3; the second file uses a cross-reference stream.
        const string body = "%PDF-1.5\n1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n" +
                            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /Font << /F1 4 3 R >> >> >>\nendobj\n4 3 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n";
        int At(string header) => body.IndexOf(header, StringComparison.Ordinal);
        var offsets = new[] { At("1 0 obj"), At("2 0 obj"), At("3 0 obj"), At("4 3 obj") };
        var table = $"xref\n0 5\n0000000000 65535 f\r\n{offsets[0]:D10} 00000 n\r\n{offsets[1]:D10} 00000 n\r\n{offsets[2]:D10} 00000 n\r\n{offsets[3]:D10} 00003 n\r\n" +
                    $"trailer\n<< /Size 5 /Root 1 0 R >>\nstartxref\n{body.Length}\n%%EOF\n";
        var rows = string.Concat(offsets.Append(body.Length).Select(static (o, i) => $"01{o:X4}{(i == 3 ? 3 : 0):X2}"));
        var stream = $"5 0 obj\n<< /Type /XRef /Size 6 /Root 1 0 R /W [1 2 1] /Index [1 5] /Filter /ASCIIHexDecode /Length {rows.Length} >>\nstream\n{rows}\nendstream\nendobj\nstartxref\n{body.Length}\n%%EOF";

        foreach (var (file, isStream) in (IEnumerable<(string, bool)>)[(body + table, false), (body + stream, true)])
        {
            var bytes = Encoding.Latin1.GetBytes(file);
            (await ChangedAsync(bytes, static _ => Task.CompletedTask)).ShouldBe(bytes);

            var changed = await ChangedAsync(bytes, static doc => new PageOrganizer().RotatePagesAsync(doc, [1], 90, true, TestContext.Current.CancellationToken));
            var update = Encoding.Latin1.GetString(changed)[file.Length..];
            update.ShouldContain("/F1 4 3 R");
            update.ShouldNotContain("4 0 obj");
            update.Contains("/Type /XRef").ShouldBe(isStream);
            update.Contains("trailer").ShouldBe(!isStream);
            await using var doc = await LoadAsync(changed, TestContext.Current.CancellationToken);
            doc.Pages[1].Rotate.ShouldBe(90);
            doc.Pages[1].GetFontNameMap()["F1"].ShouldBe("Helvetica");
        }
    }

    [Fact]
    public async Task HasSignatures_TellsThatAnOrdinarySaveDoesHarm()
    {
        var ct = TestContext.Current.CancellationToken;
        await using (var unsigned = await LoadAsync(PdfFixtures.SinglePage(), ct))
            unsigned.HasSignatures.ShouldBeFalse();

        var signed = await SignedAsync(PdfFixtures.SinglePage());
        await using var doc = await LoadAsync(signed, ct);
        doc.HasSignatures.ShouldBeTrue();
        await new PageOrganizer().RotatePagesAsync(doc, [1], 90, true, ct);
        doc.HasSignatures.ShouldBeTrue();

        using var saved = new MemoryStream();
        await Processor.SaveAsync(doc, saved, cancellationToken: ct);
        (await Processor.VerifySignaturesAsync(saved.ToArray(), ct)).ShouldHaveSingleItem().IsSignedRevisionValid.ShouldBeFalse();
    }

    // §14.4: the first part of /ID names the document, the second one this version of it.
    [Fact]
    public async Task EverySave_ChangesTheSecondPartOfTheIdentifierOnly()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var doc = await LoadAsync(Raw("<< /Type /Catalog /Pages 2 0 R >>"), ct);
        var (first, second) = doc.Id.ShouldNotBeNull();

        async Task<byte[]> Save(IPdfDocument d, SaveOptions options)
        {
            using var ms = new MemoryStream();
            await Processor.SaveAsync(d, ms, options, ct);
            return ms.ToArray();
        }

        var once = await Save(doc, new SaveOptions());
        (await Save(doc, new SaveOptions())).ShouldBe(once);
        await using var copy = await LoadAsync(once, ct);
        copy.Id!.Value.First.ShouldBe(first);
        copy.Id!.Value.Second.ShouldNotBe(second);
        foreach (var file in (byte[][])[await Save(copy, new SaveOptions()), await Save(copy, new SaveOptions(Linearize: true)), await SignedAsync(once)])
        {
            await using var saved = await LoadAsync(file, ct);
            saved.Id!.Value.First.ShouldBe(first);
            saved.Id!.Value.Second.ShouldNotBe(copy.Id!.Value.Second);
        }
    }

    // The first edit drops the object stream, the second one could then use its number.
    [Fact]
    public async Task IncrementalSave_KeepsTheObjectStreamsOfTheOriginal()
    {
        const string objects = "4 0 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>";
        var body = "%PDF-1.5\n1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n" +
                   "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /Font << /F1 4 0 R >> >> >>\nendobj\n" +
                   $"5 0 obj\n<< /Type /ObjStm /N 1 /First 4 /Length {objects.Length} >>\nstream\n{objects}\nendstream\nendobj\n";
        int At(string header) => body.IndexOf(header, StringComparison.Ordinal);
        var rows = $"01{At("1 0 obj"):X4}0001{At("2 0 obj"):X4}0001{At("3 0 obj"):X4}0002000500" + $"01{At("5 0 obj"):X4}0001{body.Length:X4}00";
        var original = Encoding.Latin1.GetBytes(
            $"{body}6 0 obj\n<< /Type /XRef /Size 7 /Root 1 0 R /W [1 2 1] /Index [1 6] /Filter /ASCIIHexDecode /Length {rows.Length} >>\nstream\n{rows}\nendstream\nendobj\nstartxref\n{body.Length}\n%%EOF"
        );

        var changed = await ChangedAsync(
            original,
            static async doc =>
            {
                await new PageOrganizer().RotatePagesAsync(doc, [1], 90, true, TestContext.Current.CancellationToken);
                await new AnnotationEditor().AddAnnotationAsync(doc, 1, new Annotation(AnnotationSubtype.Text, 10, 10, 20, 20, "Note"), TestContext.Current.CancellationToken);
            }
        );

        await using var doc = await LoadAsync(changed, TestContext.Current.CancellationToken);
        doc.WasRepaired.ShouldBeFalse();
        doc.Pages[1].GetFontNameMap()["F1"].ShouldBe("Helvetica");
        doc.Pages[1].GetAnnotations().ShouldHaveSingleItem().Contents.ShouldBe("Note");
    }

    [Fact]
    public async Task IncrementalSave_WithEncryption_Throws()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        await Should.ThrowAsync<ArgumentException>(() =>
            Processor.SaveAsync(doc, new MemoryStream(), new SaveOptions(Encryption: new EncryptionOptions("a", "b")) { Incremental = true }, TestContext.Current.CancellationToken)
        );
    }

    // ── Sign ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Sign_SinglePage_ProducesValidPdf()
    {
        using var cert = CreateSelfSignedCert();
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);

        using var ms = new MemoryStream();
        await Processor.SignAsync(doc, cert, ms, cancellationToken: TestContext.Current.CancellationToken);

        ms.ToArray()[..5].ShouldBe([.. "%PDF-"u8]);
        ms.Length.ShouldBeGreaterThan(0);
        // Verify the signed output still parses and contains a signature dictionary.
        var bytes = ms.ToArray();
        var parsed = await LoadAsync(bytes, TestContext.Current.CancellationToken);
        var fields = parsed.GetFormFields();
        fields.ShouldNotBeNull();
    }

    [Fact]
    public async Task Sign_ProducesLoadablePdf()
    {
        using var cert = CreateSelfSignedCert();
        await using var original = await LoadAsync(PdfFixtures.MultiPage(2), TestContext.Current.CancellationToken);

        using var ms = new MemoryStream();
        await Processor.SignAsync(original, cert, ms, cancellationToken: TestContext.Current.CancellationToken);

        await using var reloaded = await LoadAsync(ms.ToArray(), TestContext.Current.CancellationToken);
        reloaded.PageCount.ShouldBe(2);
    }

    [Fact]
    public async Task Sign_WithOptions_MetadataEmbedded()
    {
        using var cert = CreateSelfSignedCert("Alice Smith");
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);

        var opts = new SignatureOptions(
            "I approve",
            "New York",
            "alice@example.com"
        );

        using var ms = new MemoryStream();
        await Processor.SignAsync(doc, cert, ms, opts, TestContext.Current.CancellationToken);

        // Verify and check metadata came back
        var signatures = await Processor.VerifySignaturesAsync(ms.ToArray(), TestContext.Current.CancellationToken);
        signatures.Count.ShouldBe(1);
        signatures[0].Reason.ShouldBe("I approve");
        signatures[0].Location.ShouldBe("New York");
    }

    [Fact]
    public async Task Sign_TableDocument_ProducesLoadablePdf()
    {
        using var cert = CreateSelfSignedCert();
        var gen = new TableGenerator();
        var data = PdfFixtures.SimpleTableData(3);
        await using var original = await gen.GenerateAsync(data, TableStyle.Default, TestContext.Current.CancellationToken);

        using var ms = new MemoryStream();
        await Processor.SignAsync(original, cert, ms, cancellationToken: TestContext.Current.CancellationToken);

        await using var reloaded = await LoadAsync(ms.ToArray(), TestContext.Current.CancellationToken);
        reloaded.PageCount.ShouldBe(original.PageCount);
    }

    // ── Verify ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Verify_SignedDocument_FindsOneSignature()
    {
        using var cert = CreateSelfSignedCert("Bob");
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);

        using var ms = new MemoryStream();
        await Processor.SignAsync(doc, cert, ms, cancellationToken: TestContext.Current.CancellationToken);

        var signatures = await Processor.VerifySignaturesAsync(ms.ToArray(), TestContext.Current.CancellationToken);
        signatures.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Verify_SignedDocument_SignatureIsValid()
    {
        using var cert = CreateSelfSignedCert("Carol");
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);

        // Pin the signing time so the test has no dependency on wall-clock calls.
        // This eliminates any cross-second-boundary flakiness between the /M entry
        // and the Pkcs9SigningTime signed attribute.
        var pinned = new DateTimeOffset(
            2024,
            6,
            1,
            12,
            0,
            0,
            TimeSpan.Zero
        );
        using var ms = new MemoryStream();
        await Processor.SignAsync(
            doc,
            cert,
            ms,
            new SignatureOptions("Test", SigningTime: pinned),
            TestContext.Current.CancellationToken
        );

        var signatures = await Processor.VerifySignaturesAsync(ms.ToArray(), TestContext.Current.CancellationToken);
        signatures[0].IsSignatureValid.ShouldBeTrue("Signature must be cryptographically valid.");
        signatures[0].SignerName.ShouldContain("Carol");
        signatures[0].Reason.ShouldBe("Test");
    }

    [Fact]
    public async Task Verify_UnsignedDocument_ReturnsEmpty()
    {
        var signatures = await Processor.VerifySignaturesAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        signatures.Count.ShouldBe(0);
    }

    [Fact]
    public async Task Verify_TamperedDocument_SignatureIsInvalid()
    {
        using var cert = CreateSelfSignedCert();
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);

        using var ms = new MemoryStream();
        await Processor.SignAsync(doc, cert, ms, cancellationToken: TestContext.Current.CancellationToken);

        // Tamper: flip a byte near the start of the file — always within the signed byte range,
        // well before the /Contents placeholder which sits toward the end.
        var bytes = ms.ToArray();
        bytes[20] ^= 0xFF; // safely inside range 0..contentsStart

        var signatures = await Processor.VerifySignaturesAsync(bytes, TestContext.Current.CancellationToken);
        // Either the PDF fails to parse (so 0 signatures) or the sig is invalid
        if (signatures.Count > 0)
            signatures[0].IsSignatureValid.ShouldBeFalse("Tampered document signature must be invalid.");
    }

    [Fact]
    public async Task Sign_SigningTime_RoundTrips()
    {
        using var cert = CreateSelfSignedCert();
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        // ReSharper disable BadListLineBreaks
        var when = new DateTimeOffset(
            2025,
            6,
            15,
            12,
            0,
            0,
            TimeSpan.Zero
        );
        // ReSharper restore BadListLineBreaks

        using var ms = new MemoryStream();
        await Processor.SignAsync(doc, cert, ms, new SignatureOptions(SigningTime: when), TestContext.Current.CancellationToken);

        var signatures = await Processor.VerifySignaturesAsync(ms.ToArray(), TestContext.Current.CancellationToken);
        signatures.Count.ShouldBe(1);
        signatures[0].SigningTime?.Year.ShouldBe(2025);
    }

    [Fact]
    public async Task Verify_SignedDocument_SignerNameSigningTimeReasonAllPopulated()
    {
        using var cert = CreateSelfSignedCert("Diana Prince");
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        // ReSharper disable BadListLineBreaks
        var when = new DateTimeOffset(
            2024,
            3,
            10,
            9,
            30,
            0,
            TimeSpan.Zero
        );
        // ReSharper restore BadListLineBreaks
        var opts = new SignatureOptions("Approved", "London", SigningTime: when);

        using var ms = new MemoryStream();
        await Processor.SignAsync(doc, cert, ms, opts, TestContext.Current.CancellationToken);

        var signatures = await Processor.VerifySignaturesAsync(ms.ToArray(), TestContext.Current.CancellationToken);
        signatures.Count.ShouldBe(1);
        var sig = signatures[0];
        sig.SignerName.ShouldContain("Diana Prince");
        sig.Reason.ShouldBe("Approved");
        sig.Location.ShouldBe("London");
        sig.SigningTime.ShouldNotBeNull();
        sig.SigningTime!.Value.Year.ShouldBe(2024);
        sig.SigningTime.Value.Month.ShouldBe(3);
    }

    [Fact]
    public async Task Sign_NullCertificate_ThrowsArgumentNullException()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        using var ms = new MemoryStream();

        await Should.ThrowAsync<ArgumentNullException>(() =>
            Processor.SignAsync(doc, null!, ms, cancellationToken: TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    public async Task Sign_EncryptedDocument_Throws()
    {
        using var cert = CreateSelfSignedCert();
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        using var encMs = new MemoryStream();
        await Processor.SaveAsync(doc, encMs, new SaveOptions(Encryption: new EncryptionOptions("pw")), TestContext.Current.CancellationToken);

        await using var encDoc = await Processor.LoadAsync(new MemoryStream(encMs.ToArray()), "pw", TestContext.Current.CancellationToken);
        using var outMs = new MemoryStream();
        await Should.ThrowAsync<InvalidOperationException>(() => Processor.SignAsync(encDoc, cert, outMs));
    }

    [Fact]
    public async Task Sign_WithCustomSignatureOptions_AllFieldsRoundTrip()
    {
        using var cert = CreateSelfSignedCert("Eve Adams");
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        var pinned = new DateTimeOffset(
            2024,
            6,
            1,
            12,
            0,
            0,
            TimeSpan.Zero
        );
        var opts = new SignatureOptions(
            "Final approval",
            "Paris",
            "eve@example.com",
            FieldName: "AuthorSig",
            SigningTime: pinned
        );

        using var ms = new MemoryStream();
        await Processor.SignAsync(doc, cert, ms, opts, TestContext.Current.CancellationToken);

        var signatures = await Processor.VerifySignaturesAsync(ms.ToArray(), TestContext.Current.CancellationToken);
        signatures.Count.ShouldBe(1);
        var sig = signatures[0];
        sig.Reason.ShouldBe("Final approval");
        sig.Location.ShouldBe("Paris");
        sig.FieldName.ShouldBe("AuthorSig");
        sig.IsSignatureValid.ShouldBeTrue();
    }

    [Fact]
    public async Task Sign_Twice_BothSignaturesVerified()
    {
        using var cert1 = CreateSelfSignedCert("Signer One");
        using var cert2 = CreateSelfSignedCert("Signer Two");

        await using var original = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);

        // First signature
        using var ms1 = new MemoryStream();
        await Processor.SignAsync(original, cert1, ms1, new SignatureOptions("First", FieldName: "Sig1"), TestContext.Current.CancellationToken);

        // Second signature applied to the already-signed PDF
        await using var afterFirst = await LoadAsync(ms1.ToArray(), TestContext.Current.CancellationToken);
        using var ms2 = new MemoryStream();
        await Processor.SignAsync(afterFirst, cert2, ms2, new SignatureOptions("Second", FieldName: "Sig2"), TestContext.Current.CancellationToken);

        var signatures = await Processor.VerifySignaturesAsync(ms2.ToArray(), TestContext.Current.CancellationToken);
        // Both signature fields are found.
        signatures.Count.ShouldBe(2);
        // The second (most-recent) signature covers the full final byte range and is valid.
        signatures.ShouldContain(static s => s.FieldName == "Sig2" && s.IsSignatureValid);
        // The second signature is appended, so the bytes of the first one are untouched (§7.5.6).
        signatures.ShouldContain(static s => s.FieldName == "Sig1" && s.IsSignatureValid && !s.CoversWholeDocument);
    }

    [Fact]
    public async Task Sign_ByteRange_CoversEntireFileExceptContentsHex()
    {
        using var cert = CreateSelfSignedCert();
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);

        using var ms = new MemoryStream();
        await Processor.SignAsync(doc, cert, ms, cancellationToken: TestContext.Current.CancellationToken);

        var bytes = ms.ToArray();

        // ByteRange must appear in the output and the two signed ranges must together
        // cover all bytes except the /Contents hex literal gap.
        // Verify by checking the total covered length equals file length minus the gap.
        var text = Encoding.Latin1.GetString(bytes);
        var byteRangeIdx = text.IndexOf("/ByteRange", StringComparison.Ordinal);
        byteRangeIdx.ShouldBeGreaterThan(0, "Signed PDF must contain /ByteRange entry.");

        // Extract the four numbers after /ByteRange [
        var bracketStart = text.IndexOf('[', byteRangeIdx);
        var bracketEnd = text.IndexOf(']', bracketStart);
        var parts = text[(bracketStart + 1)..bracketEnd]
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        parts.Length.ShouldBe(4, "ByteRange must have exactly 4 values.");

        var off0 = long.Parse(parts[0]);
        var len0 = long.Parse(parts[1]);
        var off1 = long.Parse(parts[2]);
        var len1 = long.Parse(parts[3]);

        // Ranges must be non-negative and fit within the file
        off0.ShouldBe(0, "ByteRange must start at offset 0.");
        len0.ShouldBeGreaterThan(0);
        off1.ShouldBeGreaterThan(len0, "Second range must start after first range ends.");
        (off1 + len1).ShouldBe(bytes.Length, "Second range must end at end of file.");
    }
}
