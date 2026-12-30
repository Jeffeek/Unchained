namespace Unchained.Pptx.Tests;

/// <summary>Part paths, python-pptx deck names and namespaces the PPTX tests repeat.</summary>
internal static class PptxTestConstants
{
    internal const string PresentationPart = "ppt/presentation.xml";
    internal const string PresentationRelationshipsPart = "ppt/_rels/presentation.xml.rels";
    internal const string Slide1Part = "ppt/slides/slide1.xml";
    internal const string Slide1RelationshipsPart = "ppt/slides/_rels/slide1.xml.rels";
    internal const string Slide2Part = "ppt/slides/slide2.xml";
    internal const string SlideMaster1Part = "ppt/slideMasters/slideMaster1.xml";
    internal const string ContentTypesPart = "[Content_Types].xml";
    internal const string ShapesDeck = "shp-shapes.pptx";
    internal const string ChartsDeck = "cht-charts.pptx";
    internal const string SlidesDeck = "sld-slides.pptx";
    internal const string TableCellsDeck = "tbl-cell.pptx";
    internal const string PictureDeck = "shp-picture.pptx";
    internal const string NotesDeck = "prs-notes.pptx";
    internal const string SlideLayoutsDeck = "mst-slide-layouts.pptx";
    internal const string FillDeck = "dml-fill.pptx";
    internal const string PresentationMlNamespace = "http://schemas.openxmlformats.org/presentationml/2006/main";
    internal const string DrawingMlNamespace = "http://schemas.openxmlformats.org/drawingml/2006/main";
    internal const string RelationshipsNamespace = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    /// <summary>The output folder that holds the python-pptx decks.</summary>
    internal static string PythonPptxDirectory => Path.Combine(AppContext.BaseDirectory, "TestFiles", "python-pptx");
}
