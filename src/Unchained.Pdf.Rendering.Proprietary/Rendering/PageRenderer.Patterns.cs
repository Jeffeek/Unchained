using Unchained.Drawing.Primitives;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Rendering.Proprietary.Rendering;

// Tiling patterns and shadings (§8.7).
internal sealed partial class PageRenderer
{
    // Above this number of operators for all cells together, one cell is drawn and copied.
    private const int MaxCellWork = 200_000;
    private const int MeshDivisions = 12;

    private readonly Dictionary<PdfObject, ShadingInfo?> _shadings = [];

    // Null when nothing is to be painted.
    private PaintSource? CreatePattern(PaintColor color, Mask region)
    {
        var dict = _core.ResolveDictOrStreamDict(color.Pattern);
        if (dict is null)
            return null;

        var matrix = Matrix2D.Multiply(_core.ResolveAny(dict[PdfName.Matrix]).ReadDoubleArray() is { Length: >= 6 } m ? m : Matrix2D.Identity(), _scope.Matrix);
        return color.Pattern is PdfStream cell ? CreateTiling(cell, matrix, color, region) : CreateShading(dict[PdfName.Shading], matrix, region, true);
    }

    private PaintSource? CreateTiling(PdfStream cell, double[] matrix, PaintColor color, Mask region)
    {
        var dict = cell.Dictionary;
        var box = ReadBox(dict[PdfName.BBox]);
        var xStep = Math.Abs(_core.ResolveAny(dict["XStep"]).ReadIntOrReal());
        var yStep = Math.Abs(_core.ResolveAny(dict["YStep"]).ReadIntOrReal());
        if (box is null || !(xStep > 0 && yStep > 0) || Matrix2D.Invert(matrix) is not { } inverse || _depth >= MaxDepth)
            return null;

        var resources = _core.ResolveDict(dict[PdfName.Resources]);
        var isUncolored = _core.ResolveAny(dict[PdfName.PaintType]).ReadInt() == 2;
        var solid = PaintColor.Black with { Rgb = color.Rgb };
        var outer = _layer;

        // The cells that touch the region.
        var corners = new[] { (region.Left, region.Top), (region.Right, region.Top), (region.Right, region.Bottom), (region.Left, region.Bottom) }.Select(c => Matrix2D.Transform(inverse, c.Item1, c.Item2)).ToArray();
        var (firstX, lastX) = (Math.Ceiling((corners.Min(static c => c.X) - box[2]) / xStep), Math.Floor((corners.Max(static c => c.X) - box[0]) / xStep));
        var (firstY, lastY) = (Math.Ceiling((corners.Min(static c => c.Y) - box[3]) / yStep), Math.Floor((corners.Max(static c => c.Y) - box[1]) / yStep));
        var isDirect = (lastX - firstX + 1) * (lastY - firstY + 1) * (Parse(cell).Count + 10) <= MaxCellWork;
        var (width, height) = (xStep * Vector2D.Magnitude(matrix[0], matrix[1]), yStep * Vector2D.Magnitude(matrix[2], matrix[3]));
        // Cells below one pixel blend into one colour, but need some pixels to tell which.
        const int averageSize = 32;
        var isAverage = !isDirect && width < 1 && height < 1;
        var bounds = isDirect ? region : new Mask(0, 0, isAverage ? averageSize : (int)Math.Clamp(Math.Round(width), 1, 4000), isAverage ? averageSize : (int)Math.Clamp(Math.Round(height), 1, 4000));
        if (!isDirect)
        {
            // One step of the pattern fills the layer. What sticks out of the cell comes back in from the other side.
            matrix = [bounds.Width / xStep, 0, 0, bounds.Height / yStep, 0, 0];
            (firstX, lastX) = (Math.Max(-3, Math.Ceiling(-box[2] / xStep)), Math.Min(3, Math.Floor((xStep - box[0]) / xStep)));
            (firstY, lastY) = (Math.Max(-3, Math.Ceiling(-box[3] / yStep)), Math.Min(3, Math.Floor((yStep - box[1]) / yStep)));
        }

        // In a knockout group, where the cells paint counts apart from their opacity (§11.4.6).
        var layer = new Layer(bounds, keepsShape: outer.NeedsShape);
        try
        {
            _layer = layer;
            _work -= bounds.Width * bounds.Height / 100;
            for (var row = firstY; row <= lastY; row++)
            {
                for (var column = firstX; column <= lastX && _work > 0; column++)
                {
                    var place = Matrix2D.Multiply(Matrix2D.Translate(column * xStep, row * yStep), matrix);
                    var clip = ClipTo(box, place, bounds);
                    if (!clip.IsEmpty)
                        RunNested(cell, resources, place, new GraphicsState { Clip = clip, Fill = isUncolored ? solid : PaintColor.Black, Stroke = isUncolored ? solid : PaintColor.Black }, isUncolored);
                }
            }
        }
        finally
        {
            _layer = outer;
        }

        return isDirect ? new PaintSource.Painted(layer) : isAverage ? new PaintSource.Solid(layer.GetAverage()) : new PaintSource.Repeated(layer, inverse, xStep, yStep);
    }

