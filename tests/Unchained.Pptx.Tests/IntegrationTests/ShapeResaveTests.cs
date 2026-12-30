using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Validation;
using Shouldly;
using System.Net.Mime;
using Unchained.Drawing;
using Unchained.Drawing.Encoders;
using Unchained.Ooxml;
using Unchained.Ooxml.Drawing;
using Unchained.Ooxml.Opc;
using Unchained.Pptx.Engine;
using Unchained.Pptx.Models.Shapes;
using Unchained.Pptx.Shapes;
using Unchained.Pptx.Tests.Shared;
using Xunit;

namespace Unchained.Pptx.Tests.IntegrationTests;

/// <summary>Load and re-save of shapes, pictures and groups keeps what the model does not carry.</summary>
public sealed class ShapeResaveTests : PptxTestBase
{
    private static readonly XNamespace A = PptxTestConstants.DrawingMlNamespace;
    private static readonly XNamespace P = PptxTestConstants.PresentationMlNamespace;
    private static readonly XNamespace R = PptxTestConstants.RelationshipsNamespace;

    private const string Style =
        "<p:style><a:lnRef idx=\"1\"><a:schemeClr val=\"accent1\"/></a:lnRef><a:fillRef idx=\"3\"><a:schemeClr val=\"accent1\"/></a:fillRef>" +
        "<a:effectRef idx=\"2\"><a:schemeClr val=\"accent1\"/></a:effectRef><a:fontRef idx=\"minor\"><a:schemeClr val=\"lt1\"/></a:fontRef></p:style>";

    private const string Xfrm = "<a:xfrm><a:off x=\"100\" y=\"200\"/><a:ext cx=\"3000\" cy=\"4000\"/></a:xfrm>";

    private const string Rect = "<a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom>";

    private static string Shape(int id, string spPr, string extra = "", string cNvPr = "", string cNvSpPr = "<p:cNvSpPr/>") =>
        $"<p:sp><p:nvSpPr><p:cNvPr id=\"{id}\" name=\"s{id}\">{cNvPr}</p:cNvPr>{cNvSpPr}<p:nvPr/></p:nvSpPr><p:spPr>{spPr}</p:spPr>{extra}" +
        "<p:txBody><a:bodyPr/><a:lstStyle/><a:p/></p:txBody></p:sp>";

    // {img} is the relationship id of an image the slide really has.
    private const string Picture =
        "<p:pic><p:nvPicPr><p:cNvPr id=\"2\" name=\"pic\"/><p:cNvPicPr><a:picLocks noChangeAspect=\"1\" noCrop=\"1\"/></p:cNvPicPr><p:nvPr/></p:nvPicPr>" +
        "<p:blipFill rotWithShape=\"1\"><a:blip r:embed=\"{img}\"><a:alphaModFix amt=\"50000\"/><a:extLst>" +
        "<a:ext uri=\"{96DAC541-7B7A-43D3-8B79-37D633B846F1}\"><asvg:svgBlip xmlns:asvg=\"http://schemas.microsoft.com/office/drawing/2016/SVG/main\" r:embed=\"rId77\"/></a:ext>" +
        "</a:extLst></a:blip><a:srcRect l=\"15000\" t=\"2000\"/><a:tile tx=\"0\" ty=\"0\" sx=\"100000\" sy=\"100000\" flip=\"none\" algn=\"tl\"/></p:blipFill>" +
        "<p:spPr>" + Xfrm + "<a:prstGeom prst=\"ellipse\"><a:avLst/></a:prstGeom><a:ln w=\"25400\"><a:solidFill><a:srgbClr val=\"FF0000\"/></a:solidFill></a:ln>" +
        "<a:effectLst><a:softEdge rad=\"1000\"/></a:effectLst></p:spPr></p:pic>";

    private static byte[] Png(int size) => PngEncoder.Encode(new RasterBuffer(size, size));

