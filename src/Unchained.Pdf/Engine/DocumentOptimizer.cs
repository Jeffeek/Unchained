using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;
using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Writing;

namespace Unchained.Pdf.Engine;

/// <summary>Default <see cref="IDocumentOptimizer" /> implementation.</summary>
public sealed class DocumentOptimizer : IDocumentOptimizer
{
    private const int CompressionThresholdBytes = 128;

    /// <inheritdoc />
    public Task OptimizeAsync(IPdfDocument document, CancellationToken ct = default) =>
        Task.Run(() => Optimize(document), ct);

    /// <inheritdoc />
    public Task OptimizeResourcesAsync(IPdfDocument document, CancellationToken ct = default) =>
        Task.Run(() => OptimizeResources(document), ct);

    /// <summary>Synchronous compress-streams pass — used internally by <c>SaveOptions.OptimizeSize</c>.</summary>
    internal static void OptimizeInPlace(IPdfDocument document) => Optimize(document);

    /// <summary>Synchronous deduplication pass — used internally by <c>SaveOptions.OptimizeSize</c>.</summary>
    internal static void OptimizeResourcesInPlace(IPdfDocument document) => OptimizeResources(document);

    // ── Optimize — compress uncompressed streams ──────────────────────────────

    private static void Optimize(IPdfDocument document)
    {
        var adapter = MutationHelper.Cast(nameof(document), document);
        var existing = adapter.Core.CollectObjects();
        var changed = false;
        var finalObjects = existing.Select(o =>
                {
                    if (o.Value is not PdfStream stream)
                        return o;
                    // Skip already-filtered streams and tiny ones that wouldn't benefit.
                    if (stream.Dictionary[PdfName.Filter] is not null)
                        return o;
                    if (stream.Data.Length < CompressionThresholdBytes)
                        return o;

                    var compressed = Compress(stream.Data.Span);
                    if (compressed.Length >= stream.Data.Length)
                        return o; // no gain

                    var newDict = new PdfDictionary(
                        new Dictionary<string, PdfObject>(stream.Dictionary.Entries)
                        {
                            [PdfName.Filter.Value] = PdfName.FlateDecode,
                            [PdfName.Length.Value] = new PdfInteger(compressed.Length)
                        }
                    );
                    changed = true;
                    return new PdfIndirectObject(o.ObjectNumber, o.Generation, new PdfStream(newDict, compressed));
                }
            )
            .ToList();

        if (changed)
            MutationHelper.SerializeAndReplace(adapter, finalObjects);
    }

    // ── OptimizeResources — deduplicate identical streams and shared resources ────

    private static void OptimizeResources(IPdfDocument document)
    {
        var adapter = MutationHelper.Cast(nameof(document), document);
        IReadOnlyList<PdfIndirectObject> objects = [.. adapter.Core.CollectObjects()];
        var changed = false;

        // Fonts become equal only after their descriptors did, and those after their font files, so repeat.
        while (true)
        {
            var canonical = new Dictionary<string, int>(StringComparer.Ordinal);
            var remapping = new Dictionary<int, int>();
            foreach (var obj in objects.Where(static o => IsShareable(o.Value)))
            {
                var key = ComputeKey(obj.Value);
                if (!canonical.TryAdd(key, obj.ObjectNumber))
                    remapping[obj.ObjectNumber] = canonical[key];
            }

            if (remapping.Count == 0)
                break;

            changed = true;
            objects = [.. objects.Where(o => !remapping.ContainsKey(o.ObjectNumber)).Select(o => (PdfIndirectObject)PdfObjectRemapper.RemapSelective(o, remapping))];
        }

        if (changed)
            MutationHelper.SerializeAndReplace(adapter, objects);
    }

    // Pages, annotations, fields and layers have an identity of their own, even when they look the same.
    private static bool IsShareable(PdfObject value) => value switch
    {
        PdfStream => true,
        PdfDictionary d => d.IsType(PdfName.Font.Value) || d.IsType("FontDescriptor") || d.IsType("ExtGState"),
        _ => false
    };

    // ── Helpers ───────────────────────────────────────────────────────────────

    internal static byte[] Compress(ReadOnlySpan<byte> data)
    {
        using var ms = new MemoryStream();
        using (var zlib = new ZLibStream(ms, CompressionLevel.Optimal, true))
            zlib.Write(data);
        return ms.ToArray();
    }

    private static string ComputeKey(PdfObject value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new PdfWriter(buffer);
        writer.WriteValue(value);
        return Convert.ToHexString(SHA256.HashData(buffer.WrittenSpan));
    }
}
