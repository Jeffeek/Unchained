using System.Buffers;
using System.Text;
using Unchained.Drawing.Primitives;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;
using Unchained.Pdf.Writing;

namespace Unchained.Pdf.Engine;

/// <summary>
///     Removes from one page's content everything that is painted inside the regions: glyphs, image
///     samples, vector paths, and the same inside form XObjects and soft masks (ISO 32000-1 §12.5.6.23).
/// </summary>
internal sealed class ContentRedactor(PdfDocumentCore core, ObjectGraphBuilder builder, IReadOnlyList<ContentRedactor.Box> regions)
{
    private const double Tolerance = 1e-3;

    /// <summary>The number of removed items; zero means that nothing is painted in the regions.</summary>
    internal int Removed { get; private set; }

    /// <summary>Marked-content ids whose content was changed.</summary>
    internal HashSet<long> RemovedContentIds { get; } = [];

    /// <summary>XObjects that were replaced or removed; they must not stay in the file unless something else draws them.</summary>
    internal HashSet<int> Replaced { get; } = [];

    /// <summary>Rewrites <paramref name="contents" /> of a page and returns the new content stream and resources.</summary>
    internal (byte[] Content, PdfDictionary Resources) RewritePage(PdfDictionary page, PdfObject? contents)
    {
        var result = Rewrite(
            contents is null ? default : PageContentReader.DecodeContents(core, contents),
            core.GetInherited(page, PdfName.Resources) as PdfDictionary,
            new ContentState.Values(),
            0
        );
        return (result.Content, result.Resources);
    }

    // ── Content streams ───────────────────────────────────────────────────────────

    private Result Rewrite(ReadOnlyMemory<byte> data, PdfDictionary? resources, ContentState.Values initial, int depth)
    {
        if (depth > PdfConstants.MaxFormXObjectDepth)
            throw new PdfException("form XObjects are nested too deep.");

        var state = new ContentState(core, resources, initial);
        var stream = new Stream(state, resources);
        var before = Removed;
        foreach (var op in ContentStreamParser.Parse(data))
        {
            var removed = Removed;
            state.Apply(op);
            Process(op, stream, depth);
            if (Removed > removed)
                stream.Marks.ForEach(static m => m.Touched = true);
            if (op.Name == "EMC")
                CloseMark(stream);
        }

        FlushPath(stream, null);
        while (stream.Marks.Count > 0)
            CloseMark(stream);

        // Leave the outer graphics state untouched for whatever follows.
        for (var i = 0; i < state.SavedCount; i++)
            stream.Output.Add(new ContentOperator("Q", []));

        return new Result(Serialize(stream.Output), stream.BuildResources(core), Removed > before, stream.Used);
    }

    private void Process(ContentOperator op, Stream stream, int depth)
    {
        switch (op.Name)
        {
            case "q":
                stream.Depth++;
                stream.Output.Add(op);
            break;
            case "Q":
                // One Q too many would undo the state around this content.
                if (stream.Depth > 0)
                {
                    stream.Depth--;
                    stream.Output.Add(op);
                }

            break;
            case "BMC" or "BDC":
                stream.Marks.Add(new Mark(stream.Output.Count));
                stream.Output.Add(op);
            break;
            case "BT" or "Td" or "TD" or "Tm" or "T*":
                stream.UnknownMove = 0;
                stream.Output.Add(op);
            break;
            case "Tj" or "'" when op.Operands is [PdfString text, ..]:
                ShowText(op, [text], stream);
            break;
            case "\"" when op.Operands is [_, _, PdfString text, ..]:
                ShowText(op, [text], stream);
            break;
            case "TJ" when op.Operands is [PdfArray parts, ..]:
                ShowText(op, parts.Elements, stream);
            break;
            case "Do" when op.Operands is [PdfName name, ..]:
                DrawXObject(op, name.Value, stream, depth);
            break;
            case "BI":
                DrawInlineImage(op, stream);
            break;
            case "gs" when op.Operands is [PdfName name, ..]:
                if (RewriteSoftMask(name.Value, stream, depth) is { } copy)
                    stream.Output.Add(new ContentOperator("gs", [copy]));
                else
                {
                    _ = stream.Used.Add((PdfName.ExtGState.Value, name.Value));
                    stream.Output.Add(op);
                }

            break;
            case "m" or "l" or "c" or "v" or "y" or "h" or "re" or "W" or "W*":
                stream.Path.Add(op, stream.State.Current.Ctm);
            break;
            case "S" or "s" or "f" or "F" or "f*" or "B" or "B*" or "b" or "b*" or "n":
                FlushPath(stream, op);
            break;
            case "DP" when op.Operands is [_, PdfName name, ..]:
                _ = stream.Used.Add(("Properties", name.Value));
                stream.Output.Add(op);
            break;
            default:
                stream.Output.Add(op);
            break;
        }
    }

