using DocumentFormat.OpenXml.Packaging;
using System.Text;
using Unchained.Ooxml.Engine;
using Unchained.Ooxml.Opc;
using Unchained.Pptx.Core;
using Unchained.Pptx.Core.Xml;
using Unchained.Pptx.Models;

namespace Unchained.Pptx.Parsing;

/// <summary>
///     Reads a presentation that the Open XML SDK opened. The SDK takes care of the package, and
///     <see cref="PresentationParser" /> reads the parts, so both ways of loading give the same model.
/// </summary>
internal static class OpenXmlPresentationParser
{
    public static ParsedPresentation Parse(byte[] data, OpenOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        var wasEncrypted = PresentationParser.Decrypt(ref data, options);

        // Opened editable and kept open: ownership passes to ParsedPresentation -> the document,
        // so a later SDK-backed save (M5) can mutate this same package in place (parts that the
        // model does not touch pass through unchanged). Disposed here only if parsing fails.
        var engine = OoxmlEngine.Open(data);
        try
        {
            if (engine.Format != OoxmlFormat.Presentation)
                throw new PptxException($"Expected a presentation package but found {engine.Format}.");

            var result = PresentationParser.ParsePackage(CopyParts((PresentationDocument)engine.Package), engine);
            result.Protection.IsEncrypted = wasEncrypted;
            return result;
        }
        catch
        {
            engine.Dispose();
            throw;
        }
    }

    private static OpcPackage CopyParts(PresentationDocument document)
    {
        var package = OpcPackage.CreateEmpty();
        foreach (var part in document.Parts)
            package.AddPackageRelationship(part.RelationshipId, part.OpenXmlPart.RelationshipType, part.OpenXmlPart.Uri.ToString());

        foreach (var part in document.GetAllParts())
        {
            var uri = part.Uri.ToString();
            _ = package.AddOrReplacePart(uri, part.ContentType, Read(part, document.StrictRelationshipFound));
            foreach (var target in part.Parts)
                package.AddRelationship(uri, target.RelationshipId, target.OpenXmlPart.RelationshipType, target.OpenXmlPart.Uri.ToString());
            foreach (var target in part.ExternalRelationships)
                package.AddRelationship(uri, target.Id, target.RelationshipType, target.Uri.OriginalString, true);
            foreach (var target in part.HyperlinkRelationships)
                package.AddRelationship(uri, target.Id, target.RelationshipType, target.Uri.OriginalString, target.IsExternal);

            // Sounds and videos are not among the parts of a document.
            foreach (var target in part.DataPartReferenceRelationships)
            {
                var media = target.DataPart.Uri.ToString();
                if (package.TryGetPart(media) == null)
                    _ = package.AddOrReplacePart(media, target.DataPart.ContentType, Read(target.DataPart.GetStream()));
                package.AddRelationship(uri, target.Id, target.RelationshipType, media);
            }
        }

        return package;
    }

    private static byte[] Read(OpenXmlPart part, bool isStrict)
    {
        // The typed DOM has the usual namespaces, where the stream of an ISO strict file has its own.
        if (isStrict && part.RootElement is { } root)
            return Encoding.UTF8.GetBytes(root.OuterXml);

        return Read(part.GetStream());
    }

    private static byte[] Read(Stream source)
    {
        using var stream = source;
        using var data = new MemoryStream();
        stream.CopyTo(data);
        return data.ToArray();
    }
}
