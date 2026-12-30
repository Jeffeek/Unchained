using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;

namespace Unchained.Pdf.Engine;

// Subsetting: the same removal of glyphs, for every embedded font and without a redaction.
internal sealed partial class FontCleaner
{
    /// <summary>
    ///     Returns the new values of the objects that change when each embedded font keeps only the glyphs that the
    ///     document shows. A font whose use or program cannot be determined stays as it is.
    /// </summary>
    internal static Dictionary<int, PdfObject> Subset(PdfDocumentCore core)
    {
        var usage = FontUsage.Collect(core);
        // Also the fonts that are no objects of their own.
        List<(int, PdfDictionary)> fonts = [.. usage.Glyphs.Keys.Select(static d => (0, d))];
        var typed = FormObjects(core);
        var result = new Dictionary<int, PdfObject>();
        var tags = new Dictionary<int, string>();
        foreach (var users in usage.Glyphs.Keys.GroupBy(f => ProgramNumber(FontGlyphs.Descriptor(core, f))))
        {
            if (users.Key is not { } number || typed.Contains(number) || core.ResolveIndirect(number).Value is not PdfStream old)
                continue;

            var cleaner = new FontCleaner(core, usage, fonts);
            try
            {
                if (!users.All(cleaner.CanSubset) || users.All(f => cleaner.Shown(f).Count == 0))
                    continue;

                cleaner.CleanProgram(users.First());
            }
            catch (Exception e) when (IsUnreadable(e))
            {
                continue;
            }

            if (!cleaner._changed.TryGetValue(number, out var cleaned) || cleaned is not PdfStream program || program.Data.Length >= old.Data.Length)
                continue;

            tags[number] = EmbeddedFont.SubsetTag(program.Data.Span);
            foreach (var (changed, value) in cleaner._changed)
                result[changed] = value;
        }

        if (tags.Count == 0)
            return result;

        foreach (var o in core.CollectObjects())
        {
            var value = result.GetValueOrDefault(o.ObjectNumber, o.Value);
            var tagged = Tag(core, value, tags);
            if (!ReferenceEquals(tagged, value))
                result[o.ObjectNumber] = tagged;
        }

        return result;
    }

    internal static bool IsUnreadable(Exception e) =>
        e is ArgumentException or IndexOutOfRangeException or InvalidDataException or OverflowException or NotSupportedException or NotImplementedException or KeyNotFoundException or PdfException;

    private static int? ProgramNumber(PdfDictionary? descriptor) =>
        FontGlyphs.ProgramKey(descriptor) is { } key && descriptor![key] is PdfIndirectReference reference ? reference.ObjectNumber : null;

    private bool CanSubset(PdfDictionary font)
    {
        var info = _usage.Font(font);
        if (!info.IsKnown)
            return false;
        if (info.SimpleEncoding is null)
            return FontGlyphs.ProgramKey(FontGlyphs.Descriptor(_core, font)) != PdfName.FontFile.Value; // Type 1 glyphs have no CIDs
        // Without /Widths, a standard font is measured by its name, which the six letters would change.
        if (font[PdfName.Widths] is null && info.BaseFont.Split('-', ',')[0] is "Courier" or "Helvetica" or "Times" or PdfConstants.FontSymbol or PdfConstants.FontZapfDingbats)
            return false;

        // A code that leads to no glyph by name or character map may be drawn in a viewer's own way (§9.6.6.4).
        return FontGlyphs.HasAll(_core, info, [.. Shown(font).Select(static g => (byte)g.Code)]);
    }

    // What a viewer can still need for typing: all that /DR of the form leads to, and the fonts that the /DA of a
    // field or a free text annotation names (§12.7.3.3, §12.5.6.6).
    private static HashSet<int> FormObjects(PdfDocumentCore core)
    {
        var form = core.ResolveDict(core.Catalog[PdfName.AcroForm]);
        var waiting = new Stack<PdfObject?>([form?[PdfName.DR]]);
        // An annotation may also be written inside /Annots, as no object of its own.
        var direct = Enumerable.Range(1, core.PageCount)
            .SelectMany(n => (core.ResolveAny(core.GetPage(n)[PdfName.Annots]) as PdfArray)?.Elements.OfType<PdfDictionary>() ?? []);
        foreach (var field in core.CollectObjects().Select(static o => o.Value).OfType<PdfDictionary>().Concat(direct))
        {
            if (!(field.IsSubtype(PdfConstants.SubtypeWidget) || field.IsSubtype("FreeText") || field[PdfName.FT] is not null))
                continue;

            var style = core.GetInherited(field, PdfName.DA) as PdfString ?? core.ResolveAny(form?[PdfName.DA]) as PdfString;
            var name = FieldAppearance.ReadStyle(style?.ToText() ?? string.Empty).Key;
            var normal = core.ResolveDict(field[PdfName.AP])?[PdfName.N];
            foreach (var state in core.ResolveAny(normal) is PdfDictionary states ? states.Entries.Values : [normal!])
            {
                var resources = core.ResolveDict(core.ResolveStream(state)?.Dictionary[PdfName.Resources]);
                waiting.Push(core.ResolveDict(resources?[PdfName.Font])?[name]);
            }
        }

        var reached = new HashSet<int>();
        while (waiting.TryPop(out var value))
        {
            switch (value)
            {
                case PdfIndirectReference reference when reached.Add(reference.ObjectNumber):
                    waiting.Push(core.ResolveAny(reference));
                break;
                case PdfArray array:
                    foreach (var element in array.Elements)
                        waiting.Push(element);
                break;
                case PdfDictionary or PdfStream:
                    foreach (var entry in core.ResolveDictOrStreamDict(value)!.Entries.Values)
                        waiting.Push(entry);
                break;
            }
        }

        return reached;
    }

    // A program that lost glyphs makes every font and descriptor that uses it a part of a font (§9.6.4).
    private static PdfObject Tag(PdfDocumentCore core, PdfObject value, Dictionary<int, string> tags)
    {
        switch (value)
        {
            case PdfStream stream:
                var header = (PdfDictionary)Tag(core, stream.Dictionary, tags);
                return ReferenceEquals(header, stream.Dictionary) ? stream : new PdfStream(header, stream.Data);
            case PdfArray array:
                var elements = array.Elements.Select(e => Tag(core, e, tags)).ToArray();
                return elements.SequenceEqual(array.Elements, ReferenceEqualityComparer.Instance) ? array : new PdfArray(elements);
            case PdfDictionary dict:
                Dictionary<string, PdfObject>? changed = null;
                foreach (var (key, entry) in dict.Entries)
                {
                    var tagged = Tag(core, entry, tags);
                    if (!ReferenceEquals(tagged, entry))
                        (changed ??= new Dictionary<string, PdfObject>(dict.Entries))[key] = tagged;
                }

                var isDescriptor = FontGlyphs.ProgramKey(dict) is not null;
                var nameKey = isDescriptor ? PdfName.FontName.Value : PdfName.BaseFont.Value;
                if (core.ResolveAny(dict[nameKey]) is PdfName name && !FontGlyphs.HasTag(name.Value) &&
                    ProgramNumber(isDescriptor ? dict : FontGlyphs.Descriptor(core, dict)) is { } number && tags.TryGetValue(number, out var tag))
                    (changed ??= new Dictionary<string, PdfObject>(dict.Entries))[nameKey] = PdfName.Get($"{tag}+{name.Value}");
                return changed is null ? dict : new PdfDictionary(changed);
            default:
                return value;
        }
    }
}
