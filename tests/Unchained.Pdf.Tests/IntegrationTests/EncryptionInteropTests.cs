using System.Security.Cryptography;
using System.Text;
using Shouldly;
using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Core;
using Unchained.Pdf.Models;
using Unchained.Pdf.Parsing.Filters;
using Unchained.Pdf.Tests.Shared;
using Xunit;

namespace Unchained.Pdf.Tests.IntegrationTests;

/// <summary>
///     Files encrypted by other products open, and our files use the algorithm that was asked for
///     (ISO 32000-1 §7.6, ISO 32000-2 §7.6.4). The files in TestFiles/encrypted hold the same three-page
///     document, encrypted by qpdf 12 and PDFBox 3; legacy-r6 comes from an older version of this library.
/// </summary>
public sealed class EncryptionInteropTests : PdfTestBase
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static byte[] ReadFile(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestFiles", "encrypted", $"{name}.pdf"));

    private static Task<IPdfDocument> OpenAsync(byte[] pdf, string password) => Processor.LoadAsync(new MemoryStream(pdf), password, Ct);

    private static async Task<byte[]> EncryptAsync(byte[] source, EncryptionOptions options)
    {
        await using var doc = await LoadAsync(source, Ct);
        using var ms = new MemoryStream();
        await Processor.SaveAsync(doc, ms, new SaveOptions(Encryption: options), Ct);
        return ms.ToArray();
    }

    [
        Theory,
        InlineData("rc4-40", PdfEncryptionAlgorithm.Rc4_128),
        InlineData("rc4-128", PdfEncryptionAlgorithm.Rc4_128),
        InlineData("aes-128", PdfEncryptionAlgorithm.Aes128),
        InlineData("aes-128-cleartext-meta", PdfEncryptionAlgorithm.Aes128),
        InlineData("aes-256", PdfEncryptionAlgorithm.Aes256),
        InlineData("aes-256-r5", PdfEncryptionAlgorithm.Aes256),
        InlineData("aes-256-objstm", PdfEncryptionAlgorithm.Aes256),
        InlineData("pdfbox-aes256", PdfEncryptionAlgorithm.Aes256),
        InlineData("legacy-r6", PdfEncryptionAlgorithm.Aes256)
    ]
    public async Task EitherPassword_OpensTheFile(string name, PdfEncryptionAlgorithm algorithm)
    {
        foreach (var password in (string[])["user", "owner"])
        {
            await using var doc = await OpenAsync(ReadFile(name), password);
            doc.PageCount.ShouldBe(3);
            doc.Pages[2].ExtractText().ShouldContain("A page 2");
            doc.CryptoAlgorithm.ShouldBe(algorithm);
        }

        _ = await Should.ThrowAsync<PdfEncryptedException>(() => OpenAsync(ReadFile(name), "wrong"));
        _ = await Should.ThrowAsync<PdfEncryptedException>(() => LoadAsync(ReadFile(name), Ct));
    }

    [Fact]
    public async Task EmptyUserPassword_OpensWithoutAPassword()
    {
        await using var doc = await LoadAsync(ReadFile("aes-256-emptyuser"), Ct);
        doc.Pages[1].ExtractText().ShouldContain("A page 1");
    }

    [
        Theory,
        InlineData(PdfEncryptionAlgorithm.Rc4_128, 2, 3),
        InlineData(PdfEncryptionAlgorithm.Aes128, 4, 4),
        InlineData(PdfEncryptionAlgorithm.Aes256, 5, 6)
    ]
    public async Task RequestedAlgorithm_IsUsed_AndStringsSurvive(PdfEncryptionAlgorithm algorithm, int version, int revision)
    {
        await using var source = await LoadAsync(PdfFixtures.WithTextContent("Body text"), Ct);
        // ReSharper disable BadListLineBreaks
        await Processor.SetMetadataAsync(source, new DocumentMetadata("Title (1) €", null, null, null, null, null, null, null), Ct);
        // ReSharper restore BadListLineBreaks
        using var ms = new MemoryStream();
        await Processor.SaveAsync(source, ms, new SaveOptions(Encryption: new EncryptionOptions("user", "owner", algorithm, PdfPermissions.Print)), Ct);

        var text = Encoding.Latin1.GetString(ms.ToArray());
        text.ShouldContain($"/V {version}\n");
        text.ShouldContain($"/R {revision}\n");

        await using var byUser = await OpenAsync(ms.ToArray(), "user");
        byUser.CryptoAlgorithm.ShouldBe(algorithm);
        byUser.Permissions.ShouldBe(PdfPermissions.Print);
        byUser.Metadata.Title.ShouldBe("Title (1) €");
        byUser.Pages[1].ExtractText().ShouldContain("Body text");
        await using var byOwner = await OpenAsync(ms.ToArray(), "owner");
        byOwner.Permissions.ShouldBe(PdfPermissions.All);
    }

    [
        Theory,
        InlineData(PdfEncryptionAlgorithm.Rc4_128),
        InlineData(PdfEncryptionAlgorithm.Aes128),
        InlineData(PdfEncryptionAlgorithm.Aes256)
    ]
    public async Task NonAsciiPasswords_OpenTheFile(PdfEncryptionAlgorithm algorithm)
    {
        foreach (var password in (string[])["pässwörd", "пароль€", "e\u0301"])
        {
            var pdf = await EncryptAsync(PdfFixtures.SinglePage(), new EncryptionOptions(password, "owner", algorithm));
            await using var doc = await OpenAsync(pdf, password);
            doc.PageCount.ShouldBe(1);
        }

        if (algorithm != PdfEncryptionAlgorithm.Aes256)
            return;

        // Revision 6 compares normalized passwords.
        var composed = await EncryptAsync(PdfFixtures.SinglePage(), new EncryptionOptions("\u00E9"));
        await using var decomposed = await OpenAsync(composed, "e\u0301");
        decomposed.PageCount.ShouldBe(1);
    }

    [Fact]
    public async Task Repair_OfAnEncryptedFile_KeepsItEncryptedOrFails()
    {
        _ = await Should.ThrowAsync<PdfEncryptedException>(static () => Processor.RepairAsync(ReadFile("aes-128"), Ct));

        await using var doc = await Processor.RepairAsync(ReadFile("aes-256-emptyuser"), Ct);
        doc.IsEncrypted.ShouldBeTrue();
        doc.Pages[1].ExtractText().ShouldContain("A page 1");
    }

    [
        Theory,
        InlineData("/StmF /StdCF /StrF /Identity", "", true, false),
        InlineData("/StmF /StdCF", "", true, false),
        InlineData("/StrF /StdCF", "", false, true),
        InlineData("/StmF /StdCF /StrF /StdCF", "/Filter [/Crypt]", false, true),
        InlineData("/StmF /StdCF /StrF /StdCF", "/Filter /Crypt /DecodeParms << /Name /Identity >>", false, true),
        InlineData("/StrF /StdCF", "/Filter [/Crypt] /DecodeParms [<< /Name /StdCF >>]", true, true)
    ]
    public void CryptFilters_DecideWhatIsEncrypted(string filters, string streamFilter, bool streamIsEncrypted, bool stringIsEncrypted)
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var context = new PdfEncryptionContext(key, (PdfDictionary)Parse($"<< /V 5 /R 6 /CF << /StdCF << /CFM /AESV3 >> >> {filters} >>"));
        byte[] plain = [1, 2, 3];
        var secret = PdfEncryption.AesEncryptCbcWithIv(key, plain);

        var stream = new PdfStream((PdfDictionary)Parse($"<< {streamFilter} >>"), streamIsEncrypted ? secret : plain);
        StreamFilters.Decode((PdfStream)context.DecryptObject(new PdfIndirectObject(7, 0, stream)).Value).ToArray().ShouldBe(plain);
        ((PdfString)context.DecryptObject(new PdfIndirectObject(7, 0, new PdfString(stringIsEncrypted ? secret : plain))).Value).Bytes.ToArray().ShouldBe(plain);
    }

    [
        Theory,
        InlineData(0),
        InlineData(5),
        InlineData(16),
        InlineData(40)
    ]
    public void DamagedAesData_DoesNotThrow(int length)
    {
        var context = new PdfEncryptionContext(new byte[32], PdfEncryptionAlgorithm.Aes256);
        Should.NotThrow(() => context.DecryptObject(new PdfIndirectObject(1, 0, new PdfString(new byte[length]))));
    }

    private static PdfObject Parse(string text) =>
        new Parsing.PdfParser(Encoding.Latin1.GetBytes(text)).ReadValue(new Parsing.Lexer(Encoding.Latin1.GetBytes(text)));
}
