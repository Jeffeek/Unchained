using Unchained.Drawing.Primitives;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Rendering.Engine;

// Images (§8.9), forms (§8.10), transparency groups and soft masks (§11.4 to §11.6).
internal sealed partial class PageRenderer
{
    private readonly Dictionary<PdfStream, DecodedImage?> _images = [];
    private readonly Dictionary<(PdfDictionary Mask, string Matrix, Mask Bounds), SoftMask?> _softMasks = [];

    private void PaintImage(PdfStream stream)
    {
        if (!IsVisible || _gs.Clip.IsEmpty)
            return;

        if (!_images.TryGetValue(stream, out var image))
            _images[stream] = image = ImageDecoder.Decode(_core, stream, _scope.Resources, CmykColor.ToRgb);
        if (image is null)
            return;

        var matrix = _scope.Content.Current.Ctm;
        var unit = new VectorPath(1);
        unit.Rectangle(0, 0, 1, 1);
        Mask shape;
        if (unit.IsDeviceRectangle(matrix, out var r))
        {
            // An upright image fills whole pixels, so that strips of one picture meet without a seam.
            shape = Outward(r);
            matrix = Matrix2D.Multiply(
                matrix,
                Matrix2D.Multiply(
                    Matrix2D.Translate(-r.Left, -r.Top),
                    [shape.Width / Math.Max(1e-9, r.Right - r.Left), 0, 0, shape.Height / Math.Max(1e-9, r.Bottom - r.Top), shape.Left, shape.Top]
                )
            );
        }
        else
            shape = Rasterizer.Fill(unit.ToDevice(matrix), false, _gs.Clip);

        if (Matrix2D.Invert(matrix) is not { } inverse)
            return;

        var picture = new PaintSource.Picture(image, inverse);
        if (image.Rgb is not null)
        {
            Paint(shape, picture, _gs.FillAlpha, image.HasSoftMask);
            return;
        }

        // A stencil mask is a shape to fill with the current colour (§8.9.6.2).
        var region = shape.Bounds(_gs.Clip);
        if (region.IsEmpty)
            return;

        var coverage = new byte[region.Width * region.Height];
        for (var i = 0; i < coverage.Length; i++)
        {
            var (x, y) = (region.Left + (i % region.Width), region.Top + (i / region.Width));
            coverage[i] = (byte)((picture[x, y].A * shape[x, y]) + 0.5);
        }

        Paint(region with { Coverage = coverage }, _gs.Fill, _gs.FillAlpha, _gs.FillOverprint);
    }

    private void PaintForm(PdfStream form, double[] parentMatrix)
    {
        if (!IsVisible)
            return;

        var dict = form.Dictionary;
        var matrix = Matrix2D.Multiply(form.GetFormMatrix(), parentMatrix);
        var clip = ClipTo(ReadBox(dict[PdfName.BBox]), matrix, _gs.Clip);
        if (clip.IsEmpty)
            return;

        var resources = _core.ResolveDict(dict[PdfName.Resources]);
        var group = _core.ResolveDict(dict[PdfName.Group]);
        var isKnockout = IsTrue(group?[PdfName.K]);
        var isIsolated = IsTrue(group?["I"]);
        // In a knockout group, a form with a group of its own is one member, its objects are not.
        var isPlain = _gs is { FillAlpha: 1, SoftMask: null, BlendMode: RenderingConstants.BlendNormal } && !isKnockout && !isIsolated && !_layer.NeedsShape;
        if (group is null || isPlain)
        {
            RunNested(form, resources, matrix, _gs with { Clip = clip });
            return;
        }

        var keepsInks = _layer.Inks is not null && PageColorSpaceResolver.Resolve(_core, group[PdfName.CS], resources) is null or { Components: 4 };
        var layer = DrawGroup(form, resources, matrix, new Layer(clip.Bounds(_layer.Bounds), _layer, isIsolated, isKnockout, keepsInks));
        if (layer is not null)
            Paint(clip, new PaintSource.Painted(layer), _gs.FillAlpha);
    }

