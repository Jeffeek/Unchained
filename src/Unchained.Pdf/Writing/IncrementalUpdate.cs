using System.Buffers;
using System.Security.Cryptography;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Parsing;

namespace Unchained.Pdf.Writing;

/// <summary>
///     Saves changes behind the original bytes instead of rewriting the file, so that earlier signatures
///     stay valid (ISO 32000-1 §7.5.6). What the changes replace stays in the file.
/// </summary>
internal static class IncrementalUpdate
{
    /// <summary>Returns <paramref name="original" /> followed by every object that is new or different.</summary>
    /// <param name="original">The file as it was loaded.</param>
    /// <param name="objects">All objects of the changed document; they must keep the numbers of the original.</param>
    /// <param name="trailer">Trailer of the changed document.</param>
    internal static byte[] Write(ReadOnlyMemory<byte> original, IEnumerable<PdfIndirectObject> objects, PdfDictionary trailer)
    {
        PdfDocumentCore core;
        try
        {
            core = PdfDocumentCore.Load(original);
        }
        catch (PdfException e)
        {
            throw new PdfException("The changes cannot be appended: the original file is damaged or needs a password.", e);
        }

        if (core.WasRepaired)
            throw new PdfException("The changes cannot be appended: the original file is damaged.");

        if (core.IsEncrypted)
            throw new PdfException("The changes cannot be appended: the original file is encrypted.");

        var existing = core.CollectObjects().ToDictionary(static o => o.ObjectNumber);
        var changed = objects
            .Where(o => !existing.TryGetValue(o.ObjectNumber, out var old) || !AreEqual(old.Value, o.Value))
            .OrderBy(static o => o.ObjectNumber)
            .Select(o => new PdfIndirectObject(o.ObjectNumber, existing.GetValueOrDefault(o.ObjectNumber)?.Generation ?? 0, o.Value))
            .ToList();
        if (changed.Count == 0 && AreEqual(core.Trailer[PdfName.Info] ?? PdfNull.Instance, trailer[PdfName.Info] ?? PdfNull.Instance))
            return original.ToArray();

        var entries = new Dictionary<string, PdfObject>();
        foreach (var key in (ReadOnlySpan<string>)[PdfName.Root.Value, PdfName.Info.Value, PdfName.ID.Value])
        {
            if (trailer[key] is { } value)
                entries[key] = value;
        }

        // The first part of the identifier stays, the second one changes with every update (§14.4).
        if (entries.GetValueOrDefault(PdfName.ID.Value) is PdfArray { Count: 2 } id)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(original.Span);
            foreach (var o in changed)
                hash.AppendData(ToBytes(o.Value).Span);
            entries[PdfName.ID.Value] = new PdfArray([id[0], new PdfString(hash.GetHashAndReset()[..16], true)]);
        }

        var previous = new PdfParser(original).FindStartXref();
        if (previous <= 0 || previous >= original.Length)
            throw new PdfException("The changes cannot be appended: the original file is damaged.");

        var size = Math.Max(core.Trailer.Get<PdfInteger>(PdfName.Size)?.Value ?? 0, Math.Max(existing.Keys.Max(), changed.Count > 0 ? changed[^1].ObjectNumber : 0) + 1);
        entries[PdfName.Prev.Value] = new PdfInteger(previous);
        entries[PdfName.Size.Value] = new PdfInteger(size);

        var buffer = new ArrayBufferWriter<byte>(original.Length + 0x10000);
        using var writer = new PdfWriter(buffer);
        // A file whose newest section is a cross-reference stream gets another stream (§7.5.8.1).
        writer.WriteUpdate(
            original.Span,
            changed,
            new PdfDictionary(entries),
            existing.Values.Where(static o => o.Generation != 0).ToDictionary(static o => o.ObjectNumber, static o => o.Generation),
            original.Span[(int)previous] != (byte)'x'
        );
        return buffer.WrittenSpan.ToArray();
    }

    internal static bool AreEqual(PdfObject a, PdfObject b) => (a, b) switch
    {
        (PdfStream x, PdfStream y) => x.Data.Span.SequenceEqual(y.Data.Span) && ToBytes(new PdfStream(x.Dictionary, default)).Span.SequenceEqual(ToBytes(new PdfStream(y.Dictionary, default)).Span),
        _ => ToBytes(a).Span.SequenceEqual(ToBytes(b).Span)
    };

    private static ReadOnlyMemory<byte> ToBytes(PdfObject value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new PdfWriter(buffer);
        writer.WriteValue(value);
        return buffer.WrittenMemory;
    }
}