    private PaintSource? CreateShading(PdfObject? shading, double[] matrix, Mask region, bool isPattern)
    {
        shading = _core.ResolveAny(shading);
        var dict = _core.ResolveDictOrStreamDict(shading);
        if (dict is null || Matrix2D.Invert(matrix) is not { } inverse)
            return null;

        var space = PageColorSpaceResolver.Resolve(_core, dict[PdfName.ColorSpace], _scope.Resources) ?? ColorSpaceInfo.Device(PdfConstants.DeviceRgb);
        PaintSource? source;
        if (_core.ResolveAny(dict[PdfName.ShadingType]).ReadInt() == 1)
        {
            var domain = _core.ResolveAny(dict["Domain"]).ReadDoubleArray() is { Length: >= 4 } d ? d : [0, 1, 0, 1];
            var toShading = Matrix2D.Multiply(_core.ResolveAny(dict[PdfName.Matrix]).ReadDoubleArray() is { Length: >= 6 } m ? m : Matrix2D.Identity(), matrix);
            source = PdfFunction.Build(dict["Function"], _core) is { } function && Matrix2D.Invert(toShading) is { } toDomain ? new PaintSource.Function(function, space, toDomain, domain) : null;
        }
        else
        {
            if (!_shadings.TryGetValue(shading!, out var info))
                _shadings[shading!] = info = PageShadingResolver.BuildShading(_core, shading, _scope.Resources, CmykColor.ToRgb, MeshDivisions);
            source = info switch
            {
                null => null,
                { IsMesh: true } => new PaintSource.Painted(DrawMesh(info.Triangles!, matrix, region)),
                // Without a length or a radius there is nothing to paint (§8.7.4.5.3, §8.7.4.5.4).
                { ShadingType: 2, Coords: [var x0, var y0, var x1, var y1, ..] } when x0.Equals(x1) && y0.Equals(y1) => null,
                { ShadingType: 3, Coords: [_, _, 0, _, _, 0, ..] } => null,
                _ => new PaintSource.Gradient(info, inverse)
            };
        }

        var box = ReadBox(dict[PdfName.BBox]);
        (byte, byte, byte)? background = isPattern && _core.ResolveAny(dict["Background"]).ReadDoubleArray() is { } values && values.Length >= space.Components ? space.ToRgb(values, null, CmykColor.ToRgb) : null;
        return box is null && background is null ? source : new PaintSource.Framed(source ?? new PaintSource.Painted(new Layer(Mask.Empty)), inverse, box, background);
    }

    private static Layer DrawMesh(IEnumerable<ShadingTriangle> triangles, double[] matrix, Mask region)
    {
        var layer = new Layer(region);
        foreach (var t in triangles)
        {
            var (ax, ay) = Matrix2D.Transform(matrix, t.X0, t.Y0);
            var (bx, by) = Matrix2D.Transform(matrix, t.X1, t.Y1);
            var (cx, cy) = Matrix2D.Transform(matrix, t.X2, t.Y2);
            var area = ((bx - ax) * (cy - ay)) - ((cx - ax) * (by - ay));
            if (Math.Abs(area) < 1e-9 || !double.IsFinite(area))
                continue;

            var left = Math.Max(region.Left, Math.Floor(Math.Min(ax, Math.Min(bx, cx))));
            var right = Math.Min(region.Right, Math.Ceiling(Math.Max(ax, Math.Max(bx, cx))));
            var bottom = Math.Min(region.Bottom, Math.Ceiling(Math.Max(ay, Math.Max(by, cy))));
            for (var y = (int)Math.Max(region.Top, Math.Floor(Math.Min(ay, Math.Min(by, cy)))); y < bottom; y++)
            {
                for (var x = (int)left; x < right; x++)
                {
                    var v = (((x + 0.5 - ax) * (cy - ay)) - ((cx - ax) * (y + 0.5 - ay))) / area;
                    var w = (((bx - ax) * (y + 0.5 - ay)) - ((x + 0.5 - ax) * (by - ay))) / area;
                    var u = 1 - v - w;
                    // Both neighbors may paint a shared edge; a gap would be visible.
                    if (u >= -1e-6 && v >= -1e-6 && w >= -1e-6)
                        // ReSharper disable once BadListLineBreaks
                        layer.Paint(x, y, (Mix(t.R0, t.R1, t.R2), Mix(t.G0, t.G1, t.G2), Mix(t.B0, t.B1, t.B2)), 1, 1, RenderingConstants.BlendNormal);
                    continue;

                    byte Mix(byte a, byte b, byte c) => (byte)Math.Clamp((u * a) + (v * b) + (w * c) + 0.5, 0, 255);
                }
            }
        }

        return layer;
    }

    private double[]? ReadBox(PdfObject? value) =>
        _core.ResolveAny(value).ReadDoubleArray() is { Length: >= 4 } b ? [Math.Min(b[0], b[2]), Math.Min(b[1], b[3]), Math.Max(b[0], b[2]), Math.Max(b[1], b[3])] : null;

    private static Mask ClipTo(double[]? box, double[] matrix, Mask limit)
    {
        if (box is null)
            return limit;

        var path = new VectorPath(1);
        path.Rectangle(box[0], box[1], box[2] - box[0], box[3] - box[1]);
        return limit.Intersect(path.IsDeviceRectangle(matrix, out var r) ? Outward(r) : Rasterizer.Fill(path.ToDevice(matrix), false, limit));
    }
}