    // ── Text (§9.4) ───────────────────────────────────────────────────────────────

    private void ShowText(ContentOperator op, IEnumerable<PdfObject> elements, Stream stream)
    {
        var state = stream.State;
        var font = state.Current.Font;
        var size = state.Current.FontSize;
        if (op.Name is "'" or "\"")
            stream.UnknownMove = 0;

        var parts = new List<PdfObject>();
        var kept = new List<byte>();
        var adjustment = 0.0;
        var changed = false;

        foreach (var element in elements)
        {
            if (element is not PdfString text)
            {
                state.AdvanceNumber(element.ReadIntOrReal());
                Adjust(element.ReadIntOrReal());
                continue;
            }

            var rest = text.Bytes.Span;
            if (!font.IsKnown)
            {
                // The codes cannot be read, so assume the widest case: one em for every byte.
                stream.UnknownMove += rest.Length;
                if (Touches(font.Vertical
                        ? TextBox(state, -0.5, -stream.UnknownMove, 0.5, 0)
                        : TextBox(state, 0, font.Descent, stream.UnknownMove, font.Ascent)))
                    throw new PdfException("text in an encoding that is not supported can reach the region.");

                KeepBytes(rest);
                continue;
            }

            while (!rest.IsEmpty)
            {
                var glyph = font.Next(rest);
                // A mark without a width is drawn over its neighbour.
                var (left, right) = glyph.Width == 0 ? (-0.5, 0.5) : (glyph.X, glyph.X + glyph.Width);
                var touched = Touches(TextBox(state, left, glyph.Y + font.Descent, right, glyph.Y + font.Ascent));
                if (stream.UnknownMove > 0 && Touches(TextBox(state, left, glyph.Y + font.Descent, right + stream.UnknownMove, glyph.Y + font.Ascent)))
                    throw new PdfException("text behind an encoding that is not supported can reach the region.");

                var move = state.AdvanceGlyph(glyph);
                if (touched)
                {
                    changed = true;
                    Removed++;
                    Adjust(size == 0 ? 0 : -1000 * move / size);
                }
                else
                    KeepBytes(rest[..glyph.Length]);

                rest = rest[glyph.Length..];
            }
        }

        if (!changed)
        {
            stream.Output.Add(op);
            return;
        }

        FlushKept();
        FlushAdjustment();

        // The show operator is replaced, but its line move and spacing stay (§9.4.3, Table 109).
        if (op.Name == "\"")
        {
            stream.Output.Add(new ContentOperator("Tw", [op.Operands[0]]));
            stream.Output.Add(new ContentOperator("Tc", [op.Operands[1]]));
        }

        if (op.Name is "'" or "\"")
            stream.Output.Add(new ContentOperator("T*", []));
        stream.Output.Add(new ContentOperator("TJ", [new PdfArray(parts)]));
        return;

        void KeepBytes(ReadOnlySpan<byte> bytes)
        {
            FlushAdjustment();
            kept.AddRange(bytes);
        }

        void Adjust(double thousandths)
        {
            FlushKept();
            adjustment += thousandths;
        }

        void FlushKept()
        {
            if (kept.Count > 0)
                parts.Add(new PdfString(kept.ToArray(), true));
            kept.Clear();
        }

        void FlushAdjustment()
        {
            if (Math.Abs(adjustment) > 1e-6)
                parts.Add(new PdfReal(Math.Round(adjustment, 4)));
            adjustment = 0;
        }
    }

