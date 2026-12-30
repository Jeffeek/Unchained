using Unchained.Ooxml.Drawing;
using Unchained.Ooxml.Media;
using Unchained.Ooxml.Text;
using Unchained.Pptx.Shapes;

namespace Unchained.Pptx.Slides;

/// <summary>
///     Internal helper that walks a shape collection (shapes, text frames, run hyperlinks),
///     recursing through group shapes and table cells, so features share one traversal definition.
/// </summary>
internal static class ShapeTextWalker
{
    /// <summary>Yields every shape in <paramref name="shapes" />, recursing into group children.</summary>
    public static IEnumerable<Shape> EnumerateAllShapes(IEnumerable<Shape> shapes)
    {
        foreach (var shape in shapes)
        {
            yield return shape;

            if (shape is not GroupShape group)
                continue;

            foreach (var child in EnumerateAllShapes(group.Children))
                yield return child;
        }
    }

    /// <summary>Yields the click and hover actions of the shapes, recursing into groups.</summary>
    public static IEnumerable<HyperlinkAction> EnumerateShapeLinks(IEnumerable<Shape> shapes) =>
        EnumerateAllShapes(shapes).SelectMany(static shape => new[] { shape.ClickAction, shape.HoverAction }).OfType<HyperlinkAction>();

    /// <summary>Yields the images of the background and shapes of a slide, layout or master.</summary>
    public static IEnumerable<EmbeddedImage> EnumerateImages(SlideBackground background, IEnumerable<Shape> shapes) =>
        background.Fill is { Type: FillType.Picture, Picture.Image: { } image }
            ? EnumerateImages(shapes).Prepend(image)
            : EnumerateImages(shapes);

    /// <summary>Yields the image of every picture and picture fill in <paramref name="shapes" />, recursing into groups and table cells.</summary>
    public static IEnumerable<EmbeddedImage> EnumerateImages(IEnumerable<Shape> shapes)
    {
        foreach (var shape in EnumerateAllShapes(shapes))
        {
            if (shape is PictureShape { Image: { } image })
                yield return image;
            if (shape.Fill is { Type: FillType.Picture, Picture.Image: { } fillImage })
                yield return fillImage;
            if (shape is not TableShape table)
                continue;

            for (var r = 0; r < table.Grid.RowCount; r++)
            {
                for (var c = 0; c < table.Grid.ColumnCount; c++)
                {
                    if (table.Grid[c, r].Fill is { Type: FillType.Picture, Picture.Image: { } cellImage })
                        yield return cellImage;
                }
            }
        }
    }

    /// <summary>Yields every run-level click and hover hyperlink across the text frames of <paramref name="shapes" />.</summary>
    public static IEnumerable<RunHyperlink> EnumerateRunHyperlinks(IEnumerable<Shape> shapes) =>
        from run in EnumerateRuns(shapes)
        from link in new[] { run.Format.Hyperlink, run.Format.HoverHyperlink }
        where link is not null
        select link;

    /// <summary>Yields every run across the text frames of <paramref name="shapes" />.</summary>
    public static IEnumerable<Run> EnumerateRuns(IEnumerable<Shape> shapes) =>
        EnumerateTextFrames(shapes).SelectMany(static frame => frame.Paragraphs).SelectMany(static paragraph => paragraph.Runs);

    /// <summary>Yields every text frame carried by the shapes in <paramref name="shapes" />.</summary>
    public static IEnumerable<TextFrame> EnumerateTextFrames(IEnumerable<Shape> shapes)
    {
        foreach (var shape in shapes)
        {
            switch (shape)
            {
                case AutoShape auto:
                    yield return auto.TextFrame;

                break;

                case PictureShape { Caption: { } caption }:
                    yield return caption;

                break;

                case TableShape table:
                    for (var r = 0; r < table.Grid.RowCount; r++)
                    {
                        for (var c = 0; c < table.Grid.ColumnCount; c++)
                            yield return table.Grid[c, r].TextFrame;
                    }

                break;

                case GroupShape group:
                    foreach (var frame in EnumerateTextFrames(group.Children))
                        yield return frame;

                break;
            }
        }
    }
}
