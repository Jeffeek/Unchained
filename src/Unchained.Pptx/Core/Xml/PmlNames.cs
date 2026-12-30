using System.Xml.Linq;
using Unchained.Ooxml.Xml;

namespace Unchained.Pptx.Core.Xml;

/// <summary>
///     PresentationML XML namespace constants and commonly-used element/attribute names.
///     All values are taken directly from ECMA-376 5th Edition.
/// </summary>
internal static class PmlNames
{
    // ── Relationship type URIs ────────────────────────────────────────────────

    private const string RelBase = OoxmlNamespaces.OfficeDocument + "/";
    private const string PkgRelBase = OoxmlNamespaces.PackageRelationships + "/";

    /// <summary>Relationship type for the presentation part.</summary>
    public const string RelTypePresentation = RelBase + "officeDocument";

    /// <summary>Relationship type for a slide part.</summary>
    public const string RelTypeSlide = RelBase + "slide";

    /// <summary>Relationship type for a slide layout part.</summary>
    public const string RelTypeSlideLayout = RelBase + "slideLayout";

    /// <summary>Relationship type for a slide master part.</summary>
    public const string RelTypeSlideMaster = RelBase + "slideMaster";

    /// <summary>Relationship type for a theme part.</summary>
    public const string RelTypeTheme = RelBase + OoxmlNamespaces.RelTheme;

    /// <summary>Relationship type for a notes slide part.</summary>
    public const string RelTypeNotesSlide = RelBase + "notesSlide";

    /// <summary>Relationship type for a notes master part.</summary>
    public const string RelTypeNotesMaster = RelBase + "notesMaster";
    public const string RelTypeHandoutMaster = RelBase + "handoutMaster";

    /// <summary>Relationship type for an image.</summary>
    public const string RelTypeImage = RelBase + OoxmlNamespaces.RelImage;

    /// <summary>Relationship type for an audio file.</summary>
    public const string RelTypeAudio = RelBase + "audio";

    /// <summary>Relationship type for a video file.</summary>
    public const string RelTypeVideo = RelBase + "video";
    public const string RelTypeMedia = "http://schemas.microsoft.com/office/2007/relationships/media";

    /// <summary>Relationship type for a chart part.</summary>
    public const string RelTypeChart = RelBase + OoxmlNamespaces.RelChart;

    /// <summary>Relationship type for a slide comment part.</summary>
    public const string RelTypeComments = RelBase + OoxmlNamespaces.RelComments;

    /// <summary>Relationship type for the presentation-level comment authors part.</summary>
    public const string RelTypeCommentAuthors = RelBase + "commentAuthors";

    /// <summary>Relationship type for a hyperlink.</summary>
    public const string RelTypeHyperlink = RelBase + OoxmlNamespaces.RelHyperlink;

    /// <summary>Relationship type for core properties (package level).</summary>
    public const string RelTypeCoreProperties = PkgRelBase + OoxmlNamespaces.RelCoreProperties;

    /// <summary>Relationship type for extended (app) properties.</summary>
    public const string RelTypeExtendedProperties = RelBase + OoxmlNamespaces.RelExtendedProperties;

    /// <summary>Relationship type for an embedded font part (<c>/ppt/fonts/*.fntdata</c>).</summary>
    public const string RelTypeFont = RelBase + "font";

    /// <summary>Relationship type for the presentation-properties part (<c>presProps.xml</c>).</summary>
    public const string RelTypePresProps = RelBase + "presProps";
    public const string RelTypeTableStyles = RelBase + "tableStyles";

    /// <summary>Relationship type from a slide to the VML drawing of its OLE objects.</summary>
    public const string RelTypeVmlDrawing = RelBase + "vmlDrawing";

    /// <summary>Relationship type for the VBA macro project part (<c>vbaProject.bin</c>).</summary>
    public const string RelTypeVbaProject =
        "http://schemas.microsoft.com/office/2006/relationships/vbaProject";

    /// <summary>Relationship type for the digital-signature origin part (package level).</summary>
    public const string RelTypeDigitalSignatureOrigin =
        "http://schemas.openxmlformats.org/package/2006/relationships/digital-signature/origin";