    private static (double X, double Y)[] TextBox(ContentState state, double left, double bottom, double right, double top) =>
        Quad(state.GlyphMatrix, left, bottom, right, top);

    // ── Marked content and replacement text (§14.6, §14.9.4) ──────────────────────

    private void CloseMark(Stream stream)
    {
        if (stream.Marks.Count == 0)
            return;

        var mark = stream.Marks[^1];
        stream.Marks.RemoveAt(stream.Marks.Count - 1);
        if (stream.Output[mark.Index].Operands is not [var tag, var argument, ..])
            return;

        var named = argument is PdfName name ? stream.State.Resource(PdfName.Get("Properties"), name.Value) : argument;
        var properties = named as PdfDictionary;
        if (mark.Touched && core.ResolveAny(properties?[PdfName.MCID]) is PdfInteger id)
            _ = RemovedContentIds.Add(id.Value);
        if (!mark.Touched || properties is null || StripText(properties) is not { } stripped)
        {
            if (argument is PdfName used)
                _ = stream.Used.Add(("Properties", used.Value));
            return;
        }

        Removed++;
        stream.Output[mark.Index] = new ContentOperator(
            "BDC",
            [tag, argument is PdfName ? stream.AddResource("Properties", builder.Add(stripped).ToReference()) : stripped]
        );
    }

    /// <summary>A copy without the texts that restate the content, or null when there are none.</summary>
    internal static PdfDictionary? StripText(PdfDictionary dict) => Without(dict, PdfName.ActualText.Value, PdfName.Alt.Value, "E", PdfName.T.Value);

    /// <summary>A copy without <paramref name="keys" />, or null when none of them is present.</summary>
    internal static PdfDictionary? Without(PdfDictionary dict, params ReadOnlySpan<string> keys)
    {
        var entries = new Dictionary<string, PdfObject>(dict.Entries);
        foreach (var key in keys)
            _ = entries.Remove(key);
        return entries.Count == dict.Entries.Count ? null : new PdfDictionary(entries);
    }

    // ── XObjects and images (§8.8 - §8.10) ────────────────────────────────────────

    private void DrawXObject(ContentOperator op, string name, Stream stream, int depth)
    {
        var entry = core.ResolveDict(stream.Resources?[PdfName.XObject])?[name];
        if (core.ResolveAny(entry) is not PdfStream xObject)
        {
            stream.Output.Add(op); // draws nothing
            return;
        }

        PdfStream? replacement;
        if (xObject.Dictionary.IsSubtype("Image"))
        {
            var placement = PlaceImage(stream.State.Current.Ctm);
            replacement = placement == Placement.Partly ? RedactImage(xObject, stream.State.Current.Ctm, stream.Resources) : null;
            if (placement == Placement.Outside || (placement == Placement.Partly && replacement is null))
            {
                Keep();
                return;
            }
        }
        else
        {
            replacement = RewriteForm(xObject, stream, depth);
            if (replacement is null)
            {
                Keep();
                return;
            }
        }

        Removed++;
        if (entry is PdfIndirectReference reference)
            _ = Replaced.Add(reference.ObjectNumber);
        if (replacement is null)
            return;

        var copy = stream.AddResource(PdfName.XObject.Value, builder.Add(replacement).ToReference());
        stream.Output.Add(new ContentOperator("Do", [copy]));
        return;

        void Keep()
        {
            _ = stream.Used.Add((PdfName.XObject.Value, name));
            stream.Output.Add(op);
        }
    }

