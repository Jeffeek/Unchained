using System.Xml.Linq;
using Unchained.Ooxml.Xml;

namespace Unchained.Pptx.Export;

/// <summary>
///     XML namespace constants for the OpenDocument Format (ODF / ISO-IEC 26300), used by the ODP
///     reader and writer. Only the subset needed for presentations is declared here.
/// </summary>
internal static class OdfNames
{
    /// <summary>The ODP package MIME type (also the content of the <c>mimetype</c> entry).</summary>
    public const string PresentationMimeType = "application/vnd.oasis.opendocument.presentation";
    public static readonly XNamespace Office = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
    public static readonly XNamespace Draw = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0";
    public static readonly XNamespace Text = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
    public static readonly XNamespace Style = "urn:oasis:names:tc:opendocument:xmlns:style:1.0";
    public static readonly XNamespace Fo = "urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0";
    public static readonly XNamespace Svg = "urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0";
    public static readonly XNamespace Presentation = "urn:oasis:names:tc:opendocument:xmlns:presentation:1.0";
    public static readonly XNamespace Manifest = "urn:oasis:names:tc:opendocument:xmlns:manifest:1.0";
    public static readonly XNamespace Meta = "urn:oasis:names:tc:opendocument:xmlns:meta:1.0";
    public static readonly XNamespace XLink = "http://www.w3.org/1999/xlink";
    public static readonly XNamespace Dc = OoxmlNamespaces.DublinCore;

    /// <summary>The <c>href</c> XML name.</summary>
    public static readonly XName Href = XLink + "href";

    /// <summary>The <c>name</c> XML name.</summary>
    public static readonly XName DrawName = Draw + "name";

    /// <summary>The <c>frame</c> XML name.</summary>
    public static readonly XName Frame = Draw + "frame";

    /// <summary>The <c>image</c> XML name.</summary>
    public static readonly XName Image = Draw + "image";

    /// <summary>The <c>page</c> XML name.</summary>
    public static readonly XName Page = Draw + "page";

    /// <summary>The <c>text-box</c> XML name.</summary>
    public static readonly XName TextBox = Draw + "text-box";

    /// <summary>The <c>initial-creator</c> XML name.</summary>
    public static readonly XName InitialCreator = Meta + "initial-creator";

    /// <summary>The <c>automatic-styles</c> XML name.</summary>
    public static readonly XName AutomaticStyles = Office + "automatic-styles";

    /// <summary>The <c>body</c> XML name.</summary>
    public static readonly XName Body = Office + "body";

    /// <summary>The <c>meta</c> XML name.</summary>
    public static readonly XName OfficeMeta = Office + "meta";

    /// <summary>The <c>presentation</c> XML name.</summary>
    public static readonly XName OfficePresentation = Office + "presentation";

    /// <summary>The <c>version</c> XML name.</summary>
    public static readonly XName OfficeVersion = Office + "version";

    /// <summary>The <c>visibility</c> XML name.</summary>
    public static readonly XName Visibility = Presentation + "visibility";

    /// <summary>The <c>page-layout</c> XML name.</summary>
    public static readonly XName PageLayout = Style + "page-layout";

    /// <summary>The <c>page-layout-properties</c> XML name.</summary>
    public static readonly XName PageLayoutProperties = Style + "page-layout-properties";

    /// <summary>The <c>name</c> XML name.</summary>
    public static readonly XName StyleName = Style + "name";

    /// <summary>The <c>height</c> XML name.</summary>
    public static readonly XName Height = Svg + "height";

    /// <summary>The <c>width</c> XML name.</summary>
    public static readonly XName Width = Svg + "width";

    /// <summary>The <c>x</c> XML name.</summary>
    public static readonly XName X = Svg + "x";

    /// <summary>The <c>y</c> XML name.</summary>
    public static readonly XName Y = Svg + "y";

    /// <summary>The <c>p</c> XML name.</summary>
    public static readonly XName Paragraph = Text + "p";

    /// <summary>The <c>span</c> XML name.</summary>
    public static readonly XName Span = Text + "span";

    /// <summary>The <c>page-height</c> XML name.</summary>
    public static readonly XName PageHeight = Fo + "page-height";

    /// <summary>The <c>page-width</c> XML name.</summary>
    public static readonly XName PageWidth = Fo + "page-width";

    /// <summary>The ODF version written to every part.</summary>
    public const string Version = "1.2";
}