    /// <summary>Relationship type for an individual XML digital-signature part.</summary>
    public const string RelTypeDigitalSignature =
        "http://schemas.openxmlformats.org/package/2006/relationships/digital-signature/signature";

    /// <summary>Relationship type for a SmartArt diagram data part (<c>/ppt/diagrams/data*.xml</c>).</summary>
    public const string RelTypeDiagramData = RelBase + "diagramData";

    /// <summary>Relationship type for a SmartArt diagram layout-definition part.</summary>
    public const string RelTypeDiagramLayout = RelBase + "diagramLayout";

    /// <summary>Relationship type for a SmartArt diagram quick-style part.</summary>
    public const string RelTypeDiagramQuickStyle = RelBase + "diagramQuickStyle";

    /// <summary>Relationship type for a SmartArt diagram colors part.</summary>
    public const string RelTypeDiagramColors = RelBase + "diagramColors";

    /// <summary>Microsoft extension relationship type for the pre-rendered SmartArt drawing part.</summary>
    public const string RelTypeDiagramDrawing =
        "http://schemas.microsoft.com/office/2007/relationships/diagramDrawing";

    /// <summary>The <c>typeface</c> attribute on <c>&lt;p:font&gt;</c>.</summary>
    public const string AttributeTypeface = "typeface";

    // ── Content types ─────────────────────────────────────────────────────────

    /// <summary>Content type for <c>presentation.xml</c>.</summary>
    public const string ContentTypePresentation =
        "application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml";

    /// <summary>Content type for a slide part.</summary>
    public const string ContentTypeSlide =
        "application/vnd.openxmlformats-officedocument.presentationml.slide+xml";

    /// <summary>Content type for a slide layout part.</summary>
    public const string ContentTypeSlideLayout =
        "application/vnd.openxmlformats-officedocument.presentationml.slideLayout+xml";

    /// <summary>Content type for a slide master part.</summary>
    public const string ContentTypeSlideMaster =
        "application/vnd.openxmlformats-officedocument.presentationml.slideMaster+xml";

    /// <summary>Content type for a theme part.</summary>
    public const string ContentTypeTheme = OoxmlContentTypes.Theme;

    /// <summary>Content type for a notes slide part.</summary>
    public const string ContentTypeNotesSlide =
        "application/vnd.openxmlformats-officedocument.presentationml.notesSlide+xml";

    /// <summary>Content type for a notes master part.</summary>
    public const string ContentTypeNotesMaster =
        "application/vnd.openxmlformats-officedocument.presentationml.notesMaster+xml";

    /// <summary>Content type for core properties.</summary>
    public const string ContentTypeCoreProperties = OoxmlContentTypes.CoreProperties;

    /// <summary>Content type for extended (app) properties.</summary>
    public const string ContentTypeExtendedProperties = OoxmlContentTypes.ExtendedProperties;

    /// <summary>Content type for a chart part.</summary>
    public const string ContentTypeChart = OoxmlContentTypes.Chart;

    /// <summary>Content type for a slide comment part.</summary>
    public const string ContentTypeComments =
        "application/vnd.openxmlformats-officedocument.presentationml.comments+xml";

    /// <summary>Content type for the comment authors part.</summary>
    public const string ContentTypeCommentAuthors =
        "application/vnd.openxmlformats-officedocument.presentationml.commentAuthors+xml";

    /// <summary>Content type for the presentation-properties part (<c>presProps.xml</c>).</summary>
    public const string ContentTypePresProps =
        "application/vnd.openxmlformats-officedocument.presentationml.presProps+xml";

    public const string ContentTypeTableStyles =
        "application/vnd.openxmlformats-officedocument.presentationml.tableStyles+xml";

    /// <summary>Content type for a macro-enabled presentation part (<c>.pptm</c> main part).</summary>
    public const string ContentTypePresentationMacroEnabled =
        "application/vnd.ms-powerpoint.presentation.macroEnabled.main+xml";

