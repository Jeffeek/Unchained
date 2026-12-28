using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Parsing.Filters;

namespace Unchained.Pdf.Engine.PageResources;

/// <summary>
///     Low-level PDF object resolution and numeric-conversion helpers shared by the
///     page-resource readers (<see cref="PageFontResolver" />, <see cref="PageImageExtractor" />,
///     <see cref="PageColorSpaceResolver" />, <see cref="PageShadingResolver" /> and others).
///     Each method takes the owning <see cref="PdfDocumentCore" /> explicitly so the readers
///     can stay stateless. Also used by XmpDocumentHelper, MetadataMutator, PdfAValidator,
///     PdfUAValidator, FormFiller, and PdfDocumentAdapter for resolving indirect references.
/// </summary>
internal static class PdfResolve
{
    extension(PdfDocumentCore core)
    {
        internal PdfDictionary? ResolveDict(PdfObject? obj) => obj switch
        {
            PdfDictionary d => d,
            PdfIndirectReference r => core.ResolveIndirect(r.ObjectNumber).Value as PdfDictionary,
            _ => null
        };

        internal PdfStream? ResolveStream(PdfObject? obj) => obj switch
        {
            PdfStream s => s,
            PdfIndirectReference r => core.ResolveIndirect(r.ObjectNumber).Value as PdfStream,
            _ => null
        };

        internal PdfObject? ResolveAny(PdfObject? obj) =>
            obj is PdfIndirectReference r ? core.ResolveIndirect(r.ObjectNumber).Value : obj;

        /// <summary>Decodes a stream whose filter entries may be indirect references (§7.3.8.2).</summary>
        internal ReadOnlyMemory<byte> DecodeStream(PdfStream stream)
        {
            var entries = new Dictionary<string, PdfObject>(stream.Dictionary.Entries);
            foreach (var key in (ReadOnlySpan<string>)[PdfName.Filter.Value, PdfName.DecodeParms.Value])
            {
                if (entries.TryGetValue(key, out var value))
                    entries[key] = ResolveFilterEntry(core, value);
            }

            return StreamFilters.Decode(new PdfStream(new PdfDictionary(entries), stream.Data));
        }

        private PdfObject ResolveFilterEntry(PdfObject value) => ResolveAny(core, value) switch
        {
            PdfArray a => new PdfArray([.. a.Elements.Select(e => ResolveFilterEntry(core, e))]),
            PdfDictionary d => new PdfDictionary(d.Entries.ToDictionary(static e => e.Key, e => ResolveAny(core, e.Value)!)),
            var other => other!
        };

        /// <summary>Reads a page attribute, from an ancestor when the page does not have it (§7.7.3.4).</summary>
        internal PdfObject? GetInherited(PdfDictionary page, PdfName key)
        {
            var node = page;
            for (var depth = 0; node is not null && depth < 64; depth++)
            {
                if (ResolveAny(core, node[key]) is { } value and not PdfNull)
                    return value;

                node = ResolveDict(core, node[PdfName.Parent]);
            }

            return null;
        }

        internal PdfDictionary? ResolveDictOrStreamDict(PdfObject? obj) =>
            ResolveAny(core, obj) switch
            {
                PdfStream s => s.Dictionary,
                PdfDictionary d => d,
                _ => null
            };

        /// <summary>Resolves the /Annots entry to a <see cref="PdfArray" /> (direct or via indirect ref).</summary>
        internal PdfArray? ResolveAnnots(PdfDictionary pageDict)
        {
            var annotsObj = pageDict[PdfName.Annots];
            return annotsObj switch
            {
                PdfArray a => a,
                PdfIndirectReference r => core.ResolveIndirect(r.ObjectNumber).Value as PdfArray,
                _ => null
            };
        }

        /// <summary>
        ///     Enumerates Form XObject resource dictionaries from a <c>/Resources</c> dict's <c>/XObject</c>.
        ///     Skips already-seen indirect references (cycle detection) and non-Form entries.
        ///     Shared by <see cref="PageColorSpaceResolver" />, <see cref="PageShadingResolver" />.
        /// </summary>
        internal IEnumerable<PdfDictionary?> GetFormXObjectResources(
            PdfDictionary? resources,
            ISet<int> seen
        )
        {
            var xObjDict = ResolveDict(core, resources?[PdfName.XObject]);
            if (xObjDict is null)
                yield break;

            foreach (var (_, value) in xObjDict.Entries)
            {
                if (value is PdfIndirectReference r && !seen.Add(r.ObjectNumber))
                    continue;

                var stream = ResolveStream(core, value);
                if (stream?.Dictionary.GetName(PdfName.Subtype.Value) != PdfConstants.XObjectForm)
                    continue;

                yield return ResolveDict(core, stream.Dictionary[PdfName.Resources]);
            }
        }
    }

