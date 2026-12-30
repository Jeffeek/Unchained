using Unchained.Drawing;
using Unchained.Drawing.Primitives;
using Unchained.Drawing.Text;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Rendering.Engine;

/// <summary>
///     Draws content streams into a <see cref="RasterBuffer" /> following the imaging model of ISO 32000-1 §8 to §11.
///     Forms, patterns, Type 3 glyphs, soft masks and annotations run through the same interpreter as the page, each
///     with its own resources.
/// </summary>
internal sealed partial class PageRenderer
{
    private const int MaxDepth = 20;

    // Bounds the work of hostile files. One unit is an operator, or a hundred pixels of a group.
    private const long MaxWork = 20_000_000;

    private readonly RasterBuffer _buffer;
    private readonly PdfDocumentCore _core;
    private readonly FontCache _fonts;
    private readonly Dictionary<TextFont, GlyphFont> _glyphFonts = [];
    private readonly OptionalContent? _layers;
    private readonly double[] _pageMatrix;
    private readonly PdfDictionary? _resources;
    private readonly Dictionary<PdfStream, IReadOnlyList<ContentOperator>> _streams = [];
    private readonly Dictionary<PdfDictionary, TextFont> _textFonts = [];

    private int _depth;
    private IReadOnlyDictionary<string, string> _fontNames = new Dictionary<string, string>();
    private GraphicsState _gs;
    private Layer _layer;
    private Scope _scope;
    private long _work = MaxWork;

    /// <param name="buffer">Where to draw. It already shows the paper.</param>
    /// <param name="fonts">The font programs in use.</param>
    /// <param name="pageMatrix">Maps the default user space of the page to pixels.</param>
    /// <param name="core">The document, which resolves references.</param>
    /// <param name="resources">The resources of the page.</param>
    /// <param name="group">The transparency group of the page.</param>
    internal PageRenderer(RasterBuffer buffer, FontCache fonts, double[] pageMatrix, PdfDocumentCore? core, PdfDictionary? resources, PdfDictionary? group = null)
    {
        _buffer = buffer;
        // Without a document there are no references, so nothing asks for it.
        (_fonts, _pageMatrix, _core, _resources) = (fonts, pageMatrix, core!, resources);
        var bounds = new Mask(0, 0, buffer.Width, buffer.Height);
        // §11.7.4.3 applies in a group with the colour space DeviceCMYK. Elsewhere a screen may ignore overprinting (§8.6.7).
        _layer = new Layer(bounds, group is not null && PageColorSpaceResolver.Resolve(_core, group[PdfName.CS], resources) is { Components: 4 } && Overprints(resources, 0, new HashSet<int>()));
        _gs = new GraphicsState { Clip = bounds };
        _layers = core is null ? null : new OptionalContent(core);
        _scope = CreateScope(resources, pageMatrix, false);
    }

    /// <summary>Text operators that failed.</summary>
    internal int TextErrorCount { get; private set; }

    /// <summary>Glyphs with an outline.</summary>
    internal int GlyphsAttempted { get; private set; }

    /// <summary>Visible characters for which no font had a glyph.</summary>
    internal int GlyphsSkipped { get; private set; }

    /// <summary>
    ///     Draws the content and then the annotations. The page is a transparency group, which goes onto the paper as a
    ///     whole (§11.4.7), so blend modes do not see the colour of the paper.
    /// </summary>
    internal void Render(IEnumerable<ContentOperator> operators, IReadOnlyDictionary<string, string> fontMap, IEnumerable<PdfDictionary>? annotations = null)
    {
        _fontNames = fontMap;
        Run(operators);
        foreach (var annotation in annotations ?? [])
            RenderAnnotation(annotation);

        for (var y = 0; y < _buffer.Height; y++)
        {
            for (var x = 0; x < _buffer.Width; x++)
            {
                var (r, g, b, a) = _layer.GetResult(x, y);
                if (a > 0)
                    // ReSharper disable once BadListLineBreaks
                    _buffer.SetPixel(x, y, r, g, b, a);
            }
        }
    }