    /// <summary>Content type for the VBA macro project binary (<c>vbaProject.bin</c>).</summary>
    public const string ContentTypeVbaProject =
        "application/vnd.ms-office.vbaProject";

    /// <summary>Content type for the digital-signature origin part.</summary>
    public const string ContentTypeDigitalSignatureOrigin =
        "application/vnd.openxmlformats-package.digital-signature-origin";

    /// <summary>Content type for an individual XML digital-signature part.</summary>
    public const string ContentTypeDigitalSignature =
        "application/vnd.openxmlformats-package.digital-signature-xmlsignature+xml";

    /// <summary>Content type for a SmartArt diagram data part.</summary>
    public const string ContentTypeDiagramData =
        "application/vnd.openxmlformats-officedocument.drawingml.diagramData+xml";

    /// <summary>Content type for a SmartArt diagram layout-definition part.</summary>
    public const string ContentTypeDiagramLayout =
        "application/vnd.openxmlformats-officedocument.drawingml.diagramLayout+xml";

    /// <summary>Content type for a SmartArt diagram quick-style part.</summary>
    public const string ContentTypeDiagramQuickStyle =
        "application/vnd.openxmlformats-officedocument.drawingml.diagramStyle+xml";

    /// <summary>Content type for a SmartArt diagram colors part.</summary>
    public const string ContentTypeDiagramColors =
        "application/vnd.openxmlformats-officedocument.drawingml.diagramColors+xml";

    /// <summary>Content type for the Microsoft-extension pre-rendered SmartArt drawing part.</summary>
    public const string ContentTypeDiagramDrawing =
        "application/vnd.ms-office.drawingml.diagramDrawing+xml";

    /// <summary>The <c>showMasterSp</c> attribute on <c>p:sld</c>/<c>p:sldLayout</c> (default true).</summary>
    public const string AttributeShowMasterShapes = "showMasterSp";

    /// <summary>Slide identifier attribute: <c>id</c></summary>
    public const string AttributeId = "id";

    /// <summary>Slide name attribute: <c>name</c></summary>
    public const string AttributeName = "name";

    /// <summary>Hidden slide attribute: <c>show</c> (0 = hidden).</summary>
    public const string AttributeShow = "show";

    /// <summary>Placeholder type attribute: <c>type</c></summary>
    public const string AttributeType = "type";

    /// <summary>Duration attribute: <c>dur</c></summary>
    public const string AttributeDuration = "dur";

    /// <summary>Delay attribute: <c>delay</c></summary>
    public const string AttributeDelay = "delay";

    /// <summary>Length attribute: <c>len</c></summary>
    public const string AttributeLength = "len";

    /// <summary>Direction attribute: <c>dir</c></summary>
    public const string AttributeDirection = "dir";

    /// <summary>Width attribute: <c>w</c></summary>
    public const string AttributeWidthPx = "w";

    /// <summary>Height attribute: <c>h</c></summary>
    public const string AttributeHeightPx = "h";

    /// <summary>Vertical anchor: <c>anchor</c></summary>
    public const string AttributeAnchor = "anchor";

    /// <summary>Wrap text: <c>wrap</c></summary>
    public const string AttributeWrap = "wrap";

    /// <summary>Material preset: <c>prstMaterial</c></summary>
    public const string AttributePrstMaterial = "prstMaterial";

    /// <summary>Width in EMU: <c>cx</c></summary>
    public const string AttributeWidth = "cx";

    /// <summary>Height in EMU: <c>cy</c></summary>
    public const string AttributeHeight = "cy";
    // ── Namespaces ───────────────────────────────────────────────────────────

    /// <summary>PresentationML main namespace: <c>http://schemas.openxmlformats.org/presentationml/2006/main</c></summary>
    public static readonly XNamespace Pml = "http://schemas.openxmlformats.org/presentationml/2006/main";

    /// <summary>Relationship namespace: <c>http://schemas.openxmlformats.org/officeDocument/2006/relationships</c></summary>
    public static readonly XNamespace Relationships = OoxmlNamespaces.OfficeDocument;