    // The members of a group start without transparency of their own; the group as a whole gets it (§11.6.6).
    private Layer? DrawGroup(PdfStream form, PdfDictionary? resources, double[] matrix, Layer layer)
    {
        _work -= (long)layer.Bounds.Width * layer.Bounds.Height / 100;
        if (layer.Bounds.IsEmpty || _work < 0)
            return null;

        var outer = _layer;
        try
        {
            _layer = layer;
            RunNested(form, resources, matrix, _gs with { Clip = layer.Bounds, FillAlpha = 1, StrokeAlpha = 1, BlendMode = RenderingConstants.BlendNormal, SoftMask = null });
            return layer;
        }
        finally
        {
            _layer = outer;
        }
    }

    private SoftMask? CreateSoftMask(PdfDictionary mask)
    {
        var parentMatrix = _scope.Content.Current.Ctm;
        var key = (mask, string.Join(' ', parentMatrix), _layer.Bounds);
        if (_softMasks.TryGetValue(key, out var known))
            return known;
        if (_core.ResolveStream(mask[PdfName.G]) is not { } form)
            return null;

        var isLuminosity = (_core.ResolveAny(mask[PdfName.S]) as PdfName)?.Value == RenderingConstants.SoftMaskLuminosity;
        var bounds = _layer.Bounds;
        var layer = new Layer(bounds);
        var outside = 0.0;
        if (isLuminosity)
        {
            // The group is painted on its backdrop colour, black by default (§11.5.3).
            var space = PageColorSpaceResolver.Resolve(_core, _core.ResolveDict(form.Dictionary[PdfName.Group])?[PdfName.CS], _scope.Resources) ?? ColorSpaceInfo.Device(PdfConstants.DeviceGray);
            var backdrop = _core.ResolveAny(mask[PdfName.BC]).ReadDoubleArray() is { } values && values.Length >= space.Components ? space.ToRgb(values, null, CmykColor.ToRgb) : default;
            outside = Luminosity(backdrop);
            for (var y = bounds.Top; y < bounds.Bottom; y++)
            {
                for (var x = bounds.Left; x < bounds.Right; x++)
                    // ReSharper disable once BadListLineBreaks
                    layer.Paint(x, y, backdrop, 1, 1, RenderingConstants.BlendNormal);
            }
        }

        var transfer = PdfFunction.Build(mask[PdfName.TR], _core);
        var map = Enumerable.Range(0, 256).Select(i => transfer is null ? (byte)i : (byte)Math.Clamp((transfer.Eval(i / 255.0)[0] * 255) + 0.5, 0, 255)).ToArray();
        var matrix = Matrix2D.Multiply(form.GetFormMatrix(), parentMatrix);
        var state = _gs;
        SoftMask? result = null;
        try
        {
            _gs = new GraphicsState { Clip = ClipTo(ReadBox(form.Dictionary[PdfName.BBox]), matrix, bounds) };
            var content = _gs.Clip.IsEmpty ? null : DrawGroup(form, _core.ResolveDict(form.Dictionary[PdfName.Resources]), matrix, new Layer(_gs.Clip.Bounds(bounds)));
            if (content is not null)
                Paint(_gs.Clip, new PaintSource.Painted(content), layer);
            var opacity = new byte[bounds.Width * bounds.Height];
            for (var i = 0; i < opacity.Length; i++)
            {
                var (r, g, b, a) = layer.GetResult(bounds.Left + (i % bounds.Width), bounds.Top + (i / bounds.Width));
                opacity[i] = map[isLuminosity ? (int)(Luminosity((r, g, b)) + 0.5) : a];
            }

            result = new SoftMask(bounds with { Coverage = opacity }, map[(int)(outside + 0.5)]);
        }
        finally
        {
            _gs = state;
            _softMasks[key] = result;
        }

        return result;
    }

    private void Paint(Mask shape, PaintSource source, Layer target)
    {
        var outer = _layer;
        _layer = target;
        Paint(shape, source, 1);
        _layer = outer;
    }

    private static double Luminosity((byte R, byte G, byte B) color) => (0.3 * color.R) + (0.59 * color.G) + (0.11 * color.B);

    private bool IsTrue(PdfObject? value) => _core.ResolveAny(value) is PdfBoolean { Value: true };
}
