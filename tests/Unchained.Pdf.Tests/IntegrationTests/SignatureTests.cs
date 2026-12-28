using Shouldly;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Core;
using Unchained.Pdf.Engine;
using Unchained.Pdf.Models;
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
