using System.Diagnostics.CodeAnalysis;
using System.Xml.Linq;
using Unchained.Ooxml.Drawing;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Core.Xml;
using Unchained.Pptx.Parsing;

namespace Unchained.Pptx.Writing;

/// <summary>
///     Writes a fill that may have been loaded from a file: the source element is copied while the model
///     still matches it, so anything the model does not carry survives.
/// </summary>
internal static class LoadedFill
{
    private static readonly XName[] FillNames =
    [
        DmlNames.NoFill, DmlNames.SolidFill, DmlNames.GradientFill, DmlNames.BlipFill, DmlNames.PatternFill, DmlNames.GroupFill
    ];

    /// <summary>The fill element among the children of <paramref name="parent" />, if any.</summary>
    public static XElement? Find(XElement? parent) =>
        parent?.Elements().FirstOrDefault(static e => FillNames.Contains(e.Name));

    /// <summary>
    ///     Returns the fill element to emit for <paramref name="fill" /> loaded from <paramref name="rawParent" />,
    ///     or <see langword="null" /> when the source had none and the model was not changed.
    /// </summary>
    public static XElement? Write(XElement? rawParent, FillFormat fill, IReadOnlySet<string>? written = null)
    {
        var raw = Find(rawParent);
        if (fill.Type == FillType.Picture)
            return WritePicture(raw, fill, written);

        var loaded = new FillFormat();
        if (rawParent != null)
            FillParser.Parse(rawParent, loaded);

        var now = Generate(fill);
        if (fill.IsSpecified != loaded.IsSpecified || !XNode.DeepEquals(Generate(loaded), now))
            return now;

        return raw == null ? null : Detach(raw, written);
    }

    /// <summary>The element <see cref="FillWriter" /> builds for <paramref name="fill" />.</summary>
    public static XElement Generate(FillFormat fill)
    {
        var holder = new XElement("holder");
        FillWriter.Write(holder, fill);
        return holder.Elements().Single();
    }

    /// <summary>
    ///     A copy of loaded XML without relationship ids: the writer assigns new ones, and what they point to
    ///     beyond the model's image and click link (SVG originals, linked pictures, hover targets) is not written.
    ///     Ids in <paramref name="written" /> still resolve in the saved part and stay.
    /// </summary>
    [return: NotNullIfNotNull(nameof(source))]
    public static XElement? Detach(XElement? source, IReadOnlySet<string>? written = null)
    {
        if (source == null)
            return null;

        var copy = new XElement(source);
        var ids = copy.DescendantsAndSelf()
            .Attributes()
            .Where(a => a.Name.Namespace == PmlNames.Relationships && a.Value.Length > 0 && written?.Contains(a.Value) != true)
            .ToList();

        foreach (var id in ids)
        {
            var element = id.Parent!;
            var extension = element.AncestorsAndSelf()
                .FirstOrDefault(static e => e.Name.LocalName == "ext" && e.Parent?.Name.LocalName == "extLst");

            if (extension != null)
                extension.Remove();
            else if (element.Name == DmlNames.Dml + "hlinkHover" || element.Name == DmlNames.Dml + "snd"
                     || (written != null && element.Name.LocalName is "hlinkClick" or "hlinkMouseOver"))
                element.Remove();
            else
                id.Remove();
        }

        return copy;
    }

    private static XElement? WritePicture(XElement? raw, FillFormat fill, IReadOnlySet<string>? written)
    {
        var rawId = (string?)raw?.Element(DmlNames.Blip)?.Attribute(PmlNames.RelationshipEmbed);
        var isLoaded = raw?.Name == DmlNames.BlipFill && rawId == fill.Picture?.RelationshipId;

        // A picture that could not be read may still be among the related parts of a master or layout.
        if (isLoaded && fill.Picture?.Image == null && rawId != null && written?.Contains(rawId) == true)
            return Detach(raw, written);

        // A blipFill without its image shows nothing, so leave the fill out.
        if (fill.Picture?.Image is not { } image)
            return null;

        if (!isLoaded)
            return Generate(fill);

        var copy = Detach(raw!, written);
        if (image.RelationshipId.Length > 0)
            copy.Element(DmlNames.Blip)!.SetAttributeValue(PmlNames.RelationshipEmbed, image.RelationshipId);
        return copy;
    }
}
