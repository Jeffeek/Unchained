using Shouldly;
using Unchained.Pdf.Core;
using Unchained.Pdf.Engine;
using Unchained.Pdf.Models;
using Unchained.Pdf.Tests.Shared;
using Xunit;

namespace Unchained.Pdf.Tests.IntegrationTests;

/// <summary>
///     Tests for M8 encryption: AES-256 write, password-protected read, round-trips.
/// </summary>
public sealed class EncryptionTests : PdfTestBase
{
    // ── Appended updates (ISO 32000-1 §7.5.6, §7.6) ───────────────────────────

    [
        Theory,
        InlineData(PdfEncryptionAlgorithm.Rc4_128),
        InlineData(PdfEncryptionAlgorithm.Aes128),
        InlineData(PdfEncryptionAlgorithm.Aes256)
    ]
    public async Task IncrementalSave_KeepsTheEncryption(PdfEncryptionAlgorithm algorithm)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var plain = await LoadAsync(PdfFixtures.WithTextContent("First"), ct);
        using var file = new MemoryStream();
        await Processor.SaveAsync(plain, file, new SaveOptions(Encryption: new EncryptionOptions("user", "owner", algorithm)), ct);
        var original = file.ToArray();

        // Two edits, because the first one drops /Encrypt and frees its number.
        await using var doc = await Processor.LoadAsync(new MemoryStream(original), "user", ct);
        var editor = new AnnotationEditor();
        await editor.AddAnnotationAsync(doc, 1, new Annotation(AnnotationSubtype.Text, 10, 10, 20, 20, "Note one"), ct);
        await editor.AddAnnotationAsync(doc, 1, new Annotation(AnnotationSubtype.Text, 40, 10, 20, 20, "Note two"), ct);
        using var saved = new MemoryStream();
        await Processor.SaveAsync(doc, saved, new SaveOptions { Incremental = true }, ct);
        var updated = saved.ToArray();