    // A one-slide deck whose shape tree holds exactly the given XML.
    private async Task<PresentationDocument> LoadAsync(string shapes)
    {
        var doc = PptxFixtures.WithSlides(1);
        var image = doc.Media.AddImage(Png(2), MediaTypeNames.Image.Png);
        doc.Slides[0].Shapes.AddPicture(image, new Emu(0), new Emu(0), new Emu(1), new Emu(1));
        var package = OpcPackage.Open(await SaveAsync(doc));
        var part = package.TryGetPart("/ppt/slides/slide1.xml")!;
        var xml = XDocument.Parse(System.Text.Encoding.UTF8.GetString(part.Data).TrimStart('\uFEFF'));
        var rId = (string)xml.Descendants(A + "blip").Single().Attribute(R + "embed")!;
        var tree = xml.Descendants(P + "spTree").Single();
        tree.Elements().Skip(2).Remove();
        var fragment = XElement.Parse($"<x xmlns:a=\"{A}\" xmlns:p=\"{P}\" xmlns:r=\"{R}\">{shapes.Replace("{img}", rId)}</x>");
        tree.Add(fragment.Elements());
        var relationships = part.Relationships.ToList();
        _ = package.AddOrReplacePart(part.Uri, part.ContentType, System.Text.Encoding.UTF8.GetBytes(xml.ToString(SaveOptions.DisableFormatting)));
        foreach (var relationship in relationships)
            package.AddRelationship(part.Uri, relationship.Id, relationship.RelationshipType, relationship.TargetUri, relationship.IsExternal);

        return await Processor.LoadAsync(package.Save(), cancellationToken: TestContext.Current.CancellationToken);
    }