    /// <summary>PowerPoint 2010 namespace (<c>p14</c>).</summary>
    public static readonly XNamespace PowerPoint2010 = "http://schemas.microsoft.com/office/powerpoint/2010/main";

    /// <summary>PowerPoint 2015 namespace (<c>p159</c>), which has the morph transition.</summary>
    public static readonly XNamespace PowerPoint2015 = "http://schemas.microsoft.com/office/powerpoint/2015/09/main";

    /// <summary>Markup compatibility namespace.</summary>
    public static readonly XNamespace MarkupCompatibility = "http://schemas.openxmlformats.org/markup-compatibility/2006";

    // ── Embedded fonts ──────────────────────────────────────────────────────────

    /// <summary><c>&lt;p:embeddedFontLst&gt;</c> — list of embedded fonts in presentation.xml.</summary>
    public static readonly XName EmbeddedFontList = Pml + "embeddedFontLst";

    /// <summary><c>&lt;p:embeddedFont&gt;</c> — one embedded typeface with its style variants.</summary>
    public static readonly XName EmbeddedFont = Pml + "embeddedFont";

    /// <summary><c>&lt;p:font&gt;</c> — the typeface descriptor (carries the <c>typeface</c> attribute).</summary>
    public static readonly XName Font = Pml + "font";

    /// <summary><c>&lt;p:regular&gt;</c> — regular style variant reference.</summary>
    public static readonly XName FontRegular = Pml + "regular";

    /// <summary><c>&lt;p:bold&gt;</c> — bold style variant reference.</summary>
    public static readonly XName FontBold = Pml + "bold";

    /// <summary><c>&lt;p:italic&gt;</c> — italic style variant reference.</summary>
    public static readonly XName FontItalic = Pml + "italic";

    /// <summary><c>&lt;p:boldItalic&gt;</c> — bold-italic style variant reference.</summary>
    public static readonly XName FontBoldItalic = Pml + "boldItalic";

    // ── PresentationML element names ──────────────────────────────────────────

    /// <summary><c>&lt;p:presentation&gt;</c> — root element of the presentation part.</summary>
    public static readonly XName Presentation = Pml + "presentation";

    /// <summary><c>&lt;p:sldMasterIdLst&gt;</c> — list of slide master IDs.</summary>
    public static readonly XName SlideMasterIdList = Pml + "sldMasterIdLst";

    /// <summary><c>&lt;p:sldMasterId&gt;</c> — one slide master entry.</summary>
    public static readonly XName SlideMasterId = Pml + "sldMasterId";

    /// <summary><c>&lt;p:sldIdLst&gt;</c> — ordered list of slide IDs.</summary>
    public static readonly XName SlideIdList = Pml + "sldIdLst";

    /// <summary><c>&lt;p:sldId&gt;</c> — one slide entry.</summary>
    public static readonly XName SlideId = Pml + "sldId";

    /// <summary><c>&lt;p:sldSz&gt;</c> — slide size (cx/cy in EMU).</summary>
    public static readonly XName SlideSize = Pml + "sldSz";

    /// <summary><c>&lt;p:notesSz&gt;</c> — notes slide size.</summary>
    public static readonly XName NotesSize = Pml + "notesSz";

    /// <summary><c>&lt;p:sld&gt;</c> — root element of a slide part.</summary>
    public static readonly XName Slide = Pml + "sld";

    /// <summary><c>&lt;p:cSld&gt;</c> — common slide data.</summary>
    public static readonly XName CommonSlideData = Pml + "cSld";

    /// <summary><c>&lt;p:childTnLst&gt;</c> — child timing elements.</summary>
    public static readonly XName ChildTimingElements = Pml + "childTnLst";

    /// <summary><c>&lt;p:spTree&gt;</c> — shape tree (container for all shapes on a slide).</summary>
    public static readonly XName ShapeTree = Pml + "spTree";

    /// <summary><c>&lt;p:sp&gt;</c> — shape (AutoShape or TextBox).</summary>
    public static readonly XName Shape = Pml + "sp";

    /// <summary><c>&lt;p:pic&gt;</c> — picture shape.</summary>
    public static readonly XName Picture = Pml + "pic";

