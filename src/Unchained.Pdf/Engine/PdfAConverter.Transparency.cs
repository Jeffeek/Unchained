using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;

namespace Unchained.Pdf.Engine;

// PDF/A-1 forbids transparency (ISO 19005-1 §6.4). What has no visible effect is removed. The rest changes the look of
// the page: PdfAConverter.Flatten.cs turns such a page into a picture, and without a renderer the validation reports it.
internal sealed partial class PdfAConverter
{
    private static void RemoveIdleTransparency(List<PdfIndirectObject> objects, PdfDocumentCore core, Func<PdfObject, PdfIndirectReference> add)
    {
        for (var i = 0; i < objects.Count; i++)
        {
            if (objects[i].Value is PdfStream image && image.Dictionary.IsSubtype(PdfConstants.SubtypeImage) && core.ResolveStream(image.Dictionary[PdfName.SMask]) is { } mask && SimplifyMask(image, mask, core, add) is { } simple)
                objects[i] = new PdfIndirectObject(objects[i].ObjectNumber, 0, simple);
        }

        if (objects.Any(o => FindTransparency(o.Value, core) is not null))
            return;

        // Nothing shines through, so painting the content as a group gives the same result (§11.4).
        for (var i = 0; i < objects.Count; i++)
        {
            var dict = objects[i].Value as PdfDictionary ?? (objects[i].Value as PdfStream)?.Dictionary;
            if (dict is null || !IsTransparencyGroup(dict, core))
                continue;

            var without = ContentRedactor.Without(dict, "Group")!;
            objects[i] = new PdfIndirectObject(objects[i].ObjectNumber, 0, objects[i].Value is PdfStream s ? new PdfStream(without, s.Data) : without);
        }
    }

    internal static bool IsTransparencyGroup(PdfDictionary dict, PdfDocumentCore core) => core.ResolveDict(dict[PdfName.Group])?.GetName(PdfName.S.Value) == "Transparency";

    /// <summary>The entry, in a value or in a value inside it, that sets an opacity, a blend mode or a soft mask that shows (§11.6), or null.</summary>
    internal static string? FindTransparency(PdfObject value, PdfDocumentCore core) => value switch
    {
        PdfStream s => FindTransparency(s.Dictionary, core),
        PdfArray a => a.Elements.Select(e => FindTransparency(e, core)).FirstOrDefault(static t => t is not null),
        PdfDictionary d when core.ResolveAny(d[PdfName.SMask]) is PdfDictionary or PdfStream => "/SMask",
        PdfDictionary d when core.ResolveAny(d[PdfName.StrokeAlpha]).ReadIntOrReal(1) < 1 => "/CA",
        PdfDictionary d when core.ResolveAny(d[PdfName.FillAlpha]).ReadIntOrReal(1) < 1 => "/ca",
        PdfDictionary d when core.ResolveAny(d[PdfName.BM]) is PdfName { Value: not ("Normal" or "Compatible") } mode => $"/BM /{mode.Value}",
        PdfDictionary d when core.ResolveAny(d[PdfName.BM]) is PdfArray { Count: > 0 } => "/BM",
        PdfDictionary d => d.Entries.Values.Select(v => FindTransparency(v, core)).FirstOrDefault(static t => t is not null),
        _ => null
    };

    // An opaque soft mask does nothing, and one that only hides or shows is the same as an explicit mask (§8.9.6.3).
    private static PdfStream? SimplifyMask(PdfStream image, PdfStream mask, PdfDocumentCore core, Func<PdfObject, PdfIndirectReference> add)
    {
        DecodedImage? decoded;
        try
        {
            decoded = ImageDecoder.ReadSoftMask(core, mask);
        }
        catch (PdfException)
        {
            return null;
        }

        if (decoded?.Alpha is not { } alpha || alpha.AsSpan().ContainsAnyExcept((byte)0, byte.MaxValue))
            return null;

        var entries = new Dictionary<string, PdfObject>(image.Dictionary.Entries);
        _ = entries.Remove(PdfName.SMask.Value);
        _ = entries.Remove(PdfName.Mask.Value);
        if (alpha.AsSpan().Contains((byte)0))
            entries[PdfName.Mask.Value] = add(Stencil(alpha, decoded.Width, decoded.Height));

        return new PdfStream(new PdfDictionary(entries), image.Data);
    }

    // An explicit mask that hides the pixels whose alpha is 0 (ISO 32000-1 §8.9.6.3).
    internal static PdfStream Stencil(byte[] alpha, int width, int height)
    {
        var stride = (width + 7) / 8;
        var bits = new byte[stride * height];
        for (var i = 0; i < alpha.Length; i++)
        {
            if (alpha[i] == 0)
                bits[(i / width * stride) + (i % width / 8)] |= (byte)(0x80 >> (i % width % 8));
        }

        return ContentRedactor.Compress(
            new PdfDictionary(
                new Dictionary<string, PdfObject>
                {
                    [PdfName.Type.Value] = PdfName.XObject,
                    [PdfName.Subtype.Value] = PdfName.Get(PdfConstants.SubtypeImage),
                    [PdfName.Width.Value] = new PdfInteger(width),
                    [PdfName.Height.Value] = new PdfInteger(height),
                    [PdfName.ImageMask.Value] = PdfBoolean.True,
                    [PdfName.BitsPerComponent.Value] = new PdfInteger(1)
                }
            ),
            bits
        );
    }
}