    extension(PdfObject? obj)
    {
        internal double ReadIntOrReal(double fallback = 0) =>
            (double)obj.ReadIntOrRealNullable(fallback)!;

        internal double? ReadIntOrRealNullable(double? fallback = null) => obj switch
        {
            PdfInteger i => i.Value,
            PdfReal r => r.Value,
            _ => fallback
        };

        internal float ReadFloat(float fallback = 0) => (float)obj.ReadIntOrReal(fallback);

        internal long ReadLong(long fallback = 0) => (long)obj.ReadIntOrReal(fallback);

        internal int ReadInt(int fallback = 0) => (int)obj.ReadIntOrReal(fallback);

        internal float[]? ReadFloatArray() => obj is PdfArray a
            ? [.. a.Elements.Select(static x => x.ReadFloat())]
            : null;

        internal double[]? ReadDoubleArray() => obj is PdfArray a
            ? [.. a.Elements.Select(static x => x.ReadIntOrReal())]
            : null;
    }

    extension(PdfStream form)
    {
        internal double[] GetFormBBox() => form.Dictionary[PdfName.BBox] is not PdfArray bbox || bbox.Elements.Count < 4
            ? [0, 0, 1, 1]
            :
            [
                bbox.Elements[0].ReadIntOrReal(),
                bbox.Elements[1].ReadIntOrReal(),
                bbox.Elements[2].ReadIntOrReal(),
                bbox.Elements[3].ReadIntOrReal()
            ];

        internal double[] GetFormMatrix() => form.Dictionary[PdfName.Matrix] is not PdfArray m || m.Elements.Count < 6
            ? [1, 0, 0, 1, 0, 0]
            :
            [
                m.Elements[0].ReadIntOrReal(),
                m.Elements[1].ReadIntOrReal(),
                m.Elements[2].ReadIntOrReal(),
                m.Elements[3].ReadIntOrReal(),
                m.Elements[4].ReadIntOrReal(),
                m.Elements[5].ReadIntOrReal()
            ];
    }

    // Resolves the /ColorSpace entry to a canonical name string.
    // Handles both direct names (/DeviceRGB) and arrays ([/ICCBased <stream>],
    // [/Indexed /DeviceRGB …]) by reading the base-space name or channel count.
    extension(PdfDocumentCore core)
    {
        internal string? ReadColorSpace(PdfDictionary dict)
        {
            var csObj = dict[PdfName.ColorSpace.Value];

            switch (csObj)
            {
                case PdfName name:
                    return name.Value;
                case PdfIndirectReference r:
                    csObj = core.ResolveIndirect(r.ObjectNumber).Value;
                break;
            }

            if (csObj is not PdfArray { Count: >= 1 } arr)
                return null;

            var kind = (arr[0] as PdfName)?.Value;

            switch (kind)
            {
                case PdfConstants.IccBased when arr.Count >= 2:
                {
                    // The ICC stream's /N entry gives the number of color channels.
                    var iccStream = arr[1] is PdfIndirectReference iccRef
                        ? core.ResolveIndirect(iccRef.ObjectNumber).Value as PdfStream
                        : arr[1] as PdfStream;
                    var n = (int)(iccStream?.Dictionary.Get<PdfInteger>(PdfName.N)?.Value ?? 0);
                    return n switch { 1 => PdfConstants.DeviceGray, 3 => PdfConstants.DeviceRgb, 4 => PdfConstants.DeviceCmyk, _ => null };
                }
                case PdfConstants.Indexed when arr.Count >= 2:
                    return (arr[1] as PdfName)?.Value; // return base space
            }

            return null;
        }

        internal string? ResolveBaseSpaceName(PdfObject? obj)
        {
            if (obj is PdfIndirectReference r)
                obj = core.ResolveIndirect(r.ObjectNumber).Value;

            switch (obj)
            {
                case PdfName n:
                    return n.Value;
                case PdfArray { Count: >= 1 } arr:
                {
                    var kind = (arr[0] as PdfName)?.Value;
                    switch (kind)
                    {
                        case PdfConstants.IccBased when arr.Count >= 2:
                        {
                            var iccStream = arr[1] is PdfIndirectReference iccRef
                                ? core.ResolveIndirect(iccRef.ObjectNumber).Value as PdfStream
                                : arr[1] as PdfStream;
                            var nn = (int)(iccStream?.Dictionary.Get<PdfInteger>(PdfName.N)?.Value ?? 0);
                            return nn switch { 1 => PdfConstants.DeviceGray, 3 => PdfConstants.DeviceRgb, 4 => PdfConstants.DeviceCmyk, _ => null };
                        }
                        case PdfConstants.CalRgb or PdfConstants.Lab:
                            return PdfConstants.DeviceRgb;
                        case PdfConstants.CalGray:
                            return PdfConstants.DeviceGray;
                    }

                    break;
                }
            }

            return null;
        }
    }

    // Resolves the base colour space of an Indexed space to a Device* name.
}
