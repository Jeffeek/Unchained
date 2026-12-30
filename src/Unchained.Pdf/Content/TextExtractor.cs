using System.Text;
using Unchained.Drawing.Primitives;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Content;

/// <summary>
///     Walks the content of a page and its form XObjects and collects the shown text with its position
///     (ISO 32000-1 §9.10, §14.8.2, §14.9.4).
/// </summary>
internal sealed class TextExtractor
{
    // Spans whose Y coordinates differ by less than this threshold are merged into one line.
    private const double LineThreshold = 2.0;

    // A gap wider than this part of the font size separates words; smaller ones are kerning.
    private const double SpaceThreshold = 0.2;

    private const int MaxOperators = 1_000_000;
    private const int MaxTreeDepth = 64;

    private readonly PdfDocumentCore _core;
    private readonly HashSet<PdfDictionary> _replacedElements = new(ReferenceEqualityComparer.Instance);
    private readonly List<TextSpan> _spans = [];
    private int _budget = MaxOperators;
    private Turned? _lastTurned;
    private Replacement? _replacement;

    private TextExtractor(PdfDocumentCore core) => _core = core;

    /// <summary>Returns the text of a content stream, top to bottom and left to right.</summary>
    internal static IReadOnlyList<TextSpan> Extract(PdfDocumentCore core, IReadOnlyList<ContentOperator> operators, PdfDictionary? resources, PdfDictionary? page = null)
    {
        var extractor = new TextExtractor(core);
        extractor.Walk(operators, resources, new ContentState.Values(), 0, extractor.FindActualTexts(page));
        return ReadingOrder.SortByLines(extractor._spans);
    }

    private void Walk(IEnumerable<ContentOperator> operators, PdfDictionary? resources, ContentState.Values initial, int depth, Dictionary<long, PdfDictionary> actualTexts)
    {
        var state = new ContentState(_core, resources, initial);
        var marked = 0;
        var replacedAt = 0; // depth of the marked content whose text is replaced
        var inText = false;

        foreach (var op in operators.TakeWhile(_ => _budget-- > 0))
        {
            state.Apply(op);
            switch (op.Name)
            {
                case "BT":
                    inText = true;
                break;
                case "ET":
                    inText = false;
                break;
                case "Tj" or "'" or "\"" when inText && op.Operands is [.., PdfString text]:
                    Show(state, text.Bytes.Span);
                break;
                case "TJ" when inText && op.Operands is [PdfArray items, ..]:
                    foreach (var item in items.Elements)
                    {
                        if (item is PdfString part)
                            Show(state, part.Bytes.Span);
                        else
                            state.AdvanceNumber(item.ReadIntOrReal());
                    }

                break;
                case "BMC" or "BDC":
                    marked++;
                    // The outermost replacement covers everything inside it.
                    if (_replacement is null && ActualText(state, op, actualTexts) is { } actual)
                    {
                        _replacement = new Replacement(actual);
                        replacedAt = marked;
                    }

                break;
                case "EMC" when marked > 0:
                    if (marked-- == replacedAt)
                        EndReplacement();
                break;
                case "Do" when depth < PdfConstants.MaxFormXObjectDepth && op.Operands is [PdfName name, ..] &&
                               state.Resource(PdfName.XObject, name.Value) is PdfStream form && form.Dictionary.IsSubtype(PdfConstants.XObjectForm):
                    WalkForm(state, form, resources, depth);
                break;
            }

            if (marked < replacedAt)
                replacedAt = 0;
        }

        if (replacedAt > 0)
            EndReplacement();
        return;

        void EndReplacement()
        {
            if (_replacement is { First: { } first } replacement)
                // ReSharper disable once BadListLineBreaks
                Add(replacement.Text, first.Start, replacement.End, first.Size, first.Font, first.IsTurned, first.IsVertical);
            _replacement = null;
            replacedAt = 0;
        }
    }

    private void WalkForm(ContentState state, PdfStream form, PdfDictionary? resources, int depth)
    {
        ReadOnlyMemory<byte> data;
        try
        {
            data = _core.DecodeStream(form);
        }
        catch (Exception e) when (e is PdfException or InvalidDataException or NotSupportedException)
        {
            return; // the text around a damaged form is still there
        }

        var matrix = _core.ResolveAny(form.Dictionary[PdfName.Matrix]).ReadDoubleArray() is { Length: >= 6 } m ? m : Matrix2D.Identity();
        Walk(
            ContentStreamParser.Parse(data),
            _core.ResolveDict(form.Dictionary[PdfName.Resources]) ?? resources,
            state.Current with { Ctm = Matrix2D.Multiply(matrix, state.Current.Ctm) },
            depth + 1,
            FindActualTexts(form.Dictionary)
        );
    }