    // Null when the form paints nothing in the regions.
    private PdfStream? RewriteForm(PdfStream form, Stream stream, int depth)
    {
        var own = core.ResolveDict(form.Dictionary[PdfName.Resources]);
        var current = stream.State.Current;
        var matrix = core.ResolveAny(form.Dictionary[PdfName.Matrix]).ReadDoubleArray() is { Length: >= 6 } m ? m : Matrix2D.Identity();
        var result = Rewrite(core.DecodeStream(form), own ?? stream.Resources, current with { Ctm = Matrix2D.Multiply(matrix, current.Ctm) }, depth + 1);
        if (own is null)
            stream.Used.UnionWith(result.Used);
        if (!result.Changed)
            return null;

        var entries = Without(form.Dictionary, PdfName.Filter.Value, PdfName.DecodeParms.Value, PdfName.Metadata.Value, "PieceInfo") ?? form.Dictionary;
        return Compress(
            new PdfDictionary(new Dictionary<string, PdfObject>(entries.Entries) { [PdfName.Resources.Value] = result.Resources }),
            result.Content
        );
    }

    private PdfName? RewriteSoftMask(string name, Stream stream, int depth)
    {
        if (stream.State.Resource(PdfName.ExtGState, name) is not PdfDictionary gs ||
            core.ResolveDict(gs[PdfName.SMask]) is not { } mask ||
            core.ResolveStream(mask[PdfName.G]) is not { } group ||
            RewriteForm(group, stream, depth) is not { } copy)
            return null;

        var newMask = new PdfDictionary(new Dictionary<string, PdfObject>(mask.Entries) { [PdfName.G.Value] = builder.Add(copy).ToReference() });
        return stream.AddResource(
            PdfName.ExtGState.Value,
            new PdfDictionary(new Dictionary<string, PdfObject>(gs.Entries) { [PdfName.SMask.Value] = newMask })
        );
    }

    private void DrawInlineImage(ContentOperator op, Stream stream)
    {
        if (op.Operands is not [.., PdfStream image])
            return; // the bare BI keyword; the image follows as an operator of its own

        var placement = PlaceImage(stream.State.Current.Ctm);
        var replacement = placement == Placement.Partly ? RedactImage(image, stream.State.Current.Ctm, stream.Resources) : null;
        if (placement == Placement.Outside || (placement == Placement.Partly && replacement is null))
        {
            stream.Output.Add(op);
            return;
        }

        Removed++;
        if (replacement is null)
            return;

        // An inline colour space can be the name of a resource; an XObject cannot use that.
        var entries = new Dictionary<string, PdfObject>(replacement.Dictionary.Entries) { [PdfName.Type.Value] = PdfName.XObject, [PdfName.Subtype.Value] = PdfName.Get("Image") };
        if (entries.GetValueOrDefault(PdfName.ColorSpace.Value) is PdfName space && stream.State.Resource(PdfName.ColorSpace, space.Value) is { } resolved)
            entries[PdfName.ColorSpace.Value] = resolved;
        var name = stream.AddResource(PdfName.XObject.Value, builder.Add(new PdfStream(new PdfDictionary(entries), replacement.Data)).ToReference());
        stream.Output.Add(new ContentOperator("Do", [name]));
    }

    private Placement PlaceImage(double[] ctm)
    {
        var quad = Quad(ctm, 0, 0, 1, 1);
        if (!Touches(quad))
            return Placement.Outside;

        // An image without an area has no position for its samples, so it goes as a whole.
        return Math.Abs((ctm[0] * ctm[3]) - (ctm[1] * ctm[2])) < 1e-9 || IsInside(quad, 0) ? Placement.Inside : Placement.Partly;
    }