    /// <summary><c>&lt;p:graphicFrame&gt;</c> — graphic frame (contains charts, tables, diagrams).</summary>
    public static readonly XName GraphicFrame = Pml + "graphicFrame";

    /// <summary><c>&lt;p:grpSp&gt;</c> — group shape.</summary>
    public static readonly XName GroupShape = Pml + "grpSp";

    /// <summary><c>&lt;p:cxnSp&gt;</c> — connector shape.</summary>
    public static readonly XName Connector = Pml + "cxnSp";

    /// <summary><c>&lt;p:nvSpPr&gt;</c> — non-visual shape properties.</summary>
    public static readonly XName NonVisualShapeProperties = Pml + "nvSpPr";

    /// <summary><c>&lt;p:nvPicPr&gt;</c> — non-visual picture properties.</summary>
    public static readonly XName NonVisualPictureProperties = Pml + "nvPicPr";

    /// <summary><c>&lt;p:nvCxnSpPr&gt;</c> — non-visual connector properties.</summary>
    public static readonly XName NonVisualConnectorProperties = Pml + "nvCxnSpPr";

    /// <summary><c>&lt;p:nvGrpSpPr&gt;</c> — non-visual group shape properties.</summary>
    public static readonly XName NonVisualGroupShapeProperties = Pml + "nvGrpSpPr";

    /// <summary><c>&lt;p:nvGraphicFramePr&gt;</c> — non-visual graphic frame properties.</summary>
    public static readonly XName NonVisualGraphicFrameProperties = Pml + "nvGraphicFramePr";

    /// <summary><c>&lt;p:cNvPr&gt;</c> — common non-visual properties (id, name, description).</summary>
    public static readonly XName CommonNonVisualProperties = Pml + "cNvPr";

    /// <summary><c>&lt;p:spPr&gt;</c> — shape properties (geometry, position, fill, line).</summary>
    public static readonly XName ShapeProperties = Pml + "spPr";

    /// <summary><c>&lt;p:txBody&gt;</c> — text body inside a shape.</summary>
    public static readonly XName TextBody = Pml + "txBody";

    /// <summary><c>&lt;p:bg&gt;</c> — slide background.</summary>
    public static readonly XName Background = Pml + "bg";

    /// <summary><c>&lt;p:bgPr&gt;</c> — slide background properties.</summary>
    public static readonly XName BackgroundProperties = Pml + "bgPr";

    /// <summary>A theme background reference: <c>p:bgRef</c>.</summary>
    public static readonly XName BackgroundReference = Pml + "bgRef";

    /// <summary><c>&lt;p:transition&gt;</c> — slide transition.</summary>
    public static readonly XName Transition = Pml + "transition";

    /// <summary><c>&lt;p:timing&gt;</c> — animation timing.</summary>
    public static readonly XName Timing = Pml + "timing";

    /// <summary><c>&lt;p:cTn&gt;</c> — animation timing container.</summary>
    public static readonly XName AnimationContainer = Pml + "cTn";

    /// <summary><c>&lt;p:clrMapOvr&gt;</c> — colour map override.</summary>
    public static readonly XName ColorMapOverride = Pml + "clrMapOvr";

    /// <summary><c>&lt;p:extLst&gt;</c> — extended content (future-proofing container).</summary>
    public static readonly XName Extended = Pml + "extLst";

    /// <summary><c>&lt;p:sldMaster&gt;</c> — root element of a slide master part.</summary>
    public static readonly XName SlideMaster = Pml + "sldMaster";

    /// <summary><c>&lt;p:sldLayout&gt;</c> — root element of a slide layout part.</summary>
    public static readonly XName SlideLayout = Pml + "sldLayout";

    /// <summary><c>&lt;p:notes&gt;</c> — root element of a notes slide part.</summary>
    public static readonly XName Notes = Pml + "notes";

    /// <summary><c>&lt;p:sldLayoutIdLst&gt;</c> — list of layout IDs on a master.</summary>
    public static readonly XName SlideLayoutIdList = Pml + "sldLayoutIdLst";

