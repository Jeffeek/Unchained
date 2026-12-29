using Unchained.Drawing.Primitives;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Models;
using Unchained.Pdf.Engine.PageResources;

namespace Unchained.Pdf.Rendering.Proprietary.Rendering;

// Paths (§8.5) and the step that puts color on the page.
internal sealed partial class PageRenderer
{
    private static readonly string[] ProcessColorants = ["Cyan", "Magenta", "Yellow", "Black"];
    private void BuildPath(ContentOperator op)
    {
        var p = op.Operands;
        var path = _scope.Path ??= new VectorPath(ScaleOf(_scope.Content.Current.Ctm));
        switch (op.Name)
        {
            case "m" when p.Count >= 2:
                path.MoveTo(N(0), N(1));
            break;
            case "l" when p.Count >= 2:
                path.LineTo(N(0), N(1));
            break;
            case "c" when p.Count >= 6:
                // ReSharper disable BadListLineBreaks
                path.CurveTo(N(0), N(1), N(2), N(3), N(4), N(5));
            break;
            case "v" when p.Count >= 4:
                path.CurveTo(null, null, N(0), N(1), N(2), N(3));
            break;
            case "y" when p.Count >= 4:
                path.CurveTo(N(0), N(1), N(2), N(3), N(2), N(3));
                // ReSharper restore BadListLineBreaks
            break;
            case "re" when p.Count >= 4:
                path.Rectangle(N(0), N(1), N(2), N(3));
            break;
            case "h":
                path.Close();
            break;
        }

        return;

        double N(int i) => p[i].ReadIntOrReal();
    }

    private void PaintPath(string name)
    {
        var path = _scope.Path ?? new VectorPath(1);
        if (name is "s" or "b" or "b*")
            path.Close();
        var isStroked = name is "S" or "s" or "B" or "B*" or "b" or "b*";
        if (name is not ("S" or "s" or "n"))
            FillPath(path, name.EndsWith('*'), isStroked);
        if (isStroked)
            StrokePath(path);

        // The clip changes after the path is painted (§8.5.4).
        if (_scope.PendingClip is { } rule && path.Subpaths.Count > 0)
        {
            var matrix = _scope.Content.Current.Ctm;
            var clip = path.IsDeviceRectangle(matrix, out var r) ? Outward(r) : Rasterizer.Fill(path.ToDevice(matrix), rule == "W*", _gs.Clip);
            _gs = _gs with { Clip = _gs.Clip.Intersect(clip) };
        }

        (_scope.Path, _scope.PendingClip) = (null, null);
    }

    private void FillPath(VectorPath path, bool evenOdd, bool isStroked)
    {
        var matrix = _scope.Content.Current.Ctm;
        var isRectangle = path.IsDeviceRectangle(matrix, out var r);
        // A rectangle on whole pixels keeps thin rules visible and leaves no seams between neighbors.
        var shape = isRectangle && _gs.Fill.IsPattern ? Outward(r)
            : isRectangle && !isStroked ? Snap(r)
            : Rasterizer.Fill(path.ToDevice(matrix), evenOdd, _gs.Clip);
        if (shape.IsEmpty && !isStroked && path.Subpaths.Exists(static s => s.Points.Count > 1))
            // A shape without an area still leaves a thin line (§8.5.3.3.1).
            shape = Rasterizer.Fill(Stroker.Stroke(path, _gs with { Dashes = [], LineCap = 0 }, 0, matrix), false, _gs.Clip);
        Paint(shape, _gs.Fill, _gs.FillAlpha, _gs.FillOverprint);
    }

    private void StrokePath(VectorPath path)
    {
        var current = _scope.Content.Current;
        Paint(Rasterizer.Fill(Stroker.Stroke(path, _gs, current.LineWidth, current.Ctm), false, _gs.Clip), _gs.Stroke, _gs.StrokeAlpha, _gs.StrokeOverprint);
    }

    private void Paint(Mask shape, PaintColor color, double alpha, bool overprints)
    {
        if (color.Space?.IsInvisible == true || !IsVisible)
            return;

        var region = shape.Bounds(_gs.Clip);
        if (!region.IsEmpty && (color.IsPattern ? CreatePattern(color, region) : CreateSolid(color, overprints)) is { } source)
            Paint(shape, source, alpha);
    }