    // Overwrites the samples in the regions; null when they are all zero already.
    private PdfStream? RedactImage(PdfStream image, double[] ctm, PdfDictionary? resources)
    {
        var dict = image.Dictionary;
        var width = core.ResolveAny(dict[PdfName.Width]).ReadInt();
        var height = core.ResolveAny(dict[PdfName.Height]).ReadInt();
        if (width <= 0 || height <= 0)
            throw new PdfException("an image in the region has no valid size.");
        if (core.ResolveAny(dict["SMaskInData"]).ReadInt() != 0)
            throw new PdfException("an image in the region has a soft mask in its JPEG 2000 data.");

        var isMask = core.ResolveAny(dict["ImageMask"]) is PdfBoolean { Value: true };
        var components = isMask ? 1 : ComponentCount(core.ResolveAny(dict[PdfName.ColorSpace]), resources);
        var bits = isMask ? 1 : core.ResolveAny(dict[PdfName.BitsPerComponent]).ReadInt(8);
        var samples = core.DecodeStream(image).ToArray();

        var filters = core.ResolveAny(dict[PdfName.Filter]);
        if (((filters as PdfArray)?.Elements.LastOrDefault() ?? filters) is { } last && core.ResolveAny(last) is PdfName { Value: "DCTDecode" or "DCT" or "JPXDecode" })
        {
            // These decoders always give three bytes per pixel.
            bits = 8;
            if (samples.Length != (long)width * height * 3 || components is not (0 or 1 or 3))
                throw new PdfException("an image in the region has a colour format that is not supported.");
            if (components == 1)
                samples = [.. Enumerable.Range(0, width * height).Select(i => samples[i * 3])];
            if (components == 0)
                components = 3;
        }

        if (components == 0 || bits is not (1 or 2 or 4 or 8 or 16))
            throw new PdfException("an image in the region has a colour format that is not supported.");

        var stride = (((long)width * components * bits) + 7) / 8;
        if (stride * height > Array.MaxLength)
            throw new PdfException("an image in the region is too large.");
        Array.Resize(ref samples, (int)(stride * height));

        var changed = ClearSamples(samples, width, height, components * bits, (int)stride, ctm);
        var entries = new Dictionary<string, PdfObject>(dict.Entries) { [PdfName.BitsPerComponent.Value] = new PdfInteger(bits) };
        foreach (var key in (ReadOnlySpan<string>)[PdfName.Filter.Value, PdfName.DecodeParms.Value, "Alternates", "OPI", PdfName.Metadata.Value])
            _ = entries.Remove(key);
        if (!isMask && dict[PdfName.ColorSpace] is null)
            entries[PdfName.ColorSpace.Value] = PdfName.Get(PdfConstants.DeviceRgb);

        foreach (var key in (ReadOnlySpan<string>)[PdfName.SMask.Value, "Mask"])
        {
            if (core.ResolveStream(dict[key]) is not { } mask || RedactImage(mask, ctm, resources) is not { } redacted)
                continue;

            changed = true;
            entries[key] = builder.Add(redacted).ToReference();
            if (dict[key] is PdfIndirectReference reference)
                _ = Replaced.Add(reference.ObjectNumber);
        }

        return changed ? Compress(new PdfDictionary(entries), samples) : null;
    }

    // Maps every region into the pixel grid and clears the pixels that it touches.
    private bool ClearSamples(byte[] samples, int width, int height, int bitsPerPixel, int stride, double[] ctm)
    {
        var det = (ctm[0] * ctm[3]) - (ctm[1] * ctm[2]);
        double[] inverse =
        [
            ctm[3] / det * width, ctm[1] / det * height, -ctm[2] / det * width, -ctm[0] / det * height,
            ((ctm[2] * ctm[5]) - (ctm[3] * ctm[4])) / det * width, (1 - (((ctm[1] * ctm[4]) - (ctm[0] * ctm[5])) / det)) * height
        ];

        var changed = false;
        foreach (var region in regions)
        {
            var quad = Quad(inverse, region.Left, region.Bottom, region.Right, region.Top);
            var bounds = Box.Around(quad);
            var lastRow = Math.Min(height - 1, Math.Ceiling(bounds.Top));
            var lastColumn = Math.Min(width - 1, Math.Ceiling(bounds.Right));
            for (var row = (int)Math.Max(0, Math.Floor(bounds.Bottom)); row <= lastRow; row++)
            {
                for (var column = (int)Math.Max(0, Math.Floor(bounds.Left)); column <= lastColumn; column++)
                {
                    if (!new Box(column, row, column + 1, row + 1).Touches(quad))
                        continue;

                    var start = ((long)row * stride * 8) + ((long)column * bitsPerPixel);
                    for (var bit = start; bit < start + bitsPerPixel;)
                    {
                        // Whole bytes when possible, single bits otherwise.
                        var (mask, count) = bit % 8 == 0 && start + bitsPerPixel - bit >= 8 ? (0xFF, 8) : (0x80 >> (int)(bit % 8), 1);
                        ref var cell = ref samples[bit / 8];
                        changed |= (cell & mask) != 0;
                        cell = (byte)(cell & ~mask);
                        bit += count;
                    }
                }
            }
        }

        return changed;
    }

