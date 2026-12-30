using System.Xml.Linq;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Core.Xml;
using Unchained.Pptx.Shapes;

namespace Unchained.Pptx.Parsing;

/// <summary>
///     Parses a SmartArt diagram data model (<c>dgm:dataModel</c> from <c>data*.xml</c>) into the
///     hierarchical <see cref="SmartArtNode" /> tree carried by a <see cref="SmartArtShape" />.
/// </summary>
/// <remarks>
///     The data model stores a flat list of points (<c>dgm:pt</c>) plus a list of connections
///     (<c>dgm:cxn</c>). The visible node hierarchy is reconstructed from the connections whose
///     type is the (default) <c>parOf</c> kind — those link a parent point to a child point with a
///     sibling order (<c>srcOrd</c>). Structural points (doc / transitions / presentation) are skipped.
/// </remarks>
internal static class SmartArtParser
{
    private static readonly XNamespace Drawing = "http://schemas.microsoft.com/office/drawing/2008/diagram";

    public static void Parse(XElement dataModel, SmartArtShape shape)
    {
        var ptLst = dataModel.Element(DmlNames.DiagramPointList);
        if (ptLst == null)
            return;

        // Index every point by its model identifier.
        var points = new Dictionary<string, XElement>(StringComparer.Ordinal);
        XElement? docPoint = null;
        foreach (var pt in ptLst.Elements(DmlNames.DiagramPoint))
        {
            var modelId = (string?)pt.Attribute(DmlNames.AttributeModelId);
            if (modelId == null)
                continue;

            points[modelId] = pt;
            if ((string?)pt.Attribute(PmlNames.AttributeType) == "doc")
                docPoint = pt;
        }

        // Build parent → ordered children from the hierarchy connections (those with no explicit
        // type, i.e. the default "parOf" kind). Transition/presentation connections are ignored.
        var childLinks = new Dictionary<string, List<(int Order, string DestId)>>(StringComparer.Ordinal);
        var cxnLst = dataModel.Element(DmlNames.DiagramConnectionList);
        foreach (var cxn in (cxnLst?.Elements(DmlNames.DiagramConnection) ?? [])
                 .Where(static cxn => (string?)cxn.Attribute(PmlNames.AttributeType) == null)) // skip presOf/presParOf/etc.
        {
            var srcId = (string?)cxn.Attribute("srcId");
            var destId = (string?)cxn.Attribute("destId");
            if (srcId == null || destId == null)
                continue;

            var order = (int?)cxn.Attribute("srcOrd") ?? 0;

            if (!childLinks.TryGetValue(srcId, out var list))
                childLinks[srcId] = list = [];
            list.Add((order, destId));
        }

        var rootId = (string?)docPoint?.Attribute(DmlNames.AttributeModelId);
        if (rootId == null)
            return;

        foreach (var node in BuildChildren(rootId, points, childLinks))
            shape.Nodes.Add(node);
    }

    private static List<SmartArtNode> BuildChildren(
        string parentId,
        IReadOnlyDictionary<string, XElement> points,
        IReadOnlyDictionary<string, List<(int Order, string DestId)>> childLinks
    )
    {
        var result = new List<SmartArtNode>();
        if (!childLinks.TryGetValue(parentId, out var children))
            return result;

        foreach (var (_, destId) in children.OrderBy(static c => c.Order))
        {
            if (!points.TryGetValue(destId, out var pt))
                continue;

            var node = new SmartArtNode
            {
                ModelId = destId,
                Text = ReadNodeText(pt)
            };
            foreach (var child in BuildChildren(destId, points, childLinks))
                node.Children.Add(child);

            result.Add(node);
        }

        return result;
    }

    /// <summary>Reads the visible text of a point from its <c>dgm:t</c> body (paragraphs joined by newline).</summary>
    private static string ReadNodeText(XContainer pt)
    {
        var t = pt.Element(DmlNames.DiagramText);
        if (t == null)
            return string.Empty;

        var paragraphs = t.Elements(DmlNames.Paragraph)
            .Select(static p => string.Concat(
                    p.Elements(DmlNames.Run).Select(static r => (string?)r.Element(DmlNames.Text) ?? string.Empty)
                )
            );

        return string.Join("\n", paragraphs).TrimEnd('\n');
    }

