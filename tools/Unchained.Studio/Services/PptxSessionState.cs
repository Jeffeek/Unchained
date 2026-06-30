using Unchained.Pptx.Engine;
using Unchained.Studio.Models;
using Unchained.Studio.Studio.Pptx;

namespace Unchained.Studio.Services;

/// <summary>
///     Holds the currently-loaded PPTX presentation for one Blazor circuit, along with the
///     navigable tree and the raw bytes. Mirrors <see cref="PdfSessionState" />.
/// </summary>
public sealed class PptxSessionState : DocumentSessionBase<PresentationDocument>
{
    private readonly PresentationProcessor _processor;

    private PptxSessionState(
        PresentationProcessor processor,
        PresentationDocument document,
        byte[] bytes,
        string fileName
    ) : base(fileName, bytes, document)
    {
        _processor = processor;
    }

    /// <summary>Strongly-typed processor for use by components that need it.</summary>
    public PresentationProcessor DocumentProcessor => _processor;

    /// <summary>The playboard state for the current presentation.</summary>
    public SlidePlayboardState PlayboardState { get; } = new();

    public int CurrentSlide { get; set; } = 1;

    public static async Task<PptxSessionState> CreateAsync(
        PresentationProcessor processor,
        byte[] bytes,
        string fileName,
        CancellationToken ct = default
    )
    {
        var document = await processor.LoadAsync(bytes, cancellationToken: ct).ConfigureAwait(false);
        return new PptxSessionState(processor, document, bytes, fileName);
    }

    protected override async Task<byte[]> SerializeAsync(CancellationToken ct = default)
    {
        using var ms = new MemoryStream();
        await _processor.SaveAsync(Document, ms, cancellationToken: ct).ConfigureAwait(false);
        return ms.ToArray();
    }

    protected override TreeNode BuildTree(PresentationDocument document, string fileName) =>
        PptxTreeBuilder.Build(document, fileName);

    protected override async Task<PresentationDocument> ReloadAsync(byte[] bytes, CancellationToken ct = default)
    {
        return await _processor.LoadAsync(bytes, cancellationToken: ct).ConfigureAwait(false);
    }

    protected override ValueTask Dispose() => Document.DisposeAsync();
}