    // Zero for a colour space that is missing or unknown.
    private int ComponentCount(PdfObject? space, PdfDictionary? resources)
    {
        switch (space)
        {
            case PdfName name:
                return name.Value switch
                {
                    PdfConstants.DeviceGray or PdfConstants.CalGray => 1,
                    PdfConstants.DeviceRgb or PdfConstants.CalRgb => 3,
                    PdfConstants.DeviceCmyk => 4,
                    _ => core.ResolveAny(core.ResolveDict(resources?[PdfName.ColorSpace])?[name]) is PdfArray a ? ComponentCount(a, null) : 0
                };
            case PdfArray { Count: > 0 } array:
                return (core.ResolveAny(array[0]) as PdfName)?.Value switch
                {
                    PdfConstants.CalGray or PdfConstants.Separation or PdfConstants.Indexed => 1,
                    PdfConstants.CalRgb or PdfConstants.Lab => 3,
                    PdfConstants.IccBased when array.Count > 1 => core.ResolveAny(core.ResolveStream(array[1])?.Dictionary[PdfName.N]).ReadInt(),
                    PdfConstants.DeviceN when array.Count > 1 => (core.ResolveAny(array[1]) as PdfArray)?.Count ?? 0,
                    _ when array.Count == 1 => ComponentCount(core.ResolveAny(array[0]), resources),
                    _ => 0
                };
            default:
                return 0;
        }
    }

    // ── Vector paths (§8.5) ───────────────────────────────────────────────────────

    // Removes the subpaths that lie completely inside a region. `paint` is null when the path was never painted.
    private void FlushPath(Stream stream, ContentOperator? paint)
    {
        var path = stream.Path;
        var all = path.Subpaths.SelectMany(static s => s.Operators).ToList();
        var state = stream.State.Current;
        if (paint is null or { Name: "n" } || !path.Subpaths.Any(s => s.Corners.Count > 0 && Touches(Box.Around(s.Corners).Corners)))
            stream.Output.AddRange(all.Concat(path.Clip).Append(paint).OfType<ContentOperator>());
        else
        {
            if (paint.Name is not ("S" or "s") && state.FillPattern is { } pattern &&
                core.ResolveAny(core.ResolveDict(stream.Resources?[PdfName.Pattern])?[pattern]) is PdfStream cell &&
                ContentStreamParser.Parse(core.DecodeStream(cell)).Any(static o => o.Name is "Tj" or "TJ" or "'" or "\"" or "Do" or "BI"))
                throw new PdfException("a pattern with text or images is painted in the region.");

            var stroke = paint.Name is "f" or "F" or "f*" ? 0 : state.LineWidth / 2 * Math.Max(Vector2D.Magnitude(state.Ctm[0], state.Ctm[1]), Vector2D.Magnitude(state.Ctm[2], state.Ctm[3]));
            var kept = path.Subpaths.Where(s => !IsInside(s.Corners, stroke)).ToList();
            Removed += path.Subpaths.Count - kept.Count;
            var clip = path.Clip.Count > 0 && kept.Count < path.Subpaths.Count;
            if (kept.Count > 0)
                stream.Output.AddRange(kept.SelectMany(static s => s.Operators).Concat(clip ? [] : path.Clip).Append(paint));
            if (clip) // the clip still needs the whole path
                stream.Output.AddRange(all.Concat(path.Clip).Append(new ContentOperator("n", [])));
        }

        path.Subpaths.Clear();
        path.Clip.Clear();
    }

