using System.Text;
using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Core;

namespace Unchained.Pdf.Engine;

/// <summary>Default <see cref="IXmpMetadataEditor" /> implementation.</summary>
// ReSharper disable once MemberCanBeInternal
public sealed class XmpMetadataEditor : IXmpMetadataEditor
{
    /// <inheritdoc />
    public Task SetXmpMetadataAsync(
        IPdfDocument document,
        string xmpXml,
        CancellationToken ct = default
    ) => Task.Run(() => SetXmp(document, xmpXml), ct);

    /// <inheritdoc />
    public Task RemoveMetadataAsync(
        IPdfDocument document,
        CancellationToken ct = default
    ) => Task.Run(() => RemoveXmp(document), ct);

    private static void SetXmp(IPdfDocument document, string xmpXml)
    {
        var adapter = MutationHelper.Cast(nameof(document), document);
        var (existing, builder) = MutationHelper.CollectWithBuilder(adapter);

        var xmpBytes = Encoding.UTF8.GetBytes(xmpXml);
        var metaStream = builder.Add(MetadataStream(xmpBytes));

        var finalObjects = MutationHelper.ModifyCatalog(
            adapter,
            existing,
            catEntries =>
            {
                catEntries[PdfName.Metadata.Value] = metaStream.ToReference();
            }
        );
        finalObjects.AddRange(builder.Objects);

        MutationHelper.SerializeAndReplace(adapter, finalObjects);
    }

    private static void RemoveXmp(IPdfDocument document)
    {
        var adapter = MutationHelper.Cast(nameof(document), document);
        var existing = adapter.Core.CollectObjects();

        var finalObjects = MutationHelper.ModifyCatalog(
            adapter,
            existing,
            static catEntries =>
            {
                _ = catEntries.Remove(PdfName.Metadata.Value);
            }
        );

        MutationHelper.SerializeAndReplace(adapter, finalObjects);
    }

    /// <summary>The <c>/Metadata</c> stream holding an XMP packet, unfiltered as ISO 32000-1 §14.3.2 advises.</summary>
    internal static PdfStream MetadataStream(byte[] xmpBytes) =>
        new(
            new PdfDictionary(
                new Dictionary<string, PdfObject>
                {
                    [PdfName.Type.Value] = PdfName.Metadata,
                    [PdfName.Subtype.Value] = PdfName.XML,
                    [PdfName.Length.Value] = new PdfInteger(xmpBytes.Length)
                }
            ),
            xmpBytes
        );
}
