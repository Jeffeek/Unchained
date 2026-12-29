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
    /// <param name="password">The password that opened the original.</param>
    /// <param name="objects">All objects of the changed document; they must keep the numbers of the original.</param>
    /// <param name="trailer">Trailer of the changed document.</param>
    internal static byte[] Write(ReadOnlyMemory<byte> original, string? password, IReadOnlyCollection<PdfIndirectObject> objects, PdfDictionary trailer)
    {
        PdfDocumentCore core;
        try
        {
            core = PdfDocumentCore.Load(original, password);
        }
        catch (PdfException e)
        {
            throw new PdfException("The changes cannot be appended: the original file is damaged.", e);
        }

        if (core.WasRepaired)
            throw new PdfException("The changes cannot be appended: the original file is damaged.");

        var existing = core.CollectObjects().ToDictionary(static o => o.ObjectNumber);
        var size = Math.Max(core.Trailer.Get<PdfInteger>(PdfName.Size)?.Value ?? 0, Math.Max(existing.Keys.Max(), objects.Max(static o => o.ObjectNumber)) + 1);

        // An edit drops the object streams and /Encrypt and can use their numbers again, but the original still needs them.
        var moved = new Dictionary<int, int>();
        foreach (var o in objects)
        {
            if (existing.TryGetValue(o.ObjectNumber, out var old) && (old.ObjectNumber == core.EncryptObjectNumber || old.Value is PdfStream s && s.Dictionary.IsType("ObjStm")) && !AreEqual(old.Value, o.Value))
                moved[o.ObjectNumber] = (int)size++;
        }

        if (moved.Count > 0)
        {
            objects = [.. objects.Select(o => new PdfIndirectObject(moved.GetValueOrDefault(o.ObjectNumber, o.ObjectNumber), 0, PdfObjectRemapper.RemapSelective(o.Value, moved)))];
            trailer = (PdfDictionary)PdfObjectRemapper.RemapSelective(trailer, moved);
        }

        var changed = objects
            .Where(o => !existing.TryGetValue(o.ObjectNumber, out var old) || !AreEqual(old.Value, o.Value))
            .OrderBy(static o => o.ObjectNumber)
            .Select(o => core.Encrypt(new PdfIndirectObject(o.ObjectNumber, existing.GetValueOrDefault(o.ObjectNumber)?.Generation ?? 0, o.Value)))
            .ToList();
        if (changed.Count == 0 && AreEqual(core.Trailer[PdfName.Info] ?? PdfNull.Instance, trailer[PdfName.Info] ?? PdfNull.Instance))
            return original.ToArray();

        var entries = new Dictionary<string, PdfObject>();
        foreach (var key in (ReadOnlySpan<string>)[PdfName.Root.Value, PdfName.Info.Value, PdfName.ID.Value])
        {
            if (trailer[key] is { } value)
                entries[key] = value;
        }

        // The keys depend on the first part of the identifier (§7.6.3.3), so a changed one cannot be used.
        if (core.Trailer[PdfName.Encrypt] is { } encrypt)
        {
            entries[PdfName.Encrypt.Value] = encrypt;
            if (core.Trailer[PdfName.ID] is { } identifier)
                entries[PdfName.ID.Value] = identifier;
        }

        if (entries.TryGetValue(PdfName.ID.Value, out var id))
            entries[PdfName.ID.Value] = RenewIdentifier(id, changed);

        var previous = new PdfParser(original).FindStartXref();
        if (previous <= 0 || previous >= original.Length)
            throw new PdfException("The changes cannot be appended: the original file is damaged.");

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

    /// <summary>Keeps the first part of a file identifier and changes the second one, as every save must (§14.4).</summary>
    internal static PdfObject RenewIdentifier(PdfObject identifier, IEnumerable<PdfIndirectObject> objects)
    {
        if (identifier is not PdfArray { Count: 2 } id)
            return identifier;

        // A hash and not a random number, so that the same input gives the same file.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(ToBytes(id).Span);
        foreach (var o in objects)
        {
            hash.AppendData(ToBytes(o.Value is PdfStream s ? s.Dictionary : o.Value).Span);
            if (o.Value is PdfStream { Data: var data })
                hash.AppendData(data.Span);
        }

        return new PdfArray([id[0], new PdfString(hash.GetHashAndReset()[..16], true)]);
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