    // The appearance lies on top of the page (§12.5.5).
    private void RenderAnnotation(PdfDictionary annotation)
    {
        const int hidden = 1 << 1, noRotate = 1 << 4, noView = 1 << 5;
        var flags = _core.ResolveAny(annotation[PdfName.F]).ReadInt();
        if ((flags & (hidden | noView)) != 0 || annotation.IsSubtype(PdfConstants.SubtypePopup) || _layers?.IsVisible(annotation[PdfName.OC]) == false ||
            AnnotationAppearance.GetRect(_core, annotation) is not { } rect)
            return;

        var appearance = _core.ResolveStream(AnnotationAppearance.GetNormal(_core, annotation));
        var placement = appearance is null ? Matrix2D.Identity() : AnnotationAppearance.GetPlacement(appearance, rect);
        var opacity = 1.0;
        if (appearance is null && annotation[PdfName.AP] is null)
        {
            appearance = AnnotationShape.Create(_core, annotation);
            opacity = Math.Clamp(AnnotationAppearance.GetOpacity(_core, annotation), 0, 1);
        }

        if (appearance is null || placement is null)
            return;

        // The upper left corner stays, the rest turns back against the rotation of the page (§12.5.3).
        // Notes never turn or grow (§12.5.6.4). /NoZoom needs nothing: a picture shows the page at its real size, whatever the resolution.
        if (((flags & noRotate) != 0 || annotation.IsSubtype("Text")) && double.Hypot(_pageMatrix[0], _pageMatrix[1]) is > 0 and var scale)
        {
            var (cos, sin) = (_pageMatrix[0] / scale, _pageMatrix[1] / scale);
            placement = Matrix2D.Multiply(Matrix2D.Multiply(placement, Matrix2D.Translate(-rect[0], -rect[3])), [cos, sin, -sin, cos, rect[0], rect[3]]);
        }

        _gs = new GraphicsState { Clip = _layer.Bounds, FillAlpha = opacity, StrokeAlpha = opacity };
        _scope = CreateScope(_resources, _pageMatrix, false);
        PaintForm(appearance, Matrix2D.Multiply(placement, _pageMatrix));
    }

    // Seeds the colour of an uncoloured tiling pattern.
    internal void SetInitialFillColor(byte r, byte g, byte b)
    {
        var color = PaintColor.Black with { Rgb = (r, g, b) };
        _gs = _gs with { Fill = color, Stroke = color };
    }

    private bool Overprints(PdfDictionary? resources, int depth, ISet<int> seen) =>
        resources is not null && depth <= MaxDepth &&
        (_core.ResolveDict(resources[PdfName.ExtGState])?.Entries.Values.Any(e => _core.ResolveDict(e) is { } parameters && (IsTrue(parameters[PdfName.StrokeOverprint]) || IsTrue(parameters[PdfName.FillOverprint]))) == true ||
         _core.GetFormXObjectResources(resources, seen).Any(r => Overprints(r, depth + 1, seen)));

    private Scope CreateScope(PdfDictionary? resources, double[] matrix, bool ignoresColor) =>
        new(resources, matrix, ignoresColor, new ContentState(_core, resources, (_scope?.Content.Current ?? new ContentState.Values()) with { Ctm = matrix }, _textFonts));

    /// <summary>Runs a content stream of its own. Whatever it does to the state ends with it.</summary>
    private void RunNested(PdfStream stream, PdfDictionary? resources, double[] matrix, GraphicsState gs, bool ignoresColor = false)
    {
        if (_depth >= MaxDepth)
            return;

        var (outerScope, outerState) = (_scope, _gs);
        _depth++;
        try
        {
            var operators = Parse(stream);
            _scope = CreateScope(resources ?? outerScope.Resources, matrix, ignoresColor);
            _gs = gs;
            Run(operators);
        }
        finally
        {
            _depth--;
            (_scope, _gs) = (outerScope, outerState);
        }
    }

    private IReadOnlyList<ContentOperator> Parse(PdfStream stream)
    {
        if (!_streams.TryGetValue(stream, out var operators))
            _streams[stream] = operators = ContentStreamParser.Parse(_core.DecodeStream(stream));
        return operators;
    }

    private void Run(IEnumerable<ContentOperator> operators)
    {
        foreach (var op in operators)
        {
            if (--_work < 0)
                return;

            // One bad operator must not cost the rest of the page.
            try
            {
                Execute(op);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                if (op.Name is "Tj" or "TJ" or "'" or "\"")
                    TextErrorCount++;
            }
        }
    }

