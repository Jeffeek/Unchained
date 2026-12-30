using Shouldly;
using System.Formats.Asn1;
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

    private static X509Certificate2 CreateSelfSignedCert(string cn = "Test Signer", X509Extension? more = null)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN={cn}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, false));
        if (more is not null)
            req.CertificateExtensions.Add(more);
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

    // A /ByteRange and /Contents for Seal to fill in.
    private static readonly string Gap = $"/ByteRange [0 0000000000 0000000000 0000000000] /Contents <{new string('0', 6000)}>";

    private static byte[] Seal(byte[] file, Func<byte[], byte[]> sign)
    {
        var text = Encoding.Latin1.GetString(file);
        var start = text.IndexOf("/Contents <", StringComparison.Ordinal) + 10;
        var end = start + 6002;
        text = text.Replace("[0 0000000000 0000000000 0000000000]", $"[0 {start:D10} {end:D10} {text.Length - end:D10}]");
        var signature = sign(Encoding.Latin1.GetBytes(text[..start] + text[end..]));
        return Encoding.Latin1.GetBytes(text[..(start + 1)] + Convert.ToHexString(signature).PadRight(6000, '0') + text[(end - 1)..]);
    }

    private static byte[] Cms(byte[] data)
    {
        var cms = new SignedCms(new ContentInfo(data), true);
        using var cert = CreateSelfSignedCert();
        cms.ComputeSignature(new CmsSigner(cert) { DigestAlgorithm = new Oid(Sha256) });
        return cms.Encode();
    }

    // The page has number 3 and the form 4. With a permission the file is certified (§12.8.2.2), which the library itself cannot do.
    private static byte[] Certified(int permission) => Seal(
        Raw(
            WithForm("4 0 R"),
            "<< /Fields [5 0 R] /SigFlags 3 >>",
            "<< /FT /Sig /T (Author) /V 6 0 R /Type /Annot /Subtype /Widget /Rect [0 0 0 0] >>",
            $"<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /adbe.pkcs7.detached {Gap} /Reference [<< /TransformMethod /DocMDP /TransformParams << /Type /TransformParams /P {permission} /V /1.2 >> >>] >>"
        ),
        Cms
    );

    // ── Document time-stamps (ETSI EN 319 142-1 §5.4.3) ───────────────────────

    private const string Sha256 = "2.16.840.1.101.3.4.2.1";

    // RFC 3161 §2.4.2: a SignedData over TSTInfo, by a certificate that is only for time-stamping.
    private static byte[] TimeStampToken(byte[] data, DateTimeOffset time)
    {
        var info = new AsnWriter(AsnEncodingRules.DER);
        using (info.PushSequence())
        {
            info.WriteInteger(1);
            info.WriteObjectIdentifier("1.2.3.4");
            using (info.PushSequence())
            {
                using (info.PushSequence())
                    info.WriteObjectIdentifier(Sha256);
                info.WriteOctetString(SHA256.HashData(data));
            }

            info.WriteInteger(1);
            info.WriteGeneralizedTime(time, true);
        }

        using var cert = CreateSelfSignedCert("Test TSA", new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.8")], true));
        var signer = new CmsSigner(cert) { DigestAlgorithm = new Oid(Sha256) };
        // RFC 5816: SigningCertificateV2 with the SHA-256 hash of the certificate.
        var attribute = new AsnWriter(AsnEncodingRules.DER);
        using (attribute.PushSequence())
        using (attribute.PushSequence())
        using (attribute.PushSequence())
            attribute.WriteOctetString(SHA256.HashData(cert.RawData));
        _ = signer.SignedAttributes.Add(new AsnEncodedData(new Oid("1.2.840.113549.1.9.16.2.47"), attribute.Encode()));

        var cms = new SignedCms(new ContentInfo(new Oid("1.2.840.113549.1.9.16.1.4"), info.Encode()), false);
        cms.ComputeSignature(signer);
        return cms.Encode();
    }

    [
        Theory,
        InlineData("valid"),
        InlineData("changed byte"),
        InlineData("other data"),
        InlineData("broken token signature")
    ]
    public async Task DocumentTimeStamp_IsVerifiedByItsToken(string kind)
    {
        // Taken here, not in a static field: the token is only accepted when its time lies within the validity of the certificate, which starts a minute ago.
        var stampTime = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var file = Seal(
            Raw(
                WithForm("4 0 R"),
                "<< /Fields [5 0 R] /SigFlags 3 >>",
                "<< /FT /Sig /T (Time) /V 6 0 R /Type /Annot /Subtype /Widget /Rect [0 0 0 0] >>",
                $"<< /Type /DocTimeStamp /Filter /Adobe.PPKLite /SubFilter /ETSI.RFC3161 {Gap} >>"
            ),
            data =>
            {
                var token = TimeStampToken(kind == "other data" ? "other"u8.ToArray() : data, stampTime);
                if (kind == "broken token signature")
                    token[^1] ^= 1;
                return token;
            }
        );
        if (kind == "changed byte")
            file[Encoding.Latin1.GetString(file).IndexOf("200 200", StringComparison.Ordinal)] = (byte)'3';

        var signature = (await Processor.VerifySignaturesAsync(file, TestContext.Current.CancellationToken)).ShouldHaveSingleItem();

        signature.IsSignatureValid.ShouldBe(kind == "valid", signature.ValidationError);
        signature.IsSignedRevisionValid.ShouldBe(kind == "valid");
        signature.CoversWholeDocument.ShouldBeTrue();
        if (kind != "valid")
            return;

        signature.SignerName.ShouldBe("Test TSA");
        signature.SigningTime.ShouldBe(stampTime);
        signature.Certificate.ShouldNotBeNull();
    }

    // ── Form filling under a certification (§12.8.2.2, Table 254) ─────────────

    private static string TextField(string name, int look, string value = "old", string more = "") =>
        $"<< /FT /Tx /T ({name}) /V ({value}) /Type /Annot /Subtype /Widget /Rect [10 10 100 30] /AP << /N {look} 0 R >> {more}>>";

    private static string Look(string content = "0 g", string more = "") => $"<< /Type /XObject /Subtype /Form /BBox [0 0 90 20] {more}/Length {content.Length} >>\nstream\n{content}\nendstream";

    private const string FormDictionary = "<< /Fields [5 0 R 8 0 R 10 0 R 11 0 R 12 0 R 14 0 R 15 0 R 16 0 R 21 0 R] /SigFlags 3 >>";

    private const string AuthorField = "<< /FT /Sig /T (Author) /V 6 0 R /Lock 7 0 R /Type /Annot /Subtype /Widget /Rect [0 0 0 0] >>";

    private const string Widgets = "5 0 R 8 0 R 10 0 R 11 0 R 12 0 R 14 0 R 15 0 R 16 0 R 21 0 R";

    // A square with a popup, a link, and squares that show what the page and the twin fields show.
    private const string Notes = "24 0 R 26 0 R 27 0 R 28 0 R 29 0 R";

    // The page of the signed form lists the widgets and then the other annotations.
    private static string FormPage(string annotations = Notes, string more = "") =>
        $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 9 0 R /Annots [{Widgets} {annotations}] {more}>>";

    private const string IndirectPage = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 9 0 R /Annots 31 0 R >>";

    private static string Annot(string subtype, string more = "", string rect = "50 50 60 60") => $"<< /Type /Annot /Subtype /{subtype} /Rect [{rect}] {more}>>";

    private const string UriAction = "/A << /S /URI /URI (http://example.com) >> ";

    // A signed form; a permission above 0 makes the signature a certification.
    private static byte[] SignedForm(int permission, string lockEntries = "/Action /Include /Fields [(lockedA)]", Func<byte[], byte[]>? sign = null, bool hasIndirectAnnots = false)
    {
        var certification = permission == 0 ? string.Empty : $"<< /TransformMethod /DocMDP /TransformParams << /P {permission} >> >> ";
        return Seal(
            RawPdfBuilder.Build(
                [
                    "<< /Type /Catalog /Pages 2 0 R /AcroForm 4 0 R >>",
                    "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                    hasIndirectAnnots ? IndirectPage : FormPage(),
                    FormDictionary,
                    AuthorField,
                    $"<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /adbe.pkcs7.detached /Reference [{certification}<< /TransformMethod /FieldMDP /TransformParams << /Action /Include /Fields [(lockedB)] >> >>] {Gap} >>",
                    $"<< /Type /SigFieldLock {lockEntries} >>",
                    TextField("name", 17),
                    Look(), // the content of the page, which "paged" shows too
                    TextField("paged", 9),
                    TextField("twinA", 13),
                    TextField("twinB", 13),
                    Look(),
                    TextField("readonly", 18, more: "/Ff 1 "),
                    TextField("lockedA", 19),
                    TextField("lockedB", 20),
                    Look(more: "/Back 1 0 R "), Look(), Look(), Look(),
                    "<< /FT /Btn /T (agree) /V /Off /AS /Off /Type /Annot /Subtype /Widget /Rect [10 40 30 60] /AP << /N << /Yes 22 0 R /Off 23 0 R >> >> >>",
                    Look(), Look(),
                    Annot("Square", "/AP << /N 25 0 R >> /Popup 26 0 R "), // 24
                    Look(),
                    Annot("Popup", "/Parent 24 0 R "),
                    Annot("Link", UriAction + "/AP << /N 30 0 R >> "),
                    Annot("Square", "/AP << /N 9 0 R >> "),
                    Annot("Square", "/AP << /N 13 0 R >> "),
                    Look(), // 30
                    .. hasIndirectAnnots ? [$"[{Widgets} {Notes}]"] : Array.Empty<string>() // 31
                ]
            ),
            sign ?? Cms
        );
    }

    // Replaces, adds or (with an empty value) frees objects in an update behind the file.
    private static byte[] Appended(byte[] file, params (int Number, string Value)[] objects)
    {
        var text = Encoding.Latin1.GetString(file);
        var previous = text[(text.LastIndexOf("startxref", StringComparison.Ordinal) + 9)..].Trim().Split('\n')[0].Trim();
        var body = new StringBuilder("\n");
        var table = new StringBuilder("xref\n");
        foreach (var (number, value) in objects)
        {
            _ = table.Append(value.Length == 0 ? $"{number} 1\n0000000000 00001 f\r\n" : $"{number} 1\n{file.Length + body.Length:D10} 00000 n\r\n");
            if (value.Length > 0)
                _ = body.Append($"{number} 0 obj\n{value}\nendobj\n");
        }

        return [.. file, .. Encoding.Latin1.GetBytes($"{body}{table}trailer\n<< /Size 99 /Root 1 0 R /Prev {previous} >>\nstartxref\n{file.Length + body.Length}\n%%EOF\n")];
    }

    [
        Theory,
        InlineData("value", 2, true),
        InlineData("value", 3, true),
        InlineData("value", 1, false),
        InlineData("value", 0, false),
        InlineData("new appearance", 2, true),
        InlineData("appearance in place", 2, true),
        InlineData("need appearances", 2, true),
        InlineData("need appearances", 0, false),
        InlineData("appearance of an untouched field", 2, false),
        InlineData("appearance shared with a field", 2, false),
        InlineData("appearance shared with the page", 2, false),
        InlineData("page content", 2, false),
        InlineData("page that an appearance refers back to", 2, false),
        InlineData("read only", 2, false),
        InlineData("locked by the signature field", 2, false),
        InlineData("locked by FieldMDP", 2, false),
        InlineData("rectangle", 2, false),
        InlineData("action", 2, false),
        InlineData("flags", 2, false),
        InlineData("name", 2, false),
        InlineData("characteristics", 2, false),
        InlineData("default appearance", 2, false),
        InlineData("new field", 2, false),
        InlineData("removed field", 2, false),
        InlineData("signature field", 2, false),
        InlineData("freed old appearance", 2, true),
        InlineData("freed old appearance", 1, false),
        InlineData("freed appearance that a field shows", 2, false),
        InlineData("freed appearance of an untouched field", 2, false),
        InlineData("freed page content", 3, false),
        InlineData("freed widget", 3, false),
        InlineData("new annotation", 3, true),
        InlineData("new annotation", 2, false),
        InlineData("changed annotation", 3, true),
        InlineData("changed annotation", 2, false),
        InlineData("changed annotation appearance", 3, true),
        InlineData("changed annotation appearance", 2, false),
        InlineData("changed popup", 3, true),
        InlineData("changed popup", 2, false),
        InlineData("removed annotation", 3, true),
        InlineData("removed annotation", 2, false),
        InlineData("freed annotation", 3, true),
        InlineData("freed annotation", 2, false),
        InlineData("freed annotation that stays listed", 3, false),
        InlineData("removed link", 3, true),
        InlineData("removed link", 2, false),
        InlineData("freed link", 3, true),
        InlineData("appearance of a link changed", 3, false),
        InlineData("new widget", 3, false),
        InlineData("removed widget", 3, false),
        InlineData("rectangle", 3, false),
        InlineData("widget into annotation", 3, false),
        InlineData("annotation into widget", 3, false),
        InlineData("new link with an action", 3, false),
        InlineData("new annotation with scripts", 3, false),
        InlineData("changed link", 3, false),
        InlineData("new action", 3, false),
        InlineData("page that an appearance refers back to", 3, false),
        InlineData("page content", 3, false),
        InlineData("appearance shared with a field", 3, false),
        InlineData("read only", 3, false),
        InlineData("locked by the signature field", 3, false),
        InlineData("locked by FieldMDP", 3, false)
    ]
    public async Task UpdateOfACertifiedForm_MayOnlyFillIt(string kind, int permission, bool isAllowed)
    {
        var signed = SignedForm(permission);
        (await Processor.VerifySignaturesAsync(signed, TestContext.Current.CancellationToken)).ShouldHaveSingleItem().IsSignatureValid.ShouldBeTrue();
        var filled = TextField("name", 17, "new");
        (int, string)[] update = kind switch
        {
            "value" => [(8, filled)],
            "new appearance" => [(8, TextField("name", 50, "new")), (50, Look("1 g"))],
            "appearance in place" => [(8, filled), (17, Look("1 g"))],
            "need appearances" => [(8, filled), (4, FormDictionary.Replace("/SigFlags 3", "/SigFlags 3 /NeedAppearances true"))],
            "appearance of an untouched field" => [(17, Look("1 g"))],
            "appearance shared with a field" => [(11, TextField("twinA", 13, "new")), (13, Look("1 g"))],
            "appearance shared with the page" => [(10, TextField("paged", 9, "new")), (9, Look("1 g"))],
            "page content" => [(9, Look("1 g"))],
            "page that an appearance refers back to" => [(8, filled), (3, FormPage(more: "/Rotate 90 "))],
            "freed old appearance" => [(8, TextField("name", 50, "new")), (50, Look("1 g")), (17, "")],
            "freed appearance that a field shows" => [(11, TextField("twinA", 50, "new")), (50, Look("1 g")), (13, "")],
            "freed appearance of an untouched field" => [(8, filled), (18, "")],
            "freed page content" => [(9, "")],
            "freed widget" => [(8, "")],
            "new annotation" => [(3, FormPage($"{Notes} 50 0 R")), (50, Annot("Square"))],
            "changed annotation" => [(24, Annot("Square", "/AP << /N 25 0 R >> /Popup 26 0 R ", "0 0 99 99"))],
            "changed annotation appearance" => [(25, Look("1 g"))],
            "changed popup" => [(26, Annot("Popup", "/Parent 24 0 R /Open true "))],
            "removed annotation" => [(3, FormPage("27 0 R 28 0 R 29 0 R"))],
            "freed annotation" => [(3, FormPage("27 0 R 28 0 R 29 0 R")), (24, ""), (25, ""), (26, "")],
            "freed annotation that stays listed" => [(24, "")],
            "removed link" => [(3, FormPage("24 0 R 26 0 R 28 0 R 29 0 R"))],
            "freed link" => [(3, FormPage("24 0 R 26 0 R 28 0 R 29 0 R")), (27, ""), (30, "")],
            "appearance of a link changed" => [(30, Look("1 g"))],
            "new widget" => [(3, FormPage($"{Notes} 50 0 R")), (50, TextField("added", 17))],
            "removed widget" => [(3, FormPage().Replace("[5 0 R ", "["))],
            "widget into annotation" => [(8, Annot("Square"))],
            "annotation into widget" => [(24, TextField("added", 25))],
            "new link with an action" => [(3, FormPage($"{Notes} 50 0 R")), (50, Annot("Link", UriAction))],
            "new annotation with scripts" => [(3, FormPage($"{Notes} 50 0 R")), (50, Annot("RichMedia"))],
            "changed link" => [(27, Annot("Link", UriAction, "0 0 200 200"))],
            "new action" => [(24, Annot("Square", "/AP << /N 25 0 R >> /Popup 26 0 R /AA << /E << /S /JavaScript /JS (x) >> >> "))],
            "read only" => [(14, TextField("readonly", 18, "new", "/Ff 1 "))],
            "locked by the signature field" => [(15, TextField("lockedA", 19, "new"))],
            "locked by FieldMDP" => [(16, TextField("lockedB", 20, "new"))],
            "rectangle" => [(8, filled.Replace("[10 10 100 30]", "[0 0 200 200]"))],
            "action" => [(8, TextField("name", 17, "new", "/A << /S /URI /URI (http://example.com) >> "))],
            "flags" => [(8, TextField("name", 17, "new", "/Ff 2 "))],
            "name" => [(8, filled.Replace("(name)", "(other)"))],
            "characteristics" => [(8, TextField("name", 17, "new", "/MK << /BG [1 0 0] >> "))],
            "default appearance" => [(8, TextField("name", 17, "new", "/DA (/Helv 40 Tf) "))],
            "new field" => [(4, FormDictionary.Replace("21 0 R]", "21 0 R 50 0 R]")), (50, TextField("added", 17))],
            "removed field" => [(4, FormDictionary.Replace("8 0 R ", string.Empty))],
            _ => [(5, AuthorField.Replace("/Rect [0 0 0 0]", "/Rect [0 0 0 0] /M (D:20250101)"))]
        };

        var signature = (await Processor.VerifySignaturesAsync(Appended(signed, update), TestContext.Current.CancellationToken))[0];

        signature.IsSignedRevisionValid.ShouldBeTrue();
        signature.IsSignatureValid.ShouldBe(isAllowed);
    }

    // A /Annots array in an object of its own is judged like one in the page, and may move there and back.
    [
        Theory,
        InlineData("added in the array", 3, true),
        InlineData("added in the array", 2, false),
        InlineData("made direct", 2, true),
        InlineData("made direct with an addition", 3, true),
        InlineData("action added in the array", 3, false)
    ]
    public async Task UpdateOfIndirectAnnotations_IsJudgedLikeDirectOnes(string kind, int permission, bool isAllowed)
    {
        (int, string)[] update = kind switch
        {
            "added in the array" => [(31, $"[{Widgets} {Notes} 50 0 R]"), (50, Annot("Square"))],
            "made direct" => [(3, FormPage())],
            "made direct with an addition" => [(3, FormPage($"{Notes} 50 0 R")), (50, Annot("Square"))],
            _ => [(31, $"[{Widgets} {Notes} 50 0 R]"), (50, Annot("Link", UriAction))]
        };

        var file = Appended(SignedForm(permission, hasIndirectAnnots: true), update);
        var signature = (await Processor.VerifySignaturesAsync(file, TestContext.Current.CancellationToken)).ShouldHaveSingleItem();

        signature.IsSignedRevisionValid.ShouldBeTrue();
        signature.IsSignatureValid.ShouldBe(isAllowed);
    }

    // What the signed file lists in /Annots is not trusted to be an annotation, or the list to be only that.
    [
        Theory,
        InlineData("the catalog listed as an annotation"),
        InlineData("the list of pages used as /Annots"),
        InlineData("a child field listed as an annotation"),
        InlineData("resources listed as an annotation")
    ]
    public async Task UpdateOfWhatOnlyLooksLikeAnAnnotation_IsReported(string kind)
    {
        const string catalog = "<< /Type /Catalog /Pages 2 0 R /AcroForm 4 0 R >>";
        const string child = "<< /Parent 8 0 R /T (child) /Subtype /Square /Rect [0 0 9 9] /V (old) >>";
        const string properties = "<< /Subtype /Square /Rect [0 0 9 9] >>";
        var annotations = kind switch
        {
            "the catalog listed as an annotation" => "[1 0 R]",
            "the list of pages used as /Annots" => "7 0 R",
            "a child field listed as an annotation" => "[9 0 R]",
            _ => "[10 0 R]"
        };
        var signed = Seal(
            RawPdfBuilder.Build(
                [
                    catalog,
                    "<< /Type /Pages /Kids 7 0 R /Count 1 >>",
                    $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /Properties << /P0 10 0 R >> >> /Annots {annotations} >>",
                    "<< /Fields [5 0 R 8 0 R] /SigFlags 3 >>",
                    "<< /FT /Sig /T (Author) /V 6 0 R /Type /Annot /Subtype /Widget /Rect [0 0 0 0] >>",
                    $"<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /adbe.pkcs7.detached /Reference [<< /TransformMethod /DocMDP /TransformParams << /P 3 >> >>] {Gap} >>",
                    "[3 0 R]",
                    "<< /FT /Tx /T (parent) /Ff 1 /Kids [9 0 R] >>",
                    child,
                    properties
                ]
            ),
            Cms
        );
        (int, string)[] update = kind switch
        {
            "the catalog listed as an annotation" => [(1, catalog.Replace(">>", "/PageMode /FullScreen >>"))],
            "the list of pages used as /Annots" => [(7, "[3 0 R 50 0 R]"), (50, "<< /Subtype /Square /Rect [0 0 9 9] /Parent 2 0 R /MediaBox [0 0 9 9] >>")],
            "a child field listed as an annotation" => [(9, child.Replace("(old)", "(new)"))],
            _ => [(10, properties.Replace("[0 0 9 9]", "[0 0 99 99]"))]
        };
        (await Processor.VerifySignaturesAsync(signed, TestContext.Current.CancellationToken)).ShouldHaveSingleItem().IsSignatureValid.ShouldBeTrue();

        var signature = (await Processor.VerifySignaturesAsync(Appended(signed, update), TestContext.Current.CancellationToken)).ShouldHaveSingleItem();

        signature.IsSignedRevisionValid.ShouldBeTrue();
        signature.IsSignatureValid.ShouldBeFalse();
    }

    // Table 254: only /P 3 permits annotation changes, here made with the library itself.
    [
        Theory,
        InlineData("add", 3, true),
        InlineData("update", 3, true),
        InlineData("remove", 3, true),
        InlineData("add", 2, false),
        InlineData("update", 2, false),
        InlineData("remove", 2, false),
        InlineData("add", 0, false)
    ]
    public async Task EditingAnnotationsOfACertifiedForm_NeedsPermission3(string edit, int permission, bool isAllowed)
    {
        var square = new Annotation(AnnotationSubtype.Square, 10, 100, 50, 50, "x");
        var signed = SignedForm(permission);
        var changed = await ChangedAsync(
            signed,
            doc => edit switch
            {
                "add" => new AnnotationEditor().AddAnnotationAsync(doc, 1, square, TestContext.Current.CancellationToken),
                // The square with the popup follows the nine widgets.
                "update" => new AnnotationEditor().UpdateAnnotationAsync(doc, 1, 9, square, TestContext.Current.CancellationToken),
                _ => new AnnotationEditor().RemoveAnnotationAsync(doc, 1, 9, TestContext.Current.CancellationToken)
            }
        );

        changed.Length.ShouldBeGreaterThan(signed.Length);
        var signature = (await Processor.VerifySignaturesAsync(changed, TestContext.Current.CancellationToken)).ShouldHaveSingleItem();
        signature.IsSignedRevisionValid.ShouldBeTrue();
        signature.IsSignatureValid.ShouldBe(isAllowed);
    }

    // The /P that counts is the one that the certification signed: an update before the second signature cannot widen it.
    [
        Theory,
        InlineData(3, 3, true),
        InlineData(2, 2, false),
        InlineData(2, 3, false),
        InlineData(3, 2, true)
    ]
    public async Task LaterSignature_IsJudgedByThePermissionAsSigned(int permission, int rewritten, bool isAllowed)
    {
        var signed = SignedForm(permission);
        if (rewritten != permission)
        {
            var value = System.Text.RegularExpressions.Regex.Match(Encoding.Latin1.GetString(signed), @"\n6 0 obj\r?\n(.*?)\r?\nendobj", System.Text.RegularExpressions.RegexOptions.Singleline).Groups[1].Value;
            signed = Appended(signed, (6, value.Replace($"/P {permission}", $"/P {rewritten}")));
        }

        var twice = await SignedAsync(signed);
        var changed = Appended(twice, (3, FormPage($"{Notes} 50 0 R")), (50, Annot("Square")));

        var signatures = await Processor.VerifySignaturesAsync(changed, TestContext.Current.CancellationToken);

        signatures.Count.ShouldBe(2);
        signatures.ShouldAllBe(static s => s.IsSignedRevisionValid);
        signatures[1].IsSignatureValid.ShouldBe(isAllowed);
    }

    [Fact]
    public async Task CertificationThatDoesNotVerify_GrantsNothing()
    {
        var signed = await SignedAsync(SignedForm(2, sign: static _ => Cms("other"u8.ToArray())));
        var changed = await ChangedAsync(
            signed,
            static doc => new FormFiller().FillAsync(doc, new Dictionary<string, string> { ["name"] = "Jane" }, TestContext.Current.CancellationToken)
        );

        var signatures = await Processor.VerifySignaturesAsync(changed, TestContext.Current.CancellationToken);

        signatures.Select(static s => (s.IsSignedRevisionValid, s.IsSignatureValid)).ShouldBe([(false, false), (true, false)]);
    }

    // Table 233.
    [
        Theory,
        InlineData("/Action /All", "name", false),
        InlineData("/Action /Exclude /Fields [(name)]", "name", true),
        InlineData("/Action /Exclude /Fields [(name)]", "twinA", false),
        InlineData("/Action /Include /Fields [(twinA)]", "name", true),
        InlineData("/Action /Include /Fields [(twinA)]", "twinA", false)
    ]
    public async Task LockOfASignedField_DecidesWhatMayBeFilled(string lockEntries, string field, bool isAllowed)
    {
        var (number, look) = field == "name" ? (8, 17) : (11, 13);

        var file = Appended(SignedForm(2, lockEntries), (number, TextField(field, look, "new")));
        var signature = (await Processor.VerifySignaturesAsync(file, TestContext.Current.CancellationToken)).ShouldHaveSingleItem();

        signature.IsSignedRevisionValid.ShouldBeTrue();
        signature.IsSignatureValid.ShouldBe(isAllowed);
    }

    // The certification holds for the whole file, so filling also keeps the approval signature that follows it.
    [
        Theory,
        InlineData(2, false, true),
        InlineData(2, true, true),
        InlineData(3, false, true),
        InlineData(0, false, false),
        InlineData(0, true, false)
    ]
    public async Task FillingASignedForm_IsJudgedByTheCertification(int permission, bool isSignedAgain, bool isAllowed)
    {
        var signed = SignedForm(permission);
        if (isSignedAgain)
            signed = await SignedAsync(signed);

        var changed = await ChangedAsync(
            signed,
            static doc => new FormFiller().FillAsync(doc, new Dictionary<string, string> { ["name"] = "Jane", ["agree"] = "Yes" }, TestContext.Current.CancellationToken)
        );

        changed.Length.ShouldBeGreaterThan(signed.Length);
        var signatures = await Processor.VerifySignaturesAsync(changed, TestContext.Current.CancellationToken);
        signatures.Count.ShouldBe(isSignedAgain ? 2 : 1);
        signatures.ShouldAllBe(static s => s.IsSignedRevisionValid);
        signatures.Select(static s => s.IsSignatureValid).Distinct().ShouldHaveSingleItem().ShouldBe(isAllowed);
    }

    [
        Theory,
        InlineData(1, "name"), // certified as final (§12.8.2.2)
        InlineData(2, "lockedA"), // the /Lock of the signature field (§12.7.4.5)
        InlineData(2, "lockedB"), // FieldMDP (§12.8.2.4)
        InlineData(0, "lockedA"),
        InlineData(0, "lockedB")
    ]
    public async Task FillingALockedField_ThrowsAndChangesNothing(int permission, string field)
    {
        await using var doc = await LoadAsync(SignedForm(permission), TestContext.Current.CancellationToken);

        var error = await Should.ThrowAsync<PdfException>(
            () => new FormFiller().FillAsync(doc, new Dictionary<string, string> { ["paged"] = "new", [field] = "new" }, TestContext.Current.CancellationToken)
        );

        error.Message.ShouldContain(permission == 1 ? "final" : field);
        doc.GetFormFields().Where(f => f.Name == "paged" || f.Name == field).ShouldAllBe(static f => f.Value != "new");
    }

    [Fact]
    public async Task FillingAPreparedForm_WorksUntilItIsSigned()
    {
        // The same form, but nobody has signed its signature field yet: its /Lock does not count (§12.7.4.5).
        var form = Encoding.Latin1.GetString(SignedForm(1)).Replace("/V 6 0 R", "/W 6 0 R", StringComparison.Ordinal);
        await using var doc = await LoadAsync(Encoding.Latin1.GetBytes(form), TestContext.Current.CancellationToken);

        await new FormFiller().FillAsync(doc, new Dictionary<string, string> { ["lockedA"] = "new" }, TestContext.Current.CancellationToken);

        doc.GetFormFields().Single(static f => f.Name == "lockedA").Value.ShouldBe("new");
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