    /// <summary><c>&lt;p:sldLayoutId&gt;</c> — one layout entry on a master.</summary>
    public static readonly XName SlideLayoutId = Pml + "sldLayoutId";

    /// <summary><c>&lt;p:blipFill&gt;</c> — picture fill referencing an image relationship.</summary>
    public static readonly XName BlipFill = Pml + "blipFill";

    /// <summary><c>&lt;p:grpSpPr&gt;</c> — group shape properties.</summary>
    public static readonly XName GroupShapeProperties = Pml + "grpSpPr";

    /// <summary><c>&lt;p:nvPr&gt;</c> — application-specific non-visual properties.</summary>
    public static readonly XName ApplicationNonVisualProperties = Pml + "nvPr";

    /// <summary><c>&lt;p:ph&gt;</c> — placeholder reference inside <c>p:nvPr</c>.</summary>
    public static readonly XName Placeholder = Pml + "ph";

    // ── Common PresentationML attribute names ─────────────────────────────────

    /// <summary>Relationship reference attribute: <c>r:id</c></summary>
    public static readonly XName RelationshipId = Relationships + "id";

    /// <summary>Blip embed-reference attribute: <c>r:embed</c> (used by <c>&lt;a:blip&gt;</c>).</summary>
    public static readonly XName RelationshipEmbed = Relationships + "embed";

    /// <summary>The <c>section</c> XML name.</summary>
    public static readonly XName Section = PowerPoint2010 + "section";

    /// <summary>The <c>sectionLst</c> XML name.</summary>
    public static readonly XName SectionList = PowerPoint2010 + "sectionLst";

    /// <summary>The <c>sldId</c> XML name.</summary>
    public static readonly XName SectionSlideId = PowerPoint2010 + "sldId";

    /// <summary>The <c>sldIdLst</c> XML name.</summary>
    public static readonly XName SectionSlideIdList = PowerPoint2010 + "sldIdLst";

    /// <summary>The <c>AlternateContent</c> XML name.</summary>
    public static readonly XName AlternateContent = MarkupCompatibility + "AlternateContent";

    /// <summary>The <c>Choice</c> XML name.</summary>
    public static readonly XName AlternateContentChoice = MarkupCompatibility + "Choice";

    /// <summary>The <c>Fallback</c> XML name.</summary>
    public static readonly XName AlternateContentFallback = MarkupCompatibility + "Fallback";

    /// <summary>The <c>blinds</c> XML name.</summary>
    public static readonly XName BlindsTransition = Pml + "blinds";

    /// <summary>The <c>browse</c> XML name.</summary>
    public static readonly XName BrowseShow = Pml + "browse";

    /// <summary>The <c>bldLst</c> XML name.</summary>
    public static readonly XName BuildList = Pml + "bldLst";

    /// <summary>The <c>checker</c> XML name.</summary>
    public static readonly XName CheckerTransition = Pml + "checker";

    /// <summary>The <c>comb</c> XML name.</summary>
    public static readonly XName CombTransition = Pml + "comb";

    /// <summary>The <c>cm</c> XML name.</summary>
    public static readonly XName Comment = Pml + "cm";

    /// <summary>The <c>cmAuthor</c> XML name.</summary>
    public static readonly XName CommentAuthor = Pml + "cmAuthor";

    /// <summary>The <c>pos</c> XML name.</summary>
    public static readonly XName CommentPosition = Pml + "pos";

    /// <summary>The <c>text</c> XML name.</summary>
    public static readonly XName CommentText = Pml + "text";

    /// <summary>The <c>cBhvr</c> XML name.</summary>
    public static readonly XName CommonBehavior = Pml + "cBhvr";

    /// <summary>The <c>cond</c> XML name.</summary>
    public static readonly XName Condition = Pml + "cond";

    /// <summary>The <c>cover</c> XML name.</summary>
    public static readonly XName CoverTransition = Pml + "cover";

    /// <summary>The <c>ext</c> XML name.</summary>
    public static readonly XName Extension = Pml + "ext";

