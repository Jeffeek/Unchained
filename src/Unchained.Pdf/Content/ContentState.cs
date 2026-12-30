using Unchained.Drawing.Primitives;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Content;

/// <summary>Follows the graphics and text state of a content stream (ISO 32000-1 §8.4, §9.3, §9.4).</summary>
internal sealed class ContentState(PdfDocumentCore core, PdfDictionary? resources, ContentState.Values initial, Dictionary<PdfDictionary, TextFont>? fonts = null)
{
    private readonly Dictionary<PdfDictionary, TextFont> _fonts = fonts ?? [];
    private readonly Stack<Values> _saved = new();
    private double[] _lineMatrix = Matrix2D.Identity();
    private double[] _textMatrix = Matrix2D.Identity();

    internal Values Current { get; private set; } = initial;
    internal int SavedCount => _saved.Count;

    /// <summary>Maps the unit of the font size to the outermost space (§9.4.4, text rendering matrix).</summary>
    internal double[] GlyphMatrix => Matrix2D.Multiply(
        Matrix2D.Multiply([Current.FontSize * Current.Scale, 0, 0, Current.FontSize, 0, Current.Rise], _textMatrix),
        Current.Ctm
    );

    /// <summary>
    ///     Applies the state change of <paramref name="op" />. The text of a showing operator is not
    ///     applied: the caller walks its glyphs with <see cref="AdvanceGlyph" /> and <see cref="AdvanceNumber" />.
    /// </summary>
    internal void Apply(ContentOperator op)
    {
        var n = op.Operands;
        switch (op.Name)
        {
            case "q":
                _saved.Push(Current);
            break;
            case "Q" when _saved.Count > 0:
                Current = _saved.Pop();
            break;
            case "cm" when n.Count >= 6:
                Current = Current with { Ctm = Matrix2D.Multiply(ReadMatrix(op), Current.Ctm) };
            break;
            case "w" when n.Count >= 1:
                Current = Current with { LineWidth = n[0].ReadIntOrReal() };
            break;
            case "J" when n.Count >= 1:
                Current = Current with { LineCap = n[0].ReadInt() };
            break;
            case "j" when n.Count >= 1:
                Current = Current with { LineJoin = n[0].ReadInt() };
            break;
            case "M" when n.Count >= 1:
                Current = Current with { MiterLimit = n[0].ReadIntOrReal() };
            break;
            case "d" when n.Count >= 2:
                Current = Current with { Dashes = ReadDashes(n[0]), DashPhase = n[1].ReadIntOrReal() };
            break;
            case "gs" when n is [PdfName name, ..]:
            {
                var gs = Resource(PdfName.ExtGState, name.Value) as PdfDictionary;
                if (core.ResolveAny(gs?["LW"]) is { } width)
                    Current = Current with { LineWidth = width.ReadIntOrReal() };
                if (core.ResolveAny(gs?["LC"]) is { } cap)
                    Current = Current with { LineCap = cap.ReadInt() };
                if (core.ResolveAny(gs?["LJ"]) is { } join)
                    Current = Current with { LineJoin = join.ReadInt() };
                if (core.ResolveAny(gs?["ML"]) is { } limit)
                    Current = Current with { MiterLimit = limit.ReadIntOrReal(10) };
                if (core.ResolveAny(gs?[PdfName.D]) is PdfArray { Count: >= 2 } dash)
                    Current = Current with { Dashes = ReadDashes(core.ResolveAny(dash[0])), DashPhase = dash[1].ReadIntOrReal() };
                if (core.ResolveAny(gs?[PdfName.Font]) is PdfArray { Count: >= 2 } font)
                    SetFont(string.Empty, core.ResolveDict(font[0]), font[1].ReadIntOrReal());
                break;
            }
            case "scn":
                Current = Current with { FillPattern = (n.LastOrDefault() as PdfName)?.Value };
            break;
            case "g" or "rg" or "k" or "cs" or "sc":
                Current = Current with { FillPattern = null };
            break;
            case "SCN":
                Current = Current with { StrokePattern = (n.LastOrDefault() as PdfName)?.Value };
            break;
            case "G" or "RG" or "K" or "CS" or "SC":
                Current = Current with { StrokePattern = null };
            break;
            case "BT":
                _textMatrix = _lineMatrix = Matrix2D.Identity();
            break;
            case "Tf" when n.Count >= 2:
                SetFont((n[0] as PdfName)?.Value ?? string.Empty, Resource(PdfName.Font, (n[0] as PdfName)?.Value) as PdfDictionary, n[1].ReadIntOrReal());
            break;
            case "Tc" when n.Count >= 1:
                Current = Current with { CharSpacing = n[0].ReadIntOrReal() };
            break;
            case "Tw" when n.Count >= 1:
                Current = Current with { WordSpacing = n[0].ReadIntOrReal() };
            break;
            case "Tz" when n.Count >= 1:
                Current = Current with { Scale = n[0].ReadIntOrReal() / 100 };
            break;
            case "TL" when n.Count >= 1:
                Current = Current with { Leading = n[0].ReadIntOrReal() };
            break;
            case "Ts" when n.Count >= 1:
                Current = Current with { Rise = n[0].ReadIntOrReal() };
            break;
            case "Tr" when n.Count >= 1:
                Current = Current with { RenderMode = n[0].ReadInt() };
            break;
            case "Td" when n.Count >= 2:
                MoveLine(n[0].ReadIntOrReal(), n[1].ReadIntOrReal());
            break;
            case "TD" when n.Count >= 2:
                Current = Current with { Leading = -n[1].ReadIntOrReal() };
                MoveLine(n[0].ReadIntOrReal(), n[1].ReadIntOrReal());
            break;
            case "Tm" when n.Count >= 6:
                _textMatrix = _lineMatrix = ReadMatrix(op);
            break;
            case "\"" when n.Count >= 3:
                Current = Current with { WordSpacing = n[0].ReadIntOrReal(), CharSpacing = n[1].ReadIntOrReal() };
                MoveLine(0, -Current.Leading);
            break;
            case "T*" or "'":
                MoveLine(0, -Current.Leading);
            break;
        }
    }