    /// <summary>
    ///     Applies the current <see cref="SmartArtNode.Text" /> of each node back onto its matching
    ///     <c>dgm:pt</c> in <paramref name="dataModel" />, so edits are reflected on save. A point whose text was
    ///     edited gets one plain run per line, the others stay as they are; nodes without a model id are skipped.
    ///     The edited text is also written into <paramref name="drawing" />, the cached picture of the diagram that some
    ///     applications show. Returns <see langword="false" /> when nothing was edited.
    /// </summary>
    public static bool ApplyTextEdits(XElement dataModel, IEnumerable<SmartArtNode> nodes, XElement? drawing = null)
    {
        var ptLst = dataModel.Element(DmlNames.DiagramPointList);
        if (ptLst == null)
            return false;

        var byId = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var pt in ptLst.Elements(DmlNames.DiagramPoint))
        {
            var modelId = (string?)pt.Attribute(DmlNames.AttributeModelId);
            if (modelId != null)
                byId[modelId] = pt;
        }

        var edits = new Dictionary<string, (string Old, string New)>(StringComparer.Ordinal);
        foreach (var node in Flatten(nodes).Where(static node => !string.IsNullOrEmpty(node.ModelId)))
        {
            if (!byId.TryGetValue(node.ModelId, out var pt) || ReadNodeText(pt) is var old && old == node.Text)
                continue;

            edits[node.ModelId] = (old, node.Text);
            SetNodeText(pt, node.Text);
        }

        if (drawing != null && edits.Count > 0)
            SetDrawingText(dataModel, drawing, edits);
        return edits.Count > 0;
    }

    // A drawn shape names the presentation point it was drawn for, which presOf connections give its nodes.
    private static void SetDrawingText(XElement dataModel, XElement drawing, Dictionary<string, (string Old, string New)> edits)
    {
        var presented = (dataModel.Element(DmlNames.DiagramConnectionList)?.Elements(DmlNames.DiagramConnection) ?? [])
            .Where(static cxn => (string?)cxn.Attribute(PmlNames.AttributeType) == "presOf")
            .ToLookup(static cxn => (string?)cxn.Attribute("destId") ?? string.Empty, static cxn => (string?)cxn.Attribute("srcId") ?? string.Empty);

        foreach (var shape in drawing.Descendants(Drawing + "sp"))
        {
            foreach (var nodeId in presented[(string?)shape.Attribute(DmlNames.AttributeModelId) ?? string.Empty])
            {
                if (!edits.TryGetValue(nodeId, out var edit))
                    continue;

                // One shape can show several nodes, each in paragraphs of its own.
                var paragraphs = shape.Descendants(DmlNames.Paragraph).ToList();
                var old = edit.Old.Split('\n');
                var start = Enumerable.Range(0, Math.Max(0, paragraphs.Count - old.Length + 1))
                    .Where(i => paragraphs.Skip(i).Take(old.Length).Select(p => string.Concat(p.Elements(DmlNames.Run).Elements(DmlNames.Text).Select(static t => t.Value))).SequenceEqual(old))
                    .DefaultIfEmpty(-1)
                    .First();
                if (start < 0)
                    continue;

                var first = paragraphs[start];
                first.AddBeforeSelf(
                    edit.New.Split('\n').Select(line => new XElement(
                            DmlNames.Paragraph,
                            first.Element(DmlNames.ParagraphProperties),
                            new XElement(DmlNames.Run, first.Elements(DmlNames.Run).Elements(DmlNames.RunProperties).FirstOrDefault(), new XElement(DmlNames.Text, line))
                        )
                    )
                );
                paragraphs.Skip(start).Take(old.Length).ToList().ForEach(static p => p.Remove());
            }
        }
    }

    private static IEnumerable<SmartArtNode> Flatten(IEnumerable<SmartArtNode> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;

            foreach (var child in Flatten(node.Children))
                yield return child;
        }
    }

    private static void SetNodeText(XContainer pt, string text)
    {
        var t = pt.Element(DmlNames.DiagramText);
        if (t == null)
        {
            t = new XElement(
                DmlNames.DiagramText,
                new XElement(DmlNames.BodyProperties),
                new XElement(DmlNames.ListStyle)
            );
            pt.Add(t);
        }

        // Replace all paragraphs with one paragraph per text line.
        t.Elements(DmlNames.Paragraph).Remove();
        var lines = text.Length == 0 ? [string.Empty] : text.Split('\n');
        foreach (var line in lines)
        {
            t.Add(
                new XElement(
                    DmlNames.Paragraph,
                    new XElement(
                        DmlNames.Run,
                        new XElement(DmlNames.RunProperties, new XAttribute(DmlNames.AttributeLanguage, DmlNames.DefaultLanguage)),
                        new XElement(DmlNames.Text, line)
                    )
                )
            );
        }
    }
}