    // ── Geometry ──────────────────────────────────────────────────────────────────

    private static (double X, double Y)[] Quad(double[] m, double left, double bottom, double right, double top) =>
        [Matrix2D.Transform(m, left, bottom), Matrix2D.Transform(m, right, bottom), Matrix2D.Transform(m, right, top), Matrix2D.Transform(m, left, top)];

    private bool Touches(IReadOnlyList<(double X, double Y)> shape) => regions.Any(r => r.Touches(shape));

    private bool IsInside(IReadOnlyList<(double X, double Y)> points, double margin) =>
        regions.Any(r => points.All(p => p.X - margin >= r.Left - Tolerance && p.X + margin <= r.Right + Tolerance && p.Y - margin >= r.Bottom - Tolerance && p.Y + margin <= r.Top + Tolerance));

    // ── Output ────────────────────────────────────────────────────────────────────

    internal static PdfStream Compress(PdfDictionary dict, byte[] data) => new(
        new PdfDictionary(new Dictionary<string, PdfObject>(dict.Entries) { [PdfName.Filter.Value] = PdfName.FlateDecode }),
        DocumentOptimizer.Compress(data)
    );

    private static byte[] Serialize(IEnumerable<ContentOperator> operators)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new PdfWriter(buffer);
        foreach (var op in operators)
        {
            if (op.Operands is [.., PdfStream image])
            {
                buffer.Write("BI"u8);
                foreach (var (key, value) in image.Dictionary.Entries)
                {
                    writer.WriteValue(PdfName.Get(key));
                    buffer.Write(" "u8);
                    writer.WriteValue(value);
                }

                buffer.Write(" ID "u8);
                buffer.Write(image.Data.Span);
                buffer.Write("\nEI\n"u8);
                continue;
            }

            foreach (var operand in op.Operands)
            {
                writer.WriteValue(operand);
                buffer.Write(" "u8);
            }

            buffer.Write(Encoding.Latin1.GetBytes(op.Name));
            buffer.Write("\n"u8);
        }