    private void Execute(ContentOperator op)
    {
        var n = op.Operands;
        _scope.Content.Apply(op);
        switch (op.Name)
        {
            // ── Graphics state ────────────────────────────────────────────────
            case "q":
                _scope.Saved.Push(_gs);
            break;
            case "Q" when _scope.Saved.Count > 0:
                _gs = _scope.Saved.Pop();
            break;
            case "J" when n.Count >= 1:
                _gs = _gs with { LineCap = n[0].ReadInt() };
            break;
            case "j" when n.Count >= 1:
                _gs = _gs with { LineJoin = n[0].ReadInt() };
            break;
            case "M" when n.Count >= 1:
                _gs = _gs with { MiterLimit = n[0].ReadIntOrReal() };
            break;
            case "d" when n.Count >= 1:
                SetDashes(n[0], n.Count > 1 ? n[1].ReadIntOrReal() : 0);
            break;
            case "gs" when n is [PdfName name, ..] && _scope.Content.Resource(PdfName.ExtGState, name.Value) is PdfDictionary parameters:
                ApplyParameters(parameters);
            break;

            // ── Colour ────────────────────────────────────────────────────────
            case "g" or "rg" or "k" or "cs" or "sc" or "scn" when !_scope.IgnoresColor:
                _gs = _gs with { Fill = ReadColor(op, _gs.Fill) };
            break;
            case "G" or "RG" or "K" or "CS" or "SC" or "SCN" when !_scope.IgnoresColor:
                _gs = _gs with { Stroke = ReadColor(op, _gs.Stroke) };
            break;

            // ── Paths ─────────────────────────────────────────────────────────
            case "m" or "l" or "c" or "v" or "y" or "h" or "re":
                BuildPath(op);
            break;
            case "S" or "s" or "f" or "F" or "f*" or "B" or "B*" or "b" or "b*" or "n":
                PaintPath(op.Name);
            break;
            case "W" or "W*":
                _scope.PendingClip = op.Name;
            break;

            // ── Text ──────────────────────────────────────────────────────────
            case "BT":
                _scope.TextClip = null;
            break;
            case "ET" when _scope.TextClip is { } glyphs:
                _gs = _gs with { Clip = _gs.Clip.Intersect(Rasterizer.Fill(glyphs, false, _gs.Clip)) };
                _scope.TextClip = null;
            break;
            case "Tr" when n.Count >= 1:
                _gs = _gs with { TextMode = n[0].ReadInt() };
            break;
            case "Tj" or "'" or "TJ" when n.Count >= 1:
                ShowText(n[0]);
            break;
            case "\"" when n.Count >= 3:
                ShowText(n[2]);
            break;

            // ── Images, forms, shadings ───────────────────────────────────────
            case "Do" when n is [PdfName name, ..] && _scope.Content.Resource(PdfName.XObject, name.Value) is PdfStream xObject && _layers?.IsVisible(xObject.Dictionary[PdfName.OC]) != false:
                if (xObject.Dictionary.IsSubtype(PdfConstants.XObjectForm))
                    PaintForm(xObject, _scope.Content.Current.Ctm);
                else if (xObject.Dictionary.IsSubtype(PdfConstants.SubtypeImage))
                    PaintImage(xObject);
            break;
            case "BI" when n is [.., PdfStream image]:
                PaintImage(image);
            break;
            case "sh" when n is [PdfName name, ..] && CreateShading(_scope.Content.Resource(PdfName.Shading, name.Value), _scope.Content.Current.Ctm, _gs.Clip, false) is { } shading:
                Paint(_gs.Clip, shading, _gs.FillAlpha);
            break;

            // ── Marked content, which may belong to a hidden layer ────────────
            case "BMC" or "BDC":
                _scope.Marked.Push(n is [PdfName { Value: "OC" }, PdfName group, ..] && _layers?.IsVisible(_core.ResolveDict(_scope.Resources?[PdfName.Properties])?[group.Value]) == false);
            break;
            case "EMC" when _scope.Marked.Count > 0:
                _ = _scope.Marked.Pop();
            break;
        }
    }

    private void SetDashes(PdfObject? value, double phase) => _gs = _gs with { Dashes = ContentState.ReadDashes(value), DashPhase = phase };

