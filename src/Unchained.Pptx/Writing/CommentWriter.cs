using System.Globalization;
using System.Xml.Linq;
using Unchained.Ooxml.Charts;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Comments;
using Unchained.Pptx.Core.Xml;

namespace Unchained.Pptx.Writing;

/// <summary>
///     Serializes slide comments to the <c>&lt;p:cmLst&gt;</c> format used in a
///     <c>ppt/comments/commentN.xml</c> OPC part.
/// </summary>
internal static class CommentWriter
{
    /// <summary>
    ///     Generates the comment part XML for a slide's comment list.
    /// </summary>
    public static XDocument Write(IEnumerable<Comment> comments)
    {
        var pml = PmlNames.Pml;
        var root = new XElement(
            pml + "cmLst",
            new XAttribute(XNamespace.Xmlns + "p", pml.NamespaceName)
        );

        foreach (var comment in comments)
        {
            var cm = new XElement(
                PmlNames.Comment,
                new XAttribute("authorId", comment.Author.Id),
                new XAttribute("dt", comment.CreatedAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)),
                new XAttribute(CmlNames.AttributeIndex, comment.Index)
            );

            cm.Add(
                new XElement(
                    PmlNames.CommentPosition,
                    new XAttribute(DmlNames.AttributeX, comment.Position.X.Value),
                    new XAttribute(DmlNames.AttributeY, comment.Position.Y.Value)
                )
            );

            cm.Add(new XElement(PmlNames.CommentText, comment.Text));

            root.Add(cm);
        }

        return new XDocument(OoXmlHelper.Declaration(), root);
    }
}
