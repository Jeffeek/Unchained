using System.Xml.Linq;
using Unchained.Ooxml.Drawing;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Core.Xml;
using Unchained.Pptx.Slides;

namespace Unchained.Pptx.Writing;

/// <summary>
///     Serializes a <see cref="MasterSlide" /> to a PresentationML <c>&lt;p:sldMaster&gt;</c> element.
/// </summary>
internal static class MasterWriter
{
    /// <summary>Returns a <c>&lt;p:sldMaster&gt;</c> root element for the given master.</summary>
    public static XElement Write(
        MasterSlide master,
        string themeUri,
        Dictionary<SlideLayout, string> layoutUris
    )
    {
        // Prefer round-trip fidelity if we have the original element
        if (master.RawElement != null)
            return master.RawElement;

        var sldMaster = new XElement(PmlNames.SlideMaster, SlideWriter.NamespaceDeclarations());

        // Common slide data
        var cSld = new XElement(PmlNames.CommonSlideData);
        if (!string.IsNullOrEmpty(master.Name))
            cSld.Add(new XAttribute(PmlNames.AttributeName, master.Name));

        // A picture would need a relationship from this part, which is not written.
        if (master.Background.Fill.Type != FillType.Picture)
            cSld.Add(BackgroundWriter.Write(master.Background));

        var spTree = SlideWriter.CreateShapeTree(false);

        foreach (var el in master.Shapes.Select(static shape => ShapeWriter.Write(shape)).OfType<XElement>())
            spTree.Add(el);

        cSld.Add(spTree);
        sldMaster.Add(cSld);

        // The slides use the theme colours under their usual names.
        var clrMap = new XElement(PmlNames.Pml + "clrMap");
        foreach (var (name, color) in (ReadOnlySpan<(string, string)>)[("bg1", "lt1"), ("tx1", "dk1"), ("bg2", "lt2"), ("tx2", "dk2")])
            clrMap.Add(new XAttribute(name, color));
        foreach (var name in (ReadOnlySpan<string>)["accent1", "accent2", "accent3", "accent4", "accent5", "accent6", "hlink", "folHlink"])
            clrMap.Add(new XAttribute(name, name));
        sldMaster.Add(clrMap);

        // Layout ID list
        var sldLayoutIdLst = new XElement(PmlNames.SlideLayoutIdList);
        var idCounter = 2147483649u;
        foreach (var layout in master.Layouts)
        {
            sldLayoutIdLst.Add(
                new XElement(
                    PmlNames.SlideLayoutId,
                    new XAttribute(PmlNames.AttributeId, idCounter++),
                    new XAttribute(
                        PmlNames.RelationshipId,
                        layout.RelationshipId.Length > 0 ? layout.RelationshipId : "rId1"
                    )
                )
            );
        }

        sldMaster.Add(sldLayoutIdLst);

        sldMaster.Add(new XElement(PmlNames.Pml + "txStyles"));

        return sldMaster;
    }
}
