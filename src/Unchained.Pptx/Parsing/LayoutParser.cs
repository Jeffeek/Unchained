using Unchained.Ooxml.Opc;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Core.Xml;
using Unchained.Pptx.Media;
using Unchained.Pptx.Models.Themes;
using Unchained.Pptx.Slides;

namespace Unchained.Pptx.Parsing;

/// <summary>
///     Parses a slide layout OPC part into a <see cref="SlideLayout" />.
/// </summary>
internal sealed class LayoutParser(OpcPackage package, MediaStore? mediaStore = null)
{
    /// <summary>
    ///     Parses the layout at <paramref name="partUri" /> and returns a <see cref="SlideLayout" />.
    /// </summary>
    public SlideLayout Parse(string partUri, string relationshipId)
    {
        var part = package.TryGetPart(partUri);
        if (part == null)
            return new SlideLayout { PartUri = partUri, RelationshipId = relationshipId };

        var doc = OoXmlHelper.ParseDrawingXml(part.Data);
        var root = doc.Root;

        var layout = new SlideLayout
        {
            PartUri = partUri,
            RelationshipId = relationshipId
        };

        if (root == null)
            return layout;

        layout.LayoutType = ParseLayoutType(root.GetAttr(PmlNames.AttributeType, string.Empty));
        layout.RawElement = root;
        layout.RelatedParts = RelatedPartReader.Read(package, part);

        // Parse shapes from the common slide data
        var cSld = root.Element(PmlNames.CommonSlideData);
        // Earlier versions of this library wrote the name on the root.
        layout.Name = cSld?.GetAttr(PmlNames.AttributeName) ?? root.GetAttr(PmlNames.AttributeName, string.Empty);
        BackgroundParser.Parse(cSld?.Element(PmlNames.Background), layout.Background);
        if (cSld?.Element(PmlNames.ShapeTree) is { } spTree)
            new ShapeParser().ParseTree(spTree, layout.Shapes);

        new ImageResolver(package, mediaStore ?? new MediaStore()).Resolve(part, layout.Background, layout.Shapes);
        return layout;
    }

    internal static LayoutType ParseLayoutType(string? value) => value switch
    {
        "blank" => LayoutType.Blank,
        "title" => LayoutType.Title,
        "tx" or "obj" or "twoObj" => LayoutType.TitleAndContent,
        "twoTxTwoObj" => LayoutType.TitleAndTwoContent,
        "titleOnly" => LayoutType.TitleOnly,
        "secHead" => LayoutType.SectionHeader,
        "twoTx" => LayoutType.TwoTextColumns,
        "vertTx" => LayoutType.TitleAndVerticalText,
        "picTx" => LayoutType.PictureWithCaption,
        "ctrTitle" => LayoutType.TitleSlide,
        _ => LayoutType.Custom
    };
}