    private async Task<PresentationDocument> LoadSampleAsync(string name) =>
        await Processor.LoadAsync(
            await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "TestFiles", "python-pptx", name), TestContext.Current.CancellationToken),
            cancellationToken: TestContext.Current.CancellationToken
        );

    private async Task<byte[]> SaveAsync(PresentationDocument doc)
    {
        using var ms = new MemoryStream();
        await Processor.SaveAsync(doc, ms, cancellationToken: TestContext.Current.CancellationToken);
        return ms.ToArray();
    }

    private static XElement SlideXml(byte[] pptx, int number = 1)
    {
        var part = OpcPackage.Open(pptx).TryGetPart($"/ppt/slides/slide{number}.xml")!;
        return XDocument.Parse(System.Text.Encoding.UTF8.GetString(part.Data).TrimStart('\uFEFF')).Root!;
    }

    private static List<XElement> Shapes(XElement slide) =>
        slide.Descendants(P + "spTree").Single().Elements().Skip(2).ToList();

    private static XElement SpPr(XElement shape) => shape.Element(P + "spPr")!;

    // Saves twice (both must agree), validates against the schema and returns the slide XML.
    private async Task<XElement> ResaveAsync(PresentationDocument doc, int number = 1)
    {
        var bytes = await SaveAsync(doc);
        var slide = SlideXml(bytes, number);
        SlideXml(await SaveAsync(doc), number).ToString().ShouldBe(slide.ToString());

        using var package = DocumentFormat.OpenXml.Packaging.PresentationDocument.Open(new MemoryStream(bytes), false);
        var errors = new OpenXmlValidator(FileFormatVersions.Office2019).Validate(package, TestContext.Current.CancellationToken)
            .Select(static e => $"{e.Part?.Uri}{e.Path?.XPath}: {e.Description}")
            .ToList();
        errors.ShouldBeEmpty(string.Join("\n", errors));
        return slide;
    }

    // The bytes behind the r:embed of the only blip on the saved slide.
    private static byte[] EmbeddedBytes(byte[] pptx, XElement slide, int number)
    {
        var package = OpcPackage.Open(pptx);
        var part = package.TryGetPart($"/ppt/slides/slide{number}.xml")!;
        var id = (string)slide.Descendants(A + "blip").Single().Attribute(R + "embed")!;
        return package.TryGetPart(part.ResolveUri(part.FindRelationshipById(id)!.TargetUri))!.Data;
    }

    [Theory]
    [InlineData("shp-groupshape.pptx")]
    [InlineData(PptxTestConstants.ShapesDeck)]
    public async Task Sample_StyledShapes_KeepStyleAndGainNoFillOrLine(string sample)
    {
        var doc = await LoadSampleAsync(sample);

        var styled = new List<XElement>();
        for (var number = 1; number <= doc.Slides.Count; number++)
            styled.AddRange((await ResaveAsync(doc, number)).Descendants(P + "sp").Where(static s => s.Element(P + "style") != null));

        styled.ShouldNotBeEmpty();
        foreach (var shape in styled)
            SpPr(shape).Elements().Select(static e => e.Name.LocalName).ShouldBe(["xfrm", "prstGeom"]);
    }

    [Fact]
    public async Task StyledShape_EditsOfFillAndLine_Win()
    {
        var doc = await LoadAsync(Shape(2, Xfrm + Rect, Style) + Shape(3, Xfrm + Rect, Style) + Shape(4, Xfrm + Rect + "<a:noFill/>", Style));
        doc.Slides[0].Shapes[0].Fill.SetNone();
        doc.Slides[0].Shapes[0].Line.SetNone();
        doc.Slides[0].Shapes[1].Line.WidthPoints = 3;

        var shapes = Shapes(await ResaveAsync(doc));

        SpPr(shapes[0]).Element(A + "noFill").ShouldNotBeNull();
        SpPr(shapes[0]).Element(A + "ln")!.Element(A + "noFill").ShouldNotBeNull();
        var line = SpPr(shapes[1]).Element(A + "ln")!;
        ((int)line.Attribute("w")!).ShouldBe(38100);
        line.Elements().ShouldBeEmpty(); // the colour still comes from the style
        SpPr(shapes[1]).Element(A + "noFill").ShouldBeNull();
        SpPr(shapes[2]).Element(A + "noFill").ShouldNotBeNull();
        shapes.ShouldAllBe(s => s.Element(P + "style") != null);
    }

    [Fact]
    public async Task Line_EditOfOnePart_KeepsTheRest()
    {
        const string ln = "<a:ln w=\"12700\" cap=\"rnd\" cmpd=\"dbl\"><a:solidFill><a:schemeClr val=\"accent2\"><a:shade val=\"50000\"/></a:schemeClr></a:solidFill>" +
                          "<a:prstDash val=\"dash\"/><a:miter lim=\"800000\"/><a:tailEnd type=\"arrow\"/></a:ln>";
        var doc = await LoadAsync(Shape(2, Xfrm + Rect + ln));

        XNode.DeepEquals(SpPr(Shapes(await ResaveAsync(doc))[0]).Element(A + "ln"), XElement.Parse($"<x xmlns:a=\"{A}\">{ln}</x>").Elements().Single())
            .ShouldBeTrue();

        doc.Slides[0].Shapes[0].Line.WidthPoints = 2;
        var edited = SpPr(Shapes(await ResaveAsync(doc))[0]).Element(A + "ln")!;

        ((int)edited.Attribute("w")!).ShouldBe(25400);
        ((string)edited.Attribute("cmpd")!).ShouldBe("dbl");
        edited.Descendants(A + "shade").ShouldHaveSingleItem();
        edited.Elements().Select(static e => e.Name.LocalName).ShouldBe(["solidFill", "prstDash", "miter", "tailEnd"]);
    }

    [Fact]
    public async Task Geometry_IsKept_UntilShapeTypeChanges()
    {
        const string adjusted = "<a:prstGeom prst=\"roundRect\"><a:avLst><a:gd name=\"adj\" fmla=\"val 40000\"/></a:avLst></a:prstGeom>";
        const string custom = "<a:custGeom><a:avLst/><a:pathLst><a:path w=\"10\" h=\"10\"><a:moveTo><a:pt x=\"0\" y=\"0\"/></a:moveTo>" +
                              "<a:lnTo><a:pt x=\"10\" y=\"10\"/></a:lnTo></a:path></a:pathLst></a:custGeom>";
        const string unknown = "<a:prstGeom prst=\"chevron\"><a:avLst/></a:prstGeom>";
        var doc = await LoadAsync(Shape(2, Xfrm + adjusted) + Shape(3, Xfrm + custom) + Shape(4, Xfrm + unknown));

        var shapes = Shapes(await ResaveAsync(doc));

        SpPr(shapes[0]).Descendants(A + "gd").ShouldHaveSingleItem();
        SpPr(shapes[1]).Element(A + "custGeom").ShouldNotBeNull();
        ((string)SpPr(shapes[2]).Element(A + "prstGeom")!.Attribute("prst")!).ShouldBe("chevron");

        foreach (var shape in doc.Slides[0].Shapes.Cast<AutoShape>())
            shape.ShapeType = AutoShapeType.Ellipse;
        foreach (var shape in Shapes(await ResaveAsync(doc)))
            ((string)SpPr(shape).Element(A + "prstGeom")!.Attribute("prst")!).ShouldBe("ellipse");
    }

    [Fact]
    public async Task Placeholder_WithoutTransform_StaysWithoutOne_UntilMoved()
    {
        var doc = await LoadSampleAsync(PptxTestConstants.ShapesDeck);
        var title = doc.Slides[0].Shapes.First(static s => s.IsPlaceholder);
        title.Width.Value.ShouldBeGreaterThan(0); // inherited from the layout

        SpPr(Shapes(await ResaveAsync(doc))[0]).Elements().ShouldBeEmpty();

        var clone = doc.Slides.AddClone(doc.Slides[0]).Shapes[0];
        (clone.X, clone.Y, clone.Width, clone.Height).ShouldBe((title.X, title.Y, title.Width, title.Height));

        title.X = new Emu(12345);
        var moved = SpPr(Shapes(await ResaveAsync(doc))[0]).Element(A + "xfrm")!;
        ((long)moved.Element(A + "off")!.Attribute("x")!).ShouldBe(12345);
        ((long)moved.Element(A + "ext")!.Attribute("cx")!).ShouldBe(title.Width.Value);
    }

    [Fact]
    public async Task Picture_KeepsFormatting_AndDropsUnwritableSvg()
    {
        var doc = await LoadAsync(Picture);

        var slide = await ResaveAsync(doc);
        var pic = Shapes(slide)[0];

        AssertPictureFormatting(pic);
        EmbeddedBytes(await SaveAsync(doc), slide, 1).ShouldBe(Png(2));
        pic.Descendants(P + "cNvPicPr").Single().Element(A + "picLocks")!.Attribute("noCrop").ShouldNotBeNull();
    }

    [Fact]
    public async Task Picture_ReplacedImage_IsWritten_AndFramingKept()
    {
        var doc = await LoadAsync(Picture);
        var replacement = Png(5);
        ((PictureShape)doc.Slides[0].Shapes[0]).Image = doc.Media.AddImage(replacement, MediaTypeNames.Image.Png);

        var slide = await ResaveAsync(doc);

        AssertPictureFormatting(Shapes(slide)[0]);
        EmbeddedBytes(await SaveAsync(doc), slide, 1).ShouldBe(replacement);
    }

    [Fact]
    public async Task Picture_ClonedIntoAnotherDeck_KeepsFormattingAndImage()
    {
        var source = await LoadAsync(Picture);
        var target = PptxFixtures.WithSlides(1);
        _ = target.Slides.AddClone(source.Slides[0]);

        var slide = await ResaveAsync(target, 2);

        AssertPictureFormatting(Shapes(slide)[0]);
        EmbeddedBytes(await SaveAsync(target), slide, 2).ShouldBe(Png(2));
    }

    private static void AssertPictureFormatting(XElement pic)
    {
        var fill = pic.Element(P + "blipFill")!;
        fill.Elements().Select(static e => e.Name.LocalName).ShouldBe(["blip", "srcRect", "tile"]);
        ((string)fill.Element(A + "srcRect")!.Attribute("l")!).ShouldBe("15000");
        fill.Element(A + "blip")!.Element(A + "alphaModFix").ShouldNotBeNull();
        fill.Descendants().ShouldNotContain(static e => e.Name.LocalName == "svgBlip");
        SpPr(pic).Elements().Select(static e => e.Name.LocalName).ShouldBe(["xfrm", "prstGeom", "ln", "effectLst"]);
        ((string)SpPr(pic).Element(A + "prstGeom")!.Attribute("prst")!).ShouldBe("ellipse");
    }

    [Fact]
    public async Task PictureFill_SurvivesResaveAndClone()
    {
        const string fill = "<a:blipFill><a:blip r:embed=\"{img}\"/><a:srcRect r=\"9000\"/><a:stretch><a:fillRect/></a:stretch></a:blipFill>";
        var doc = await LoadAsync(Shape(2, Xfrm + Rect + fill));
        _ = doc.Slides.AddClone(doc.Slides[0]);

        foreach (var number in new[] { 1, 2 })
        {
            var slide = await ResaveAsync(doc, number);
            ((string)slide.Descendants(A + "srcRect").Single().Attribute("r")!).ShouldBe("9000");
            EmbeddedBytes(await SaveAsync(doc), slide, number).ShouldBe(Png(2));
        }
    }

    [Fact]
    public async Task Group_KeepsChildSpaceAndFill_WhenMoved()
    {
        const string group =
            "<p:grpSp><p:nvGrpSpPr><p:cNvPr id=\"2\" name=\"g\"/><p:cNvGrpSpPr><a:grpSpLocks noChangeAspect=\"1\"/></p:cNvGrpSpPr><p:nvPr/></p:nvGrpSpPr>" +
            "<p:grpSpPr><a:xfrm><a:off x=\"100\" y=\"200\"/><a:ext cx=\"3000\" cy=\"4000\"/><a:chOff x=\"10\" y=\"20\"/><a:chExt cx=\"30\" cy=\"40\"/></a:xfrm>" +
            "<a:solidFill><a:srgbClr val=\"00FF00\"/></a:solidFill></p:grpSpPr>";
        var doc = await LoadAsync(group + Shape(3, "<a:xfrm><a:off x=\"10\" y=\"20\"/><a:ext cx=\"30\" cy=\"40\"/></a:xfrm>" + Rect + "<a:grpFill/>") + "</p:grpSp>");
        var shape = (GroupShape)doc.Slides[0].Shapes[0];
        shape.X = new Emu(500);
        _ = doc.Slides.AddClone(doc.Slides[0]);

        foreach (var number in new[] { 1, 2 })
        {
            var saved = Shapes(await ResaveAsync(doc, number))[0];
            var properties = saved.Element(P + "grpSpPr")!;
            var xfrm = properties.Element(A + "xfrm")!;
            ((long)xfrm.Element(A + "off")!.Attribute("x")!).ShouldBe(500);
            ((long)xfrm.Element(A + "chOff")!.Attribute("x")!).ShouldBe(10);
            ((long)xfrm.Element(A + "chExt")!.Attribute("cy")!).ShouldBe(40);
            properties.Element(A + "solidFill").ShouldNotBeNull();
            saved.Descendants(A + "grpSpLocks").ShouldHaveSingleItem();
            saved.Element(P + "sp")!.Element(P + "spPr")!.Element(A + "grpFill").ShouldNotBeNull();
        }

        shape.Children[0].Fill.SetNone();
        var child = Shapes(await ResaveAsync(doc))[0].Element(P + "sp")!;
        SpPr(child).Element(A + "noFill").ShouldNotBeNull();
    }

    [Fact]
    public async Task NonVisualPropertiesAnd3D_AreKept_AndRemovedEffectsStayRemoved()
    {
        const string click = "<a:hlinkClick r:id=\"\" action=\"ppaction://hlinkshowjump?jump=nextslide\"/><a:hlinkHover r:id=\"\" action=\"ppaction://noaction\"/>";
        const string spPr = Xfrm + Rect + "<a:effectLst><a:softEdge rad=\"1000\"/></a:effectLst>" +
                            "<a:scene3d><a:camera prst=\"orthographicFront\"/><a:lightRig rig=\"threePt\" dir=\"t\"/></a:scene3d>";
        var doc = await LoadAsync(Shape(2, spPr, Style, click, "<p:cNvSpPr><a:spLocks noGrp=\"1\"/></p:cNvSpPr>"));
        var shape = doc.Slides[0].Shapes[0];
        shape.Name = "renamed";
        shape.Effects.SoftEdge = null;

        var saved = Shapes(await ResaveAsync(doc))[0];

        var cNvPr = saved.Descendants(P + "cNvPr").Single();
        ((string)cNvPr.Attribute("name")!).ShouldBe("renamed");
        ((string)cNvPr.Element(A + "hlinkClick")!.Attribute("action")!).ShouldEndWith("nextslide");
        cNvPr.Element(A + "hlinkHover").ShouldNotBeNull();
        saved.Descendants(A + "spLocks").ShouldHaveSingleItem();
        SpPr(saved).Element(A + "scene3d").ShouldNotBeNull();
        SpPr(saved).Element(A + "effectLst")!.Elements().ShouldBeEmpty();

        shape.ClickAction = HyperlinkAction.ToUrl("https://example.com/");
        var link = Shapes(await ResaveAsync(doc))[0].Descendants(A + "hlinkClick").Single();
        link.Attribute("action").ShouldBeNull();
        ((string)link.Attribute(R + "id")!).ShouldNotBeEmpty();

        _ = doc.Slides.AddClone(doc.Slides[0]);
        var cloned = (string)(await ResaveAsync(doc, 2)).Descendants(A + "hlinkClick").Single().Attribute(R + "id")!;
        var part = OpcPackage.Open(await SaveAsync(doc)).TryGetPart("/ppt/slides/slide2.xml")!;
        part.FindRelationshipById(cloned)!.TargetUri.ShouldBe("https://example.com/");
    }
}
