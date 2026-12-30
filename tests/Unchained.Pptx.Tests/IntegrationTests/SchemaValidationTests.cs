using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Validation;
using Shouldly;
using System.Net.Mime;
using Unchained.Drawing;
using Unchained.Drawing.Encoders;
using Unchained.Ooxml;
using Unchained.Ooxml.Charts;
using Unchained.Ooxml.Drawing;
using Unchained.Ooxml.Opc;
using Unchained.Ooxml.Text;
using Unchained.Pptx.Engine;
using Unchained.Pptx.Models.Shapes;
using Unchained.Pptx.Shapes;
using Unchained.Pptx.Tests.Shared;
using Xunit;

namespace Unchained.Pptx.Tests.IntegrationTests;

/// <summary>
///     Validates saved decks against the Open XML schema with the official SDK validator.
///     PowerPoint refuses to open most decks that break it, or shows them without slides or pictures.
/// </summary>
public sealed class SchemaValidationTests : PptxTestBase
{
    public static TheoryData<string> Samples =>
        [.. Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "TestFiles", "python-pptx"), "*.pptx").Select(static f => Path.GetFileName(f)!)];

    private async Task<byte[]> SaveValidAsync(PresentationDocument doc)
    {
        using var ms = new MemoryStream();
        await Processor.SaveAsync(doc, ms, cancellationToken: TestContext.Current.CancellationToken);
        var bytes = ms.ToArray();

        using var package = DocumentFormat.OpenXml.Packaging.PresentationDocument.Open(new MemoryStream(bytes), false);
        var errors = new OpenXmlValidator(FileFormatVersions.Office2016).Validate(package, TestContext.Current.CancellationToken)
            .Select(static e => $"{e.Part?.Uri}{e.Path?.XPath}: {e.Description}")
            .ToList();
        errors.ShouldBeEmpty(string.Join("\n", errors));
        foreach (var part in OpcPackage.Open(bytes).Parts)
            part.Relationships.Select(static r => r.Id).ShouldBeUnique(part.Uri);

        return bytes;
    }

    [Fact]
    public async Task NewDeck_WithEveryKindOfContent_IsValid()
    {
        var doc = PptxFixtures.WithSlides(3);
        var image = doc.Media.AddImage(PngEncoder.Encode(new RasterBuffer(2, 2)), MediaTypeNames.Image.Png);
        var size = Emu.FromInches(1);
        var shapes = doc.Slides[0].Shapes;

        shapes.AddPicture(image, size, size, size, size);
        shapes.AddGroup().Children.AddPicture(image, size, size, size, size);
        var pictureFill = shapes.AddShape(AutoShapeType.Rectangle, size, size, size, size).Fill;
        pictureFill.Type = FillType.Picture;
        pictureFill.Picture = new PictureFill { Image = image };
        var gradient = shapes.AddShape(AutoShapeType.Rectangle, size, size, size, size).Fill.SetGradient();
        gradient.IsLinear = true;
        gradient.LinearAngleDegrees = 45;
        gradient.Stops.Add(new GradientStop(0, ColorSpec.FromRgb(1, 2, 3)));
        gradient.Stops.Add(new GradientStop(1, ColorSpec.FromRgb(4, 5, 6)));
        var patternFill = shapes.AddShape(AutoShapeType.Rectangle, size, size, size, size).Fill;
        patternFill.Type = FillType.Pattern;
        patternFill.Pattern = new PatternFill { ForegroundColor = ColorSpec.FromRgb(1, 2, 3), BackgroundColor = ColorSpec.FromRgb(4, 5, 6) };
        shapes.AddTable(size, size, [size, Emu.FromInches(2)], [size]);
        shapes.AddChart(ChartType.Pie, size, size, size, size);
        shapes.AddTextBox(size, size, size, size).TextFrame.Paragraphs.Add().Runs.Add("link").Format.Hyperlink = RunHyperlink.ToUrl("https://example.com");
        doc.Slides[0].Notes.NotesText = "note";
        doc.Slides[1].AddComment("hi", default, doc.CommentAuthors.Add("Ann"));

        var bytes = await SaveValidAsync(doc);

        await using var reloaded = await Processor.LoadAsync(bytes, cancellationToken: TestContext.Current.CancellationToken);
        var loaded = reloaded.Slides[0].Shapes;
        loaded.OfType<GroupShape>().Single().Children.OfType<PictureShape>().Single().Image.ShouldNotBeNull();
        loaded.Single(static s => s.Fill.Type == FillType.Picture).Fill.Picture!.Image.ShouldNotBeNull();
        loaded.Single(static s => s.Fill.Type == FillType.Gradient).Fill.Gradient!.LinearAngleDegrees.ShouldBe(45);
        var pattern = loaded.Single(static s => s.Fill.Type == FillType.Pattern).Fill.Pattern!;
        (pattern.ForegroundColor, pattern.BackgroundColor).ShouldBe((ColorSpec.FromRgb(1, 2, 3), ColorSpec.FromRgb(4, 5, 6)));
        loaded.OfType<TableShape>().Single().Grid.ColumnCount.ShouldBe(2);
        reloaded.Masters[0].Layouts[0].Name.ShouldBe("Blank");
    }

    [Fact]
    public async Task NewDeck_HasAnOpaqueTheme()
    {
        await using var reloaded = await PptxFixtures.RoundTripAsync(PptxFixtures.WithSlides(1));

        var colors = reloaded.Masters[0].Theme.Colors;
        (colors.Dark1, colors.Light1).ShouldBe((ColorSpec.FromRgb(0, 0, 0), ColorSpec.FromRgb(255, 255, 255)));
    }

    [Theory, MemberData(nameof(Samples))]
    public async Task LoadedDeck_WithAddedSlides_IsValid(string file)
    {
        var bytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "TestFiles", "python-pptx", file), TestContext.Current.CancellationToken);
        await using var doc = await Processor.LoadAsync(bytes, cancellationToken: TestContext.Current.CancellationToken);
        if (doc.Masters.Count > 0 && doc.Masters[0].Layouts.Count > 0)
            _ = doc.Slides.AddBlank(doc.Masters[0].Layouts[0]);
        if (doc.Slides.Count > 1)
            _ = doc.Slides.AddClone(doc.Slides[0]);

        _ = await SaveValidAsync(doc);
    }
}
