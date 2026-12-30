using System.Xml.Linq;
using Unchained.Ooxml.Opc;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Core.Xml;
using Unchained.Pptx.Media;
using Unchained.Pptx.Slides;

namespace Unchained.Pptx.Parsing;

/// <summary>
///     Parses a slide master OPC part into a <see cref="MasterSlide" />, including its
///     associated theme and all slide layouts.
/// </summary>
internal sealed class MasterParser(OpcPackage package, MediaStore? mediaStore = null)
{
    private readonly MediaStore _mediaStore = mediaStore ?? new MediaStore();

    /// <summary>
    ///     Parses the master at <paramref name="partUri" /> and returns a fully populated
    ///     <see cref="MasterSlide" /> with theme and layouts.
    /// </summary>
    public MasterSlide Parse(string partUri, string relationshipId)
    {
        var part = package.TryGetPart(partUri);
        if (part == null)
            return new MasterSlide { PartUri = partUri, RelationshipId = relationshipId };

        var doc = OoXmlHelper.ParseDrawingXml(part.Data);
        var root = doc.Root;

        var master = new MasterSlide
        {
            PartUri = partUri,
            RelationshipId = relationshipId,
            RawElement = root,
            RelatedParts = RelatedPartReader.Read(package, part)
        };

        if (root == null)
            return master;

        // Parse theme
        var themeRel = part.FindRelationship(PmlNames.RelTypeTheme);
        if (themeRel != null)
        {
            var themeUri = part.ResolveUri(themeRel.TargetUri);
            var themePart = package.TryGetPart(themeUri);
            if (themePart != null)
            {
                master.Theme = ThemeParser.Parse(themePart.Data);
                master.Theme.RelatedParts = RelatedPartReader.Read(package, themePart);
            }
        }

        // Parse shapes
        var cSld = root.Element(PmlNames.CommonSlideData);
        master.Name = cSld?.GetAttr(PmlNames.AttributeName) ?? string.Empty;
        BackgroundParser.Parse(cSld?.Element(PmlNames.Background), master.Background);
        var spTree = cSld?.Element(PmlNames.ShapeTree);
        if (spTree != null)
        {
            var shapeParser = new ShapeParser();
            shapeParser.ParseTree(spTree, master.Shapes);
        }

        new ImageResolver(package, _mediaStore).Resolve(part, master.Background, master.Shapes);

        // Parse layouts, in the order of the master: PowerPoint stores the relationships in any order.
        var order = root.Elements(PmlNames.SlideLayoutIdList).Elements().Select(static e => (string?)e.Attribute(PmlNames.RelationshipId)).ToList();
        var layoutParser = new LayoutParser(package, _mediaStore);
        foreach (var layout in from layoutRel in part.FindRelationships(PmlNames.RelTypeSlideLayout)
                               orderby (uint)order.IndexOf(layoutRel.Id)
                               let layoutUri = part.ResolveUri(layoutRel.TargetUri)
                               select layoutParser.Parse(layoutUri, layoutRel.Id))
        {
            layout.Master = master;
            master.Layouts.Add(layout);
        }

        return master;
    }
}