    private string? ActualText(ContentState state, ContentOperator op, Dictionary<long, PdfDictionary> actualTexts)
    {
        if (op.Operands is not [_, var properties, ..])
            return null;

        var dict = properties is PdfName name ? _core.ResolveDict(state.Resource(PdfName.Properties, name.Value)) : _core.ResolveDict(properties);
        if (_core.ResolveAny(dict?[PdfName.ActualText]) is PdfString own)
            return own.ToText();
        if (_core.ResolveAny(dict?[PdfName.MCID]) is not PdfInteger id || !actualTexts.TryGetValue(id.Value, out var element))
            return null;

        // The text stands for all content of the element, so it appears once.
        return _replacedElements.Add(element) ? ((PdfString)_core.ResolveAny(element[PdfName.ActualText])!).ToText() : string.Empty;
    }

    // Finds the structure elements with a replacement text for the marked content of a page or form (§14.7.4.4, §14.9.4).
    private Dictionary<long, PdfDictionary> FindActualTexts(PdfDictionary? holder)
    {
        var result = new Dictionary<long, PdfDictionary>();
        if (_core.ResolveAny(holder?["StructParents"]) is not PdfInteger key || _core.ResolveDict(_core.ResolveDict(_core.Catalog[PdfName.StructTreeRoot])?[PdfName.ParentTree]) is not { } tree)
            return result;

        var elements = Find(tree, 0) as PdfArray;
        for (var id = 0; id < elements?.Count; id++)
        {
            // The outermost text replaces those of the elements inside.
            var element = _core.ResolveDict(elements[id]);
            for (var depth = 0; element is not null && depth < MaxTreeDepth; depth++)
            {
                if (_core.ResolveAny(element[PdfName.ActualText]) is PdfString)
                    result[id] = element;
                element = _core.ResolveDict(element[PdfName.P]);
            }
        }

        return result;

        PdfObject? Find(PdfDictionary node, int depth)
        {
            if (depth > MaxTreeDepth)
                return null;

            if (_core.ResolveAny(node[PdfName.Nums]) is PdfArray numbers)
            {
                for (var i = 0; i + 1 < numbers.Count; i += 2)
                {
                    if (numbers[i] is PdfInteger n && n.Value == key.Value)
                        return _core.ResolveAny(numbers[i + 1]);
                }
            }

            foreach (var kid in (_core.ResolveAny(node[PdfName.Kids]) as PdfArray)?.Elements.Select(_core.ResolveDict).OfType<PdfDictionary>() ?? [])
            {
                if (_core.ResolveAny(kid["Limits"]).ReadDoubleArray() is [var low, var high] && (key.Value < low || key.Value > high))
                    continue;
                if (Find(kid, depth + 1) is { } found)
                    return found;
            }

            return null;
        }
    }

    private void Show(ContentState state, ReadOnlySpan<byte> bytes)
    {
        var before = state.GlyphMatrix;
        var size = Vector2D.Magnitude(before[2], before[3]);
        if (bytes.IsEmpty || size < 1e-6)
            return;

        var font = state.Current.Font;
        var text = new StringBuilder();
        while (!bytes.IsEmpty)
        {
            var glyph = font.Next(bytes);
            _ = text.Append(font.ToText(glyph));
            _ = state.AdvanceGlyph(glyph);
            bytes = bytes[glyph.Length..];
        }

        var after = state.GlyphMatrix;
        var (start, end) = ((before[4], before[5]), (after[4], after[5]));
        var isTurned = font.Vertical || before[0] <= 0 || Math.Abs(before[1]) > 0.01 * before[0];
        var fontName = font.BaseFont.Length > 0 ? font.BaseFont : state.Current.FontName;

        if (_replacement is not null)
        {
            _replacement.First ??= (start, size, fontName, isTurned, font.Vertical);
            _replacement.End = end;
        }
        else if (text.Length > 0)
            // ReSharper disable once BadListLineBreaks
            Add(ToLogicalOrder(text.ToString()), start, end, size, fontName, isTurned, font.Vertical);
    }

    // ReSharper disable once BadListLineBreaks
    private void Add(string text, (double X, double Y) start, (double X, double Y) end, double size, string fontName, bool isTurned, bool isVertical)
    {
        if (text.Length == 0)
            return;

        var (dx, dy) = (end.X - start.X, end.Y - start.Y);
        var width = Vector2D.Magnitude(dx, dy);

        // Sorting by lines works for horizontal text only, so other text is put together in the order it is drawn.
        if (isTurned && _lastTurned is { } last && last.Continues(start, size, fontName) is { } gap)
        {
            var previous = _spans[last.Index];
            var space = gap > SpaceThreshold * size && !EndsWord(previous.Text, text) ? " " : string.Empty;
            _spans[last.Index] = previous with { Text = previous.Text + space + text, Width = previous.Width + Math.Max(0, gap) + width };
            _lastTurned = last with { End = end };
            return;
        }

        _lastTurned = isTurned && width > 0 ? new Turned(_spans.Count, end, (dx / width, dy / width), size, fontName) : null;
        _spans.Add(new TextSpan(text, start.X, start.Y, width, size, fontName) { IsVertical = isVertical });
    }

