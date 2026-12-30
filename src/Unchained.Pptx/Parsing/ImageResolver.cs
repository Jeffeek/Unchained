using Unchained.Ooxml.Drawing;
using Unchained.Ooxml.Media;
using Unchained.Ooxml.Opc;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Core.Xml;
using Unchained.Pptx.Media;
using Unchained.Pptx.Shapes;
using Unchained.Pptx.Slides;

namespace Unchained.Pptx.Parsing;

/// <summary>
///     Gives the pictures and picture fills of a parsed slide, layout or master their images. A picture that
///     several of them show is one image in the media store.
/// </summary>
internal sealed class ImageResolver(OpcPackage package, MediaStore mediaStore)
{
    /// <summary>Resolves the images of <paramref name="background" /> and <paramref name="shapes" />, which were read from <paramref name="part" />.</summary>
    public void Resolve(OpcPart part, SlideBackground background, ShapeCollection shapes)
    {
        ResolveFillImage(part, background.Fill);
        ResolveImagesInCollection(part, shapes);
    }

    private void ResolveFillImage(OpcPart part, FillFormat fill)
    {
        if (fill is { Type: FillType.Picture, Picture: { Image: null, RelationshipId: { } relationshipId } picture })
            picture.Image = ResolveImageRelationship(part, relationshipId);
    }

    private void ResolveImagesInCollection(OpcPart part, ShapeCollection shapes)
    {
        foreach (var shape in shapes)
        {
            // Resolve PictureShape blipFill (p:pic/p:blipFill/a:blip r:embed)
            if (shape is PictureShape { Image: null } pictureShape)
            {
                var rawEl = pictureShape.RawElement;
                if (rawEl != null)
                {
                    var blipFill = rawEl.Element(PmlNames.BlipFill);
                    var blip = blipFill?.Element(DmlNames.Blip);
                    var rId = (string?)blip?.Attribute(PmlNames.RelationshipEmbed)
                              ?? (string?)blip?.Attribute(PmlNames.RelationshipId);
                    if (rId != null)
                        pictureShape.Image = ResolveImageRelationship(part, rId);
                }
            }

            // Resolve spPr blipFill on any shape type (e.g. AutoShape background images)
            ResolveFillImage(part, shape.Fill);

            if (shape is TableShape table)
            {
                for (var r = 0; r < table.Grid.RowCount; r++)
                {
                    for (var c = 0; c < table.Grid.ColumnCount; c++)
                        ResolveFillImage(part, table.Grid[c, r].Fill);
                }
            }

            // Recurse into groups
            if (shape is GroupShape group)
                ResolveImagesInCollection(part, group.Children);
        }
    }

    private EmbeddedImage? ResolveImageRelationship(OpcPart sourcePart, string relationshipId)
    {
        var rel = sourcePart.FindRelationshipById(relationshipId);

        if (rel == null)
            return null;

        var imageUri = sourcePart.ResolveUri(rel.TargetUri);
        var imagePart = package.TryGetPart(imageUri);
        if (imagePart == null)
            return null;

        // Check if already in the media store (dedup by URI)
        var existing = mediaStore.Images.FirstOrDefault(img =>
            img.PartUri.Equals(imageUri, StringComparison.OrdinalIgnoreCase)
        );

        if (existing != null)
            return existing;

        var image = new EmbeddedImage(imagePart.ContentType, imagePart.Data)
        {
            PartUri = imageUri,
            RelationshipId = relationshipId
        };
        return mediaStore.AddImage(image);
    }
}