    private void ApplyParameters(PdfDictionary parameters)
    {
        foreach (var (key, entry) in parameters.Entries)
        {
            var value = _core.ResolveAny(entry);
            switch (key)
            {
                case "LC":
                    _gs = _gs with { LineCap = value.ReadInt() };
                break;
                case "LJ":
                    _gs = _gs with { LineJoin = value.ReadInt() };
                break;
                case "ML":
                    _gs = _gs with { MiterLimit = value.ReadIntOrReal(10) };
                break;
                case "D" when value is PdfArray { Count: >= 2 } dash:
                    SetDashes(_core.ResolveAny(dash[0]), dash[1].ReadIntOrReal());
                break;
                case "ca":
                    _gs = _gs with { FillAlpha = Math.Clamp(value.ReadIntOrReal(1), 0, 1) };
                break;
                case "CA":
                    _gs = _gs with { StrokeAlpha = Math.Clamp(value.ReadIntOrReal(1), 0, 1) };
                break;
                case "OP":
                    _gs = _gs with { StrokeOverprint = IsTrue(value), FillOverprint = IsTrue(parameters[PdfName.FillOverprint] ?? value) };
                break;
                case "op":
                    _gs = _gs with { FillOverprint = IsTrue(value) };
                break;
                case "OPM":
                    _gs = _gs with { OverprintMode = value.ReadInt() };
                break;
                case "BM":
                    // The first known name of an array counts (§11.6.3).
                    _gs = _gs with
                    {
                        BlendMode = (value is PdfArray modes ? modes.Elements : [value!]).OfType<PdfName>().Select(static m => m.Value).FirstOrDefault(RenderingConstants.BlendModes.Contains) is { } mode and not "Compatible"
                            ? mode
                            : RenderingConstants.BlendNormal
                    };
                break;
                case "TK":
                    _gs = _gs with { TextKnockout = value is not PdfBoolean { Value: false } };
                break;
                case "SMask":
                    _gs = _gs with { SoftMask = value is PdfDictionary mask ? CreateSoftMask(mask) : null };
                break;
            }
        }
    }

    private PaintColor ReadColor(ContentOperator op, PaintColor current)
    {
        var values = op.Operands.Where(static o => o is PdfInteger or PdfReal).Select(static o => o.ReadIntOrReal()).ToArray();
        switch (op.Name)
        {
            case "g" or "G":
                return ToColor(GetColorSpace(PdfConstants.DeviceGray), values);
            case "rg" or "RG":
                return ToColor(GetColorSpace(PdfConstants.DeviceRgb), values);
            case "k" or "K":
                return ToColor(GetColorSpace(PdfConstants.DeviceCmyk), values);
            case "cs" or "CS":
            {
                var space = op.Operands is [PdfName name, ..] ? GetColorSpace(name.Value) : PaintColor.Black.Space;
                return space is null || space.Kind == PdfConstants.NamePattern ? new PaintColor(space, default) : ToColor(space, space.InitialColor);
            }
            default:
                if (op.Operands.LastOrDefault() is not PdfName pattern)
                    return ToColor(current.Space, values);

                // Without the pattern, the colour stays what it was: after "cs", one that paints nothing (§8.6.8).
                return _scope.Content.Resource(PdfName.Pattern, pattern.Value) is not { } resource
                    ? current
                    : ToColor(current.IsPattern ? current.Space!.Base : null, values) with { Space = new ColorSpaceInfo { Kind = PdfConstants.NamePattern, Base = current.Space?.Base }, Pattern = resource };
        }
    }

    // Without a usable colour space, the number of values tells what they mean.
    private static PaintColor ToColor(ColorSpaceInfo? space, double[] values)
    {
        var usable = space ?? ColorSpaceInfo.Device(values.Length switch { 1 => PdfConstants.DeviceGray, >= 4 => PdfConstants.DeviceCmyk, _ => PdfConstants.DeviceRgb });
        return new PaintColor(space, values.Length < usable.Components ? default : usable.ToRgb(values, null, CmykColor.ToRgb)) { Values = values };
    }

    private ColorSpaceInfo? GetColorSpace(string name)
    {
        if (!_scope.ColorSpaces.TryGetValue(name, out var space))
            _scope.ColorSpaces[name] = space = PageColorSpaceResolver.Resolve(_core, PdfName.Get(name), _scope.Resources);
        return space;
    }

    /// <summary>One content stream while it runs.</summary>
    private sealed class Scope(PdfDictionary? resources, double[] matrix, bool ignoresColor, ContentState content)
    {
        internal PdfDictionary? Resources { get; } = resources;

        /// <summary>The initial matrix of the stream, to which its patterns are anchored (§8.7.3.1).</summary>
        internal double[] Matrix { get; } = matrix;

        /// <summary>Uncoloured patterns and glyphs take the colour of whoever uses them (§8.7.3.3, §9.6.5).</summary>
        internal bool IgnoresColor { get; } = ignoresColor;

        internal ContentState Content { get; } = content;
        internal Dictionary<string, ColorSpaceInfo?> ColorSpaces { get; } = [];
        internal Stack<GraphicsState> Saved { get; } = new();

        /// <summary>For every open marked-content section, whether it is hidden.</summary>
        internal Stack<bool> Marked { get; } = new();

        internal VectorPath? Path { get; set; }
        internal string? PendingClip { get; set; }
        internal List<(double X, double Y)[]>? TextClip { get; set; }
    }
}