    /// <summary>Moves behind a glyph and returns the move in unscaled text space (§9.4.4).</summary>
    internal double AdvanceGlyph(TextFont.Glyph glyph)
    {
        // Word spacing belongs to the single-byte code 32 only (§9.3.3).
        var move = (glyph.Advance * Current.FontSize) + Current.CharSpacing + (glyph is { Code: 32, Length: 1 } ? Current.WordSpacing : 0);
        Advance(move);
        return move;
    }

    internal void AdvanceNumber(double thousandths) => Advance(-thousandths / 1000 * Current.FontSize);

    internal PdfObject? Resource(PdfName category, string? name) =>
        name is null ? null : core.ResolveAny(core.ResolveDict(resources?[category])?[name]);

    private void Advance(double move) =>
        _textMatrix = Matrix2D.Multiply(Current.Font.Vertical ? Matrix2D.Translate(0, move) : Matrix2D.Translate(move * Current.Scale, 0), _textMatrix);

    private void MoveLine(double tx, double ty) => _textMatrix = _lineMatrix = Matrix2D.Multiply(Matrix2D.Translate(tx, ty), _lineMatrix);

    private void SetFont(string name, PdfDictionary? font, double size)
    {
        if (font is null || !_fonts.TryGetValue(font, out var textFont))
        {
            textFont = TextFont.Create(core, font);
            if (font is not null)
                _fonts[font] = textFont;
        }

        Current = Current with { FontName = name, Font = textFont, FontSize = size };
    }

    /// <summary>An array of zeros or with a negative number is an error; the line is solid then (§8.4.3.6).</summary>
    internal static double[] ReadDashes(PdfObject? value)
    {
        var dashes = value.ReadDoubleArray() ?? [];
        return Array.TrueForAll(dashes, static d => d >= 0 && double.IsFinite(d)) && dashes.Sum() > 0 ? dashes : [];
    }

    private static double[] ReadMatrix(ContentOperator op) => [.. op.Operands.Take(6).Select(static o => o.ReadIntOrReal())];

    /// <summary>The state that <c>q</c> saves, text parameters included (§8.4.1, Table 52).</summary>
    internal sealed record Values
    {
        private static readonly TextFont NoFont = TextFont.Create(null!, null);

        internal double[] Ctm { get; init; } = Matrix2D.Identity();
        internal double LineWidth { get; init; } = 1;
        internal int LineCap { get; init; }
        internal int LineJoin { get; init; }
        internal double MiterLimit { get; init; } = 10;
        internal double[] Dashes { get; init; } = [];
        internal double DashPhase { get; init; }
        internal string? FillPattern { get; init; }
        internal string? StrokePattern { get; init; }
        internal string FontName { get; init; } = string.Empty;
        internal TextFont Font { get; init; } = NoFont;
        internal double FontSize { get; init; }
        internal double CharSpacing { get; init; }
        internal double WordSpacing { get; init; }
        internal double Scale { get; init; } = 1;
        internal double Leading { get; init; }
        internal double Rise { get; init; }
        internal int RenderMode { get; init; }
    }
}