    private PaintSource CreateSolid(PaintColor color, bool overprints)
    {
        var isCmyk = color is { Space.Kind: PdfConstants.DeviceCmyk, Values.Length: >= 4 };
        var solid = new PaintSource.Solid((color.Rgb.R, color.Rgb.G, color.Rgb.B, 1), isCmyk ? color.Values : null);
        if (!overprints || _layer.Inks is null)
            return solid;

        // §11.7.4.3: which inks a colour touches, and which it leaves alone.
        if (isCmyk)
            return _gs.OverprintMode == 1 ? new PaintSource.Overprint(_layer, [.. color.Values.Take(4).Select(static v => v > 0 ? v : (double?)null)], null) : solid;
        if (color.Space is not { TintTransform: { } tint, Colorants: { Count: > 0 } names } space || names.Contains("All") || color.Values.Length < names.Count)
            return solid;

        var process = new double?[4];
        var spots = color.Values[..names.Count];
        for (var i = 0; i < spots.Length; i++)
        {
            if (Array.IndexOf(ProcessColorants, names[i]) is >= 0 and var ink)
                (process[ink], spots[i]) = (spots[i], 0);
        }

        if (!spots.Any(static v => v > 0))
            return new PaintSource.Overprint(_layer, process, null);

        double[] inks;
        if ((space.Base ?? ColorSpaceInfo.Device(space.AlternateSpace)).Kind == PdfConstants.DeviceCmyk && tint.Eval(spots) is { Length: >= 4 } mixed)
            inks = mixed;
        else
        {
            var (c, m, y, k, _) = InkPlane.Guess(space.ToRgb(spots, null, CmykColor.ToRgb));
            inks = [c, m, y, k];
        }

        return new PaintSource.Overprint(_layer, process, inks);
    }

    private void Paint(Mask shape, PaintSource source, double alpha, bool ignoresSoftMask = false)
    {
        if (!IsVisible)
            return;

        var softMask = ignoresSoftMask ? null : _gs.SoftMask;
        var region = shape.Bounds(_gs.Clip).Bounds(_layer.Bounds);
        var needsShape = _layer.NeedsShape;
        for (var y = region.Top; y < region.Bottom; y++)
        {
            for (var x = region.Left; x < region.Right; x++)
            {
                var coverage = shape[x, y] * _gs.Clip[x, y];
                if (coverage == 0)
                    continue;

                var (r, g, b, a) = source[x, y];
                var part = needsShape ? source.GetShape(x, y, a) : a > 0 ? 1 : 0;
                if (part <= 0)
                    continue;

                part *= coverage / 65025.0;
                var opacity = alpha * a * (coverage / 65025.0) / part * (softMask?.At(x, y) ?? 1);
                _layer.Inks?.Paint(x, y, source.GetInks(x, y, (r, g, b)), part * opacity);
                // ReSharper disable once BadListLineBreaks
                _layer.Paint(x, y, (r, g, b), part, opacity, _gs.BlendMode);
            }
        }
    }

    private bool IsVisible => !_scope.Marked.Contains(true);

    private static double ScaleOf(IReadOnlyList<double> matrix) => Math.Max(Vector2D.Magnitude(matrix[0], matrix[1]), Vector2D.Magnitude(matrix[2], matrix[3]));

    // Every pixel that the rectangle touches.
    private static Mask Outward((double Left, double Top, double Right, double Bottom) r) =>
        new((int)Math.Floor(r.Left + 1e-3), (int)Math.Floor(r.Top + 1e-3), (int)Math.Ceiling(r.Right - 1e-3), (int)Math.Ceiling(r.Bottom - 1e-3));

    // The closest rectangle of whole pixels, at least one pixel wide and high.
    private static Mask Snap((double Left, double Top, double Right, double Bottom) r)
    {
        var (left, right) = Closest(r.Left, r.Right);
        var (top, bottom) = Closest(r.Top, r.Bottom);
        return new Mask(left, top, right, bottom);

        static (int, int) Closest(double from, double to)
        {
            var length = Math.Max(1, (int)Math.Ceiling(to - from - 1e-3));
            var start = (int)Math.Floor(from);
            var error = Math.Abs(from - start) + Math.Abs(to - start - length);
            return Math.Abs(start + 1 - from) + Math.Abs(to - start - 1 - length) < error ? (start + 1, start + 1 + length) : (start, start + length);
        }
    }
}
