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

        var spTree = SlideWriter.CreateShapeTree(false);

        foreach (var el in master.Shapes.Select(static shape => ShapeWriter.Write(shape)).OfType<XElement>())
            spTree.Add(el);

        cSld.Add(spTree);
        sldMaster.Add(cSld);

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
        sldMaster.Add(SlideWriter.MasterColorMapping());

        return sldMaster;
    }
}