        return buffer.WrittenSpan.ToArray();
    }

    private enum Placement { Outside, Partly, Inside }

    private sealed record Result(byte[] Content, PdfDictionary Resources, bool Changed, HashSet<(string Category, string Name)> Used);

    private sealed class Mark(int index)
    {
        internal int Index { get; } = index;
        internal bool Touched { get; set; }
    }

    // One content stream while it is rewritten.
    private sealed class Stream(ContentState state, PdfDictionary? resources)
    {
        private readonly Dictionary<string, Dictionary<string, PdfObject>> _added = [];

        internal ContentState State { get; } = state;
        internal PdfDictionary? Resources { get; } = resources;
        internal List<ContentOperator> Output { get; } = [];
        internal List<Mark> Marks { get; } = [];

        /// <summary>Resources that this content still names, for the categories that can hold removed content.</summary>
        internal HashSet<(string Category, string Name)> Used { get; } = [];

        internal PathBuffer Path { get; } = new();
        internal int Depth { get; set; }

        /// <summary>How far, in ems, the text position may really be ahead because of text that cannot be measured.</summary>
        internal double UnknownMove { get; set; }

        internal PdfName AddResource(string category, PdfObject value)
        {
            if (!_added.TryGetValue(category, out var entries))
                _added[category] = entries = [];
            var name = $"Redacted{_added.Values.Sum(static e => e.Count)}";
            while (State.Resource(PdfName.Get(category), name) is not null)
                name += "_";
            entries[name] = value;
            _ = Used.Add((category, name));
            return PdfName.Get(name);
        }

        internal PdfDictionary BuildResources(PdfDocumentCore core)
        {
            var result = new Dictionary<string, PdfObject>(Resources?.Entries ?? new Dictionary<string, PdfObject>());
            foreach (var category in (ReadOnlySpan<string>)[PdfName.XObject.Value, PdfName.ExtGState.Value, "Properties"])
            {
                var entries = new Dictionary<string, PdfObject>(core.ResolveDict(result.GetValueOrDefault(category))?.Entries ?? new Dictionary<string, PdfObject>());
                foreach (var (name, value) in _added.GetValueOrDefault(category) ?? [])
                    entries[name] = value;
                // Removed content must not stay reachable through a name that is no longer used.
                foreach (var name in entries.Keys.Where(name => !Used.Contains((category, name))).ToList())
                    _ = entries.Remove(name);
                if (entries.Count > 0)
                    result[category] = new PdfDictionary(entries);
                else
                    _ = result.Remove(category);
            }

            return new PdfDictionary(result);
        }
    }

    private sealed class PathBuffer
    {
        internal List<(List<ContentOperator> Operators, List<(double X, double Y)> Corners)> Subpaths { get; } = [];
        internal List<ContentOperator> Clip { get; } = [];

        internal void Add(ContentOperator op, double[] ctm)
        {
            if (op.Name is "W" or "W*")
            {
                Clip.Add(op);
                return;
            }

            if (Subpaths.Count == 0 || op.Name is "m" or "re")
                Subpaths.Add(([], []));
            var (operators, corners) = Subpaths[^1];
            operators.Add(op);
            var n = op.Operands;
            if (op.Name == "re" && n.Count >= 4)
            {
                var (x, y) = (n[0].ReadIntOrReal(), n[1].ReadIntOrReal());
                corners.AddRange(Quad(ctm, x, y, x + n[2].ReadIntOrReal(), y + n[3].ReadIntOrReal()));
                return;
            }

            // A curve stays inside its control points.
            for (var i = 0; i + 1 < n.Count; i += 2)
                corners.Add(Matrix2D.Transform(ctm, n[i].ReadIntOrReal(), n[i + 1].ReadIntOrReal()));
        }
    }

    /// <summary>An upright rectangle.</summary>
    internal readonly record struct Box(double Left, double Bottom, double Right, double Top)
    {
        internal (double X, double Y)[] Corners => [(Left, Bottom), (Right, Bottom), (Right, Top), (Left, Top)];

        internal static Box Around(IReadOnlyCollection<(double X, double Y)> points) =>
            new(points.Min(static p => p.X), points.Min(static p => p.Y), points.Max(static p => p.X), points.Max(static p => p.Y));

        // Separating-axis test for a convex shape; a shared edge does not count as touching.
        internal bool Touches(IReadOnlyList<(double X, double Y)> shape)
        {
            if (IsApart(shape, 1, 0) || IsApart(shape, 0, 1))
                return false;

            for (var i = 0; i < shape.Count; i++)
            {
                var (dx, dy) = (shape[(i + 1) % shape.Count].X - shape[i].X, shape[(i + 1) % shape.Count].Y - shape[i].Y);
                var length = Vector2D.Magnitude(dx, dy);
                if (dx != 0 && dy != 0 && length > Tolerance && IsApart(shape, -dy / length, dx / length))
                    return false;
            }

            return true;
        }

        private bool IsApart(IReadOnlyList<(double X, double Y)> shape, double nx, double ny)
        {
            var (min, max) = (double.PositiveInfinity, double.NegativeInfinity);
            for (var i = 0; i < shape.Count; i++)
            {
                var p = (shape[i].X * nx) + (shape[i].Y * ny);
                if (double.IsNaN(p))
                    return false; // cannot be placed, so count it as touching
                min = Math.Min(min, p);
                max = Math.Max(max, p);
            }

            var low = Math.Min(Left * nx, Right * nx) + Math.Min(Bottom * ny, Top * ny);
            var high = Math.Max(Left * nx, Right * nx) + Math.Max(Bottom * ny, Top * ny);
            return max <= low + Tolerance || min >= high - Tolerance;
        }
    }
}
