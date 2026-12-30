using System.Xml.Linq;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Core.Xml;
using Unchained.Pptx.Slides;

namespace Unchained.Pptx.Writing;

/// <summary>
///     Serializes a <see cref="MasterSlide" /> to a PresentationML <c>&lt;p:sldMaster&gt;</c> element.
/// </summary>
internal static class MasterWriter
{
    private static readonly XName ColorMap = PmlNames.Pml + "clrMap";

    /// <summary>Returns a <c>&lt;p:sldMaster&gt;</c> root element for the given master.</summary>
    public static XElement Write(MasterSlide master, IReadOnlySet<string> relationshipIds)
    {
        // Prefer round-trip fidelity if we have the original element
        if (master.RawElement != null)
        {
            var loaded = SlideWriter.WriteLoaded(master.RawElement, master.Name, master.Background, master.Shapes, relationshipIds);
            loaded.Element(PmlNames.SlideLayoutIdList)?.Remove();
            loaded.Element(ColorMap)?.AddAfterSelf(WriteLayoutIds(master));
            SlideWriter.RemoveTimingOfRemovedShapes(loaded);
            return loaded;
        }

        var sldMaster = new XElement(PmlNames.SlideMaster, SlideWriter.NamespaceDeclarations());

        // Common slide data
        var cSld = new XElement(PmlNames.CommonSlideData);
        if (!string.IsNullOrEmpty(master.Name))
            cSld.Add(new XAttribute(PmlNames.AttributeName, master.Name));

        cSld.Add(BackgroundWriter.Write(master.Background));

        var spTree = SlideWriter.CreateShapeTree(false);

        foreach (var el in master.Shapes.Select(static shape => ShapeWriter.Write(shape)).OfType<XElement>())
            spTree.Add(el);

        cSld.Add(spTree);
        sldMaster.Add(cSld);

        // The slides use the theme colours under their usual names.
        var clrMap = new XElement(ColorMap);
        foreach (var (name, color) in (ReadOnlySpan<(string, string)>)[("bg1", "lt1"), ("tx1", "dk1"), ("bg2", "lt2"), ("tx2", "dk2")])
            clrMap.Add(new XAttribute(name, color));
        foreach (var name in (ReadOnlySpan<string>)["accent1", "accent2", "accent3", "accent4", "accent5", "accent6", "hlink", "folHlink"])
            clrMap.Add(new XAttribute(name, name));
        sldMaster.Add(clrMap);

        sldMaster.Add(WriteLayoutIds(master));

        sldMaster.Add(new XElement(PmlNames.Pml + "txStyles"));

        return sldMaster;
    }

    // Layout ids follow the id of their master, because masters and layouts share one id range.
    private static XElement WriteLayoutIds(MasterSlide master) =>
        new(
            PmlNames.SlideLayoutIdList,
            master.Layouts.Select((layout, i) => new XElement(
                    PmlNames.SlideLayoutId,
                    new XAttribute(PmlNames.AttributeId, master.MasterId + 1 + (uint)i),
                    new XAttribute(PmlNames.RelationshipId, layout.RelationshipId)
                )
            )
        );
}