        updated.AsSpan(0, original.Length).SequenceEqual(original).ShouldBeTrue();
        System.Text.Encoding.Latin1.GetString(updated).ShouldNotContain("Note");
        await Should.ThrowAsync<PdfEncryptedException>(() => Processor.LoadAsync(new MemoryStream(updated), "wrong", ct));
        foreach (var password in (string[])["user", "owner"])
        {
            await using var copy = await Processor.LoadAsync(new MemoryStream(updated), password, ct);
            copy.WasRepaired.ShouldBeFalse();
            copy.CryptoAlgorithm.ShouldBe(algorithm);
            copy.Pages[1].ExtractText().ShouldContain("First");
            copy.Pages[1].GetAnnotations().Select(static a => a.Contents).ShouldBe(["Note one", "Note two"]);
        }
    }

    [Fact]
    public async Task IncrementalSave_OfARedactedEncryptedFile_Throws()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var plain = await LoadAsync(PdfFixtures.WithRawContent("BT /F1 12 Tf 100 500 Td (SECRET) Tj ET"), ct);
        using var file = new MemoryStream();
        await Processor.SaveAsync(plain, file, new SaveOptions(Encryption: new EncryptionOptions("user")), ct);
        await using var doc = await Processor.LoadAsync(new MemoryStream(file.ToArray()), "user", ct);
        await new Redactor().RedactAsync(doc, [new RedactionRegion(1, 90, 490, 100, 30)], ct);
        await Should.ThrowAsync<PdfException>(() => Processor.SaveAsync(doc, new MemoryStream(), new SaveOptions { Incremental = true }, ct));
    }

    // ── Encryption round-trips ────────────────────────────────────────────────

    [Fact]
    public async Task Encrypt_WithUserPassword_RoundTripRestoresPageCount()
    {
        await using var original = await LoadAsync(PdfFixtures.MultiPage(3), TestContext.Current.CancellationToken);
        var encOpts = new SaveOptions(Encryption: new EncryptionOptions("secret"));

        using var ms = new MemoryStream();
        await Processor.SaveAsync(original, ms, encOpts, TestContext.Current.CancellationToken);

        var bytes = ms.ToArray();
        await using var reopened = await Processor.LoadAsync(new MemoryStream(bytes), "secret", TestContext.Current.CancellationToken);
        reopened.PageCount.ShouldBe(3);
    }

    [Fact]
    public async Task Encrypt_EmptyPassword_CanBeOpenedWithoutPassword()
    {
        await using var original = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        var encOpts = new SaveOptions(Encryption: new EncryptionOptions(string.Empty));

        using var ms = new MemoryStream();
        await Processor.SaveAsync(original, ms, encOpts, TestContext.Current.CancellationToken);

        // An empty user password means anyone can open it (but it is still encrypted).
        var bytes = ms.ToArray();
        await using var reopened = await Processor.LoadAsync(new MemoryStream(bytes), string.Empty, TestContext.Current.CancellationToken);
        reopened.PageCount.ShouldBe(1);
    }

    [Fact]
    public async Task Encrypt_IsEncrypted_TrueAfterRoundTrip()
    {
        await using var original = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        var encOpts = new SaveOptions(Encryption: new EncryptionOptions("test123"));

        using var ms = new MemoryStream();
        await Processor.SaveAsync(original, ms, encOpts, TestContext.Current.CancellationToken);

        var bytes = ms.ToArray();
        await using var reopened = await Processor.LoadAsync(new MemoryStream(bytes), "test123", TestContext.Current.CancellationToken);
        reopened.IsEncrypted.ShouldBeTrue();
    }

    [Fact]
    public async Task Encrypt_UnencryptedDocument_IsEncryptedFalse()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        doc.IsEncrypted.ShouldBeFalse();
    }

    [Fact]
    public async Task Encrypt_TextSurvivesRoundTrip()
    {
        const string content = "Hello encrypted world";
        await using var original = await LoadAsync(PdfFixtures.WithTextContent(content), TestContext.Current.CancellationToken);
        var encOpts = new SaveOptions(Encryption: new EncryptionOptions("abc123"));

        using var ms = new MemoryStream();
        await Processor.SaveAsync(original, ms, encOpts, TestContext.Current.CancellationToken);

        var bytes = ms.ToArray();
        await using var reopened = await Processor.LoadAsync(new MemoryStream(bytes), "abc123", TestContext.Current.CancellationToken);
        var text = reopened.Pages[1].ExtractText();
        text.ShouldContain("Hello");
    }

    [Fact]
    public async Task Encrypt_WithOwnerAndUserPassword_BothWork()
    {
        await using var original = await LoadAsync(PdfFixtures.MultiPage(2), TestContext.Current.CancellationToken);
        var encOpts = new SaveOptions(
            Encryption: new EncryptionOptions(
                "user",
                "owner"
            )
        );

        using var ms = new MemoryStream();
        await Processor.SaveAsync(original, ms, encOpts, TestContext.Current.CancellationToken);
        var bytes = ms.ToArray();

        // User password works
        await using var byUser = await Processor.LoadAsync(new MemoryStream(bytes), "user", TestContext.Current.CancellationToken);
        byUser.PageCount.ShouldBe(2);

        // Owner password works
        await using var byOwner = await Processor.LoadAsync(new MemoryStream(bytes), "owner", TestContext.Current.CancellationToken);
        byOwner.PageCount.ShouldBe(2);
    }

    [Fact]
    public async Task Encrypt_SavedPdfStartsWithPdfHeader()
    {
        await using var original = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        var encOpts = new SaveOptions(Encryption: new EncryptionOptions("pw"));

        using var ms = new MemoryStream();
        await Processor.SaveAsync(original, ms, encOpts, TestContext.Current.CancellationToken);

        ms.Position = 0;
        var header = new byte[5];
        _ = ms.Read(header, 0, 5);
        header.ShouldBe([.. "%PDF-"u8]);
    }

    [Fact]
    public async Task Encrypt_TableDocument_RoundTrip()
    {
        var data = PdfFixtures.SimpleTableData(5);
        var gen = new TableGenerator();
        await using var original = await gen.GenerateAsync(data, TableStyle.Default, TestContext.Current.CancellationToken);

        var encOpts = new SaveOptions(Encryption: new EncryptionOptions("table"));
        using var ms = new MemoryStream();
        await Processor.SaveAsync(original, ms, encOpts, TestContext.Current.CancellationToken);

        var bytes = ms.ToArray();
        await using var reopened = await Processor.LoadAsync(new MemoryStream(bytes), "table", TestContext.Current.CancellationToken);
        reopened.PageCount.ShouldBe(original.PageCount);
    }

    // ── Permissions ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Permissions_UnencryptedDocument_ReturnsAll()
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        doc.Permissions.ShouldBe(PdfPermissions.All);
    }

    [Fact]
    public async Task Permissions_EncryptedWithAllPermissions_ReturnsAll()
    {
        await using var original = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        var encOpts = new SaveOptions(Encryption: new EncryptionOptions("pw", Permissions: PdfPermissions.All));

        using var ms = new MemoryStream();
        await Processor.SaveAsync(original, ms, encOpts, TestContext.Current.CancellationToken);

        await using var reopened = await Processor.LoadAsync(new MemoryStream(ms.ToArray()), "pw", TestContext.Current.CancellationToken);
        reopened.Permissions.HasFlag(PdfPermissions.Print).ShouldBeTrue();
        reopened.Permissions.HasFlag(PdfPermissions.Copy).ShouldBeTrue();
    }

    [Fact]
    public async Task Permissions_RestrictedPermissions_RoundTrip()
    {
        const PdfPermissions restricted = PdfPermissions.Print;
        await using var original = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        var encOpts = new SaveOptions(Encryption: new EncryptionOptions("pw", Permissions: restricted));

        using var ms = new MemoryStream();
        await Processor.SaveAsync(original, ms, encOpts, TestContext.Current.CancellationToken);

        await using var reopened = await Processor.LoadAsync(new MemoryStream(ms.ToArray()), "pw", TestContext.Current.CancellationToken);
        reopened.Permissions.HasFlag(PdfPermissions.Print).ShouldBeTrue();
        reopened.Permissions.HasFlag(PdfPermissions.Copy).ShouldBeFalse();
        reopened.Permissions.HasFlag(PdfPermissions.Modify).ShouldBeFalse();
    }

    // ── ChangePasswords ───────────────────────────────────────────────────────

    [Fact]
    public async Task ChangePasswords_NewPasswordWorks()
    {
        // Encrypt, then change password from "old" to "new"
        await using var original = await LoadAsync(PdfFixtures.MultiPage(2), TestContext.Current.CancellationToken);
        var firstMs = new MemoryStream();
        await Processor.SaveAsync(
            original,
            firstMs,
            new SaveOptions(Encryption: new EncryptionOptions("old")),
            TestContext.Current.CancellationToken
        );

        await using var decrypted = await Processor.LoadAsync(new MemoryStream(firstMs.ToArray()), "old", TestContext.Current.CancellationToken);
        var changedMs = new MemoryStream();
        await Processor.ChangePasswordsAsync(decrypted, "new", "new", changedMs, cancellationToken: TestContext.Current.CancellationToken);

        // Old password no longer works
        await Should.ThrowAsync<PdfEncryptedException>(() =>
            Processor.LoadAsync(new MemoryStream(changedMs.ToArray()), "old", TestContext.Current.CancellationToken)
        );

        // New password works
        await using var reopened = await Processor.LoadAsync(new MemoryStream(changedMs.ToArray()), "new", TestContext.Current.CancellationToken);
        reopened.PageCount.ShouldBe(2);
    }

    [Fact]
    public async Task ChangePasswords_EmptyPasswords_RemovesEncryption()
    {
        await using var original = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        var encMs = new MemoryStream();
        await Processor.SaveAsync(
            original,
            encMs,
            new SaveOptions(Encryption: new EncryptionOptions("secret")),
            TestContext.Current.CancellationToken
        );

        await using var decrypted = await Processor.LoadAsync(new MemoryStream(encMs.ToArray()), "secret", TestContext.Current.CancellationToken);
        var decryptedMs = new MemoryStream();
        await Processor.ChangePasswordsAsync(decrypted, string.Empty, string.Empty, decryptedMs, cancellationToken: TestContext.Current.CancellationToken);

        // No password needed anymore
        await using var plain = await Processor.LoadAsync(new MemoryStream(decryptedMs.ToArray()), TestContext.Current.CancellationToken);
        plain.IsEncrypted.ShouldBeFalse();
        plain.PageCount.ShouldBe(1);
    }

    [Fact]
    public async Task ChangePasswords_DifferentUserAndOwnerPasswords_BothWork()
    {
        await using var original = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        var encMs = new MemoryStream();
        await Processor.SaveAsync(
            original,
            encMs,
            new SaveOptions(Encryption: new EncryptionOptions("initial")),
            TestContext.Current.CancellationToken
        );

        await using var decrypted = await Processor.LoadAsync(new MemoryStream(encMs.ToArray()), "initial", TestContext.Current.CancellationToken);
        var changedMs = new MemoryStream();
        await Processor.ChangePasswordsAsync(decrypted, "user2", "owner2", changedMs, cancellationToken: TestContext.Current.CancellationToken);

        // Both new passwords work
        await using var byUser = await Processor.LoadAsync(new MemoryStream(changedMs.ToArray()), "user2", TestContext.Current.CancellationToken);
        byUser.PageCount.ShouldBe(1);

        await using var byOwner = await Processor.LoadAsync(new MemoryStream(changedMs.ToArray()), "owner2", TestContext.Current.CancellationToken);
        byOwner.PageCount.ShouldBe(1);
    }

    // ── Wrong-password rejection ───────────────────────────────────────────────

    [Fact]
    public async Task Encrypt_WrongPassword_ThrowsPdfEncryptedException()
    {
        await using var original = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        var encOpts = new SaveOptions(Encryption: new EncryptionOptions("correct"));

        using var ms = new MemoryStream();
        await Processor.SaveAsync(original, ms, encOpts, TestContext.Current.CancellationToken);
        var bytes = ms.ToArray();

        await Should.ThrowAsync<PdfEncryptedException>(() =>
            Processor.LoadAsync(new MemoryStream(bytes), "wrong", TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    public async Task Encrypt_EmptyPasswordOnProtectedDoc_ThrowsPdfEncryptedException()
    {
        await using var original = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        var encOpts = new SaveOptions(Encryption: new EncryptionOptions("secret"));

        using var ms = new MemoryStream();
        await Processor.SaveAsync(original, ms, encOpts, TestContext.Current.CancellationToken);
        var bytes = ms.ToArray();

        // Loading without password should fail
        await Should.ThrowAsync<PdfEncryptedException>(() => Processor.LoadAsync(new MemoryStream(bytes), TestContext.Current.CancellationToken));
    }

    // The names of other products' keys differ in form but not in meaning, so either form opens the file.
    [Theory, InlineData("\uFB01x", "fix"), InlineData("e\u0301", "\u00E9"), InlineData("\u2168", "IX"), InlineData("\u1112\u1161\u11AB", "\uD55C"), InlineData("a\u0323\u0302", "\u1EAD"), InlineData("\u3000", " ")]
    public async Task Password_IsNormalized(string typed, string other)
    {
        await using var doc = await LoadAsync(PdfFixtures.SinglePage(), TestContext.Current.CancellationToken);
        using var output = new MemoryStream();
        await Processor.SaveAsync(doc, output, new SaveOptions(Encryption: new EncryptionOptions(typed, "owner")), TestContext.Current.CancellationToken);
        await using var opened = await Processor.LoadAsync(new MemoryStream(output.ToArray()), other, TestContext.Current.CancellationToken);
        opened.PageCount.ShouldBe(1);
    }
}