    // ── Plain text reconstruction from sorted spans ───────────────────────────

    /// <summary>
    ///     Joins sorted spans to plain text: a new line when the baseline changes, a space where there is a visible gap.
    /// </summary>
    internal static string SpansToText(IReadOnlyList<TextSpan> spans)
    {
        var result = new StringBuilder();
        foreach (var block in ReadingOrder.Blocks(spans))
        {
            if (result.Length > 0)
                _ = result.Append('\n');
            AppendBlock(result, block);
        }

        return result.ToString();
    }

    private static void AppendBlock(StringBuilder result, IReadOnlyList<TextSpan> spans)
    {
        for (var i = 0; i < spans.Count;)
        {
            var end = i + 1;
            while (end < spans.Count && !spans[i].IsVertical && Math.Abs(spans[end].Y - spans[end - 1].Y) <= LineThreshold)
                end++;

            if (i > 0)
                _ = result.Append('\n');
            AppendLine(result, [.. spans.Skip(i).Take(end - i).OrderBy(static s => s.X)]);
            i = end;
        }
    }

    private static void AppendLine(StringBuilder result, List<TextSpan> line)
    {
        // Neighbouring spans of a right-to-left script are read from right to left.
        var spaces = new bool[line.Count];
        for (var i = 1; i < line.Count; i++)
            spaces[i] = line[i].X - (line[i - 1].X + line[i - 1].Width) > SpaceThreshold * Math.Max(line[i].FontSize, line[i - 1].FontSize);

        for (var i = 0; i < line.Count;)
        {
            var end = i + 1;
            if (IsRightToLeft(line[i].Text))
            {
                while (end < line.Count && IsRightToLeft(line[end].Text))
                    end++;
            }

            for (var k = i; k < end; k++)
            {
                var index = end - i > 1 ? end - 1 - (k - i) : k;
                var text = line[index].Text;
                var hasGap = k == i ? spaces[i] : end - i > 1 ? spaces[index + 1] : spaces[index];
                if (hasGap && result.Length > 0 && !char.IsWhiteSpace(result[^1]) && !char.IsWhiteSpace(text[0]))
                    _ = result.Append(' ');
                _ = result.Append(text);
            }

            i = end;
        }
    }

    private static bool EndsWord(string before, string after) => char.IsWhiteSpace(before[^1]) || char.IsWhiteSpace(after[0]);

    // ── Right-to-left scripts ─────────────────────────────────────────────────

    // Hebrew, Arabic and their neighbours, and the presentation forms.
    private static bool IsRightToLeft(char c) => c is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFC';

    private static bool IsRightToLeft(string text) => text.Any(IsRightToLeft) && !text.Any(static c => char.IsLetter(c) && !IsRightToLeft(c));

    // Glyphs are drawn from left to right, so such letters arrive in reverse (§14.8.2.3.3). Numbers do not.
    internal static string ToLogicalOrder(string text)
    {
        if (!text.Any(IsRightToLeft))
            return text;

        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (!IsRightToLeft(chars[i]))
                continue;

            var end = i; // the last such letter before the next letter of another script
            for (var k = i + 1; k < chars.Length && (IsRightToLeft(chars[k]) || !char.IsLetter(chars[k])); k++)
                end = IsRightToLeft(chars[k]) ? k : end;

            Array.Reverse(chars, i, end - i + 1);
            for (var k = i; k <= end; k++)
            {
                var digits = k;
                while (digits <= end && char.IsAsciiDigit(chars[digits]))
                    digits++;
                if (digits - k > 1)
                    Array.Reverse(chars, k, digits - k);
                k = Math.Max(k, digits - 1);
            }

            i = end;
        }

        return new string(chars);
    }

    // Marked content whose text is given by /ActualText; it takes the place of the first glyph.
    private sealed class Replacement(string text)
    {
        internal string Text { get; } = text;
        internal ((double X, double Y) Start, double Size, string Font, bool IsTurned, bool IsVertical)? First { get; set; }
        internal (double X, double Y) End { get; set; }
    }

    // The end of the latest text that does not run from left to right.
    private sealed record Turned(int Index, (double X, double Y) End, (double X, double Y) Direction, double Size, string FontName)
    {
        /// <summary>Returns the gap in front of text at <paramref name="start" /> when it continues this one.</summary>
        internal double? Continues((double X, double Y) start, double size, string fontName)
        {
            var (dx, dy) = (start.X - End.X, start.Y - End.Y);
            var along = (dx * Direction.X) + (dy * Direction.Y);
            var across = (dx * Direction.Y) - (dy * Direction.X);
            return fontName == FontName && Math.Abs(across) < SpaceThreshold * size && along > -size && along < 2 * size ? along : null;
        }
    }
}