    /// <summary>The <c>fade</c> XML name.</summary>
    public static readonly XName FadeTransition = Pml + "fade";

    /// <summary>The <c>kiosk</c> XML name.</summary>
    public static readonly XName KioskShow = Pml + "kiosk";

    /// <summary>The <c>modifyVerifier</c> XML name.</summary>
    public static readonly XName ModifyVerifier = Pml + "modifyVerifier";

    /// <summary>The <c>nextCondLst</c> XML name.</summary>
    public static readonly XName NextConditions = Pml + "nextCondLst";

    /// <summary>The <c>cNvCxnSpPr</c> XML name.</summary>
    public static readonly XName NonVisualConnectorDrawingProperties = Pml + "cNvCxnSpPr";

    /// <summary>The <c>cNvGrpSpPr</c> XML name.</summary>
    public static readonly XName NonVisualGroupShapeDrawingProperties = Pml + "cNvGrpSpPr";

    /// <summary>The <c>cNvPicPr</c> XML name.</summary>
    public static readonly XName NonVisualPictureDrawingProperties = Pml + "cNvPicPr";

    /// <summary>The <c>cNvSpPr</c> XML name.</summary>
    public static readonly XName NonVisualShapeDrawingProperties = Pml + "cNvSpPr";

    /// <summary>The <c>par</c> XML name.</summary>
    public static readonly XName ParallelTimeNode = Pml + "par";

    /// <summary>The <c>penClr</c> XML name.</summary>
    public static readonly XName PenColor = Pml + "penClr";

    /// <summary>The <c>prevCondLst</c> XML name.</summary>
    public static readonly XName PreviousConditions = Pml + "prevCondLst";

    /// <summary>The <c>pull</c> XML name.</summary>
    public static readonly XName PullTransition = Pml + "pull";

    /// <summary>The <c>push</c> XML name.</summary>
    public static readonly XName PushTransition = Pml + "push";

    /// <summary>The <c>seq</c> XML name.</summary>
    public static readonly XName SequenceTimeNode = Pml + "seq";

    /// <summary>The <c>set</c> XML name.</summary>
    public static readonly XName SetBehavior = Pml + "set";

    /// <summary>The <c>style</c> XML name.</summary>
    public static readonly XName ShapeStyle = Pml + "style";

    /// <summary>The <c>spTgt</c> XML name.</summary>
    public static readonly XName ShapeTarget = Pml + "spTgt";

    /// <summary>The <c>showPr</c> XML name.</summary>
    public static readonly XName ShowProperties = Pml + "showPr";

    /// <summary>The <c>sldRg</c> XML name.</summary>
    public static readonly XName SlideRange = Pml + "sldRg";

    /// <summary>The <c>stCondLst</c> XML name.</summary>
    public static readonly XName StartConditions = Pml + "stCondLst";

    /// <summary>The <c>tgtEl</c> XML name.</summary>
    public static readonly XName TargetElement = Pml + "tgtEl";

    /// <summary>The <c>tnLst</c> XML name.</summary>
    public static readonly XName TimeNodeList = Pml + "tnLst";

    /// <summary>The <c>xfrm</c> XML name.</summary>
    public static readonly XName Transform = Pml + "xfrm";

    /// <summary>The <c>wipe</c> XML name.</summary>
    public static readonly XName WipeTransition = Pml + "wipe";

    /// <summary>The <c>zoom</c> XML name.</summary>
    public static readonly XName ZoomTransition = Pml + "zoom";

    /// <summary>The <c>spid</c> attribute.</summary>
    public const string AttributeShapeId = "spid";

    /// <summary>The <c>nodeType</c> attribute.</summary>
    public const string AttributeNodeType = "nodeType";

    /// <summary>The <c>grpId</c> attribute.</summary>
    public const string AttributeGroupId = "grpId";

    /// <summary>The <c>presetID</c> attribute.</summary>
    public const string AttributePresetId = "presetID";

    /// <summary>The <c>evt</c> attribute.</summary>
    public const string AttributeEvent = "evt";

    /// <summary>The <c>fill</c> attribute.</summary>
    public const string AttributeFill = "fill";
}
