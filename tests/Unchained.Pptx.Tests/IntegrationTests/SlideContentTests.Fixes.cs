using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using Shouldly;
using System.Net.Mime;
using Unchained.Ooxml;
using Unchained.Ooxml.Text;
using Unchained.Pptx.Animations;
using Unchained.Pptx.Core;
using Unchained.Pptx.Models;
using Unchained.Pptx.Shapes;
using Unchained.Pptx.Slides;
using Xunit;
using PresentationDocument = Unchained.Pptx.Engine.PresentationDocument;
using SaveOptions = Unchained.Pptx.Models.SaveOptions;
using Sdk = DocumentFormat.OpenXml.Packaging.PresentationDocument;

namespace Unchained.Pptx.Tests.IntegrationTests;

public sealed partial class SlideContentTests
{
    // What PowerPoint 2016 wrote for the write-protection password "secret".
    private const string PowerPointVerifier =
        """<p:modifyVerifier cryptProviderType="rsaAES" cryptAlgorithmClass="hash" cryptAlgorithmType="typeAny" cryptAlgorithmSid="14" spinCount="100000" saltData="G7QwFpM+fEYv/UZN2zanPQ==" hashData="1LY/1MCW//CCs1rOIjndEaFmPj3LCQ5w+0fsmeB1dT74rLHgffRBOAzrCvc464u1hYOkJIqXO7eHNAu+4VTP8w=="/>""";

    private static XElement Presentation(byte[] deck)
    {
        using var package = Sdk.Open(new MemoryStream(deck), false);
        return Xml(package.PresentationPart!);
    }

    private async Task<byte[]> SaveWithPasswordAsync(PresentationDocument doc, bool openXmlEngine)
    {
        using var ms = new MemoryStream();
        await Processor.SaveAsync(doc, ms, new SaveOptions { UseOpenXmlEngine = openXmlEngine, Password = "secret" }, TestContext.Current.CancellationToken);
        return ms.ToArray();
    }

    // ── Password ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Password_OnALargeDeck_GivesAFileThatOpensWithIt(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await SampleAsync(), openXmlEngine);
        var picture = new byte[200_000];
        new Random(1).NextBytes(picture);
        _ = doc.Slides[0].Shapes.AddPicture(doc.Media.AddImage(picture, MediaTypeNames.Image.Png), Inch, Inch, Inch, Inch);

        var bytes = await SaveWithPasswordAsync(doc, openXmlEngine);

        await using var again = await Processor.LoadAsync(bytes, new OpenOptions { Password = "secret" }, TestContext.Current.CancellationToken);
        again.Slides.Count.ShouldBe(doc.Slides.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EncryptedFile_LoadsWithThePassword(bool openXmlEngine)
    {
        await using var source = await LoadAsync(await SampleAsync());
        var bytes = await SaveWithPasswordAsync(source, false);
        var ct = TestContext.Current.CancellationToken;

        _ = await Should.ThrowAsync<PptxEncryptedException>(() => Processor.LoadAsync(bytes, new OpenOptions { UseOpenXmlEngine = openXmlEngine }, ct));
        _ = await Should.ThrowAsync<PptxEncryptedException>(() => Processor.LoadAsync(bytes, new OpenOptions { UseOpenXmlEngine = openXmlEngine, Password = "wrong" }, ct));
        await using var doc = await Processor.LoadAsync(bytes, new OpenOptions { UseOpenXmlEngine = openXmlEngine, Password = "secret" }, ct);

        doc.Slides.Count.ShouldBe(source.Slides.Count);
        doc.Protection.IsEncrypted.ShouldBeTrue();
        _ = await SaveAsync(doc, openXmlEngine);
    }

    // ── Write protection ──────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriteProtectionOfPowerPoint_IsReadKeptAndRemoved(bool openXmlEngine)
    {
        var deck = Edit(
            await SampleAsync(),
            (PptxTestConstants.PresentationPart, static root => root.Add(XElement.Parse(PowerPointVerifier.Replace("<p:modifyVerifier", $"<p:modifyVerifier xmlns:p=\"{P}\""))))
        );
        await using var doc = await LoadAsync(deck, openXmlEngine);
        doc.Protection.IsWriteProtected.ShouldBeTrue();
        doc.Protection.CheckWriteProtection("secret").ShouldBeTrue();
        doc.Protection.CheckWriteProtection("wrong").ShouldBeFalse();

        var saved = Presentation(await SaveAsync(doc, openXmlEngine)).Element(P + "modifyVerifier")!;
        saved.Attributes().Where(static a => !a.IsNamespaceDeclaration).Select(static a => $"{a.Name.LocalName}={a.Value}")
            .ShouldBe(Presentation(deck).Element(P + "modifyVerifier")!.Attributes().Where(static a => !a.IsNamespaceDeclaration).Select(static a => $"{a.Name.LocalName}={a.Value}"));

        doc.Protection.RemoveWriteProtection();
        Presentation(await SaveAsync(doc, openXmlEngine)).Element(P + "modifyVerifier").ShouldBeNull();
    }

    // PowerPoint hashes the salt and password, then each result followed by the iteration number.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewWriteProtection_IsWrittenAsPowerPointExpectsIt(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await SampleAsync(), openXmlEngine);
        doc.Protection.SetWriteProtection("secret");

        var verifier = Presentation(await SaveAsync(doc, openXmlEngine)).Element(P + "modifyVerifier")!;

        var hash = SHA512.HashData([.. Convert.FromBase64String((string)verifier.Attribute("saltData")!), .. Encoding.Unicode.GetBytes("secret")]);
        var buffer = new byte[hash.Length + 4];
        for (var i = 0; i < (int)verifier.Attribute("spinCount")!; i++)
        {
            hash.CopyTo(buffer, 0);
            BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(hash.Length), i);
            hash = SHA512.HashData(buffer);
        }

        ((string?)verifier.Attribute("hashData")).ShouldBe(Convert.ToBase64String(hash));
    }

    // ── Properties ────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompanyAndManager_AreReadBack(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await SampleAsync(), openXmlEngine);
        doc.Properties.Company = "Company";
        doc.Properties.Manager = "Manager";

        await using var again = await LoadAsync(await SaveAsync(doc, openXmlEngine), openXmlEngine);
        again.Properties.Company.ShouldBe("Company");
        again.Properties.Manager.ShouldBe("Manager");

        again.Properties.Company = null;
        await using var last = await LoadAsync(await SaveAsync(again, openXmlEngine));
        last.Properties.Company.ShouldBeNull();
        last.Properties.Manager.ShouldBe("Manager");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadOnlyRevisionAndCustomProperties_AreSaved(bool openXmlEngine)
    {
        var date = new DateTimeOffset(2026, 5, 4, 3, 2, 1, TimeSpan.Zero);
        await using var doc = await LoadAsync(await SampleAsync(), openXmlEngine);
        doc.Protection.ReadOnlyRecommended = true;
        doc.Properties.RevisionNumber = 7;
        doc.Properties.CustomProperties["Text"] = "a<b";
        doc.Properties.CustomProperties["Int"] = 42;
        doc.Properties.CustomProperties["Double"] = 1.5;
        doc.Properties.CustomProperties["Bool"] = true;
        doc.Properties.CustomProperties["Date"] = date;

        _ = await SaveAsync(doc, openXmlEngine);
        await using var again = await LoadAsync(await SaveAsync(doc, openXmlEngine), openXmlEngine);
        again.Protection.ReadOnlyRecommended.ShouldBeTrue();
        again.Properties.RevisionNumber.ShouldBe(7);
        again.Properties.CustomProperties.OrderBy(static p => p.Key).Select(static p => p.Value)
            .ShouldBe([true, date, 1.5, 42, "a<b"]);

        again.Protection.ReadOnlyRecommended = false;
        again.Properties.RevisionNumber = 8;
        again.Properties.CustomProperties.Remove("Bool");
        again.Properties.CustomProperties["Int"] = 43;
        await using var last = await LoadAsync(await SaveAsync(again, openXmlEngine));
        last.Protection.ReadOnlyRecommended.ShouldBeFalse();
        last.Properties.RevisionNumber.ShouldBe(8);
        last.Properties.CustomProperties.Keys.Order().ShouldBe(["Date", "Double", "Int", "Text"]);
        last.Properties.CustomProperties["Int"].ShouldBe(43);
    }

    // A property of a type the model has no value for, and the other presentation properties, stay as they were.
    [Fact]
    public async Task SdkSave_KeepsUneditedCustomAndPresentationProperties()
    {
        await using var source = await LoadAsync(await SampleAsync());
        source.Properties.CustomProperties["Mine"] = "1";
        source.SlideShow.Loop = true;
        const string vt = "http://schemas.openxmlformats.org/officeDocument/2006/docPropsVTypes";
        var deck = Edit(
            await SaveAsync(source),
            ("docProps/custom.xml", static root => root.Add(
                XElement.Parse($"""<property xmlns="{root.Name.NamespaceName}" fmtid="{Guid.Empty:B}" pid="9" name="Vector"><vt:vector xmlns:vt="{vt}" size="1" baseType="lpstr"><vt:lpstr>x</vt:lpstr></vt:vector></property>""")
            )),
            ("ppt/presProps.xml", static root => root.Element(P + "extLst")!.Add(
                XElement.Parse($"""<p:ext xmlns:p="{P}" uri="other"><x/></p:ext>""")
            ))
        );
        await using var doc = await LoadAsync(deck, true);
        doc.Protection.ReadOnlyRecommended = true;
        doc.Properties.CustomProperties["Added"] = "2";

        using var package = Sdk.Open(new MemoryStream(await SaveAsync(doc, true)), false);

        Xml(package.CustomFilePropertiesPart!).Elements().Select(static e => (string?)e.Attribute("name")).ShouldBe(["Mine", "Vector", "Added"]);
        Xml(package.CustomFilePropertiesPart!).Descendants().Count(static e => e.Name.LocalName == "vector").ShouldBe(1);
        var properties = Xml(package.PresentationPart!.PresentationPropertiesPart!);
        properties.Descendants(P + "ext").Select(static e => (string)e.Attribute("uri")!).ShouldContain("other");
        properties.Element(P + "showPr")!.Attribute("loop").ShouldNotBeNull();
    }

    // ── 1. Hover links, custom shows and the notes master ─────────────────────

    private static string? HoverTarget(byte[] deck, string name, int slide)
    {
        using var package = Sdk.Open(new MemoryStream(deck), false);
        var (part, xml) = Slide(package, slide);
        var link = xml.Descendants(P + "cNvPr").Single(e => (string?)e.Attribute("name") == name).Element(A + "hlinkHover");
        var id = (string?)link?.Attribute(R + "id");
        return id is null
            ? null
            : part.HyperlinkRelationships.FirstOrDefault(r => r.Id == id)?.Uri.OriginalString ?? SlideName((SlidePart)part.GetPartById(id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HoverLinksOfShapes_AreKept(bool openXmlEngine)
    {
        var deck = Edit(
            await NestedDeckAsync(),
            (PptxTestConstants.Slide1Part, static root => root.Descendants(P + "cNvPr").Single(static e => (string?)e.Attribute("name") == "DeepBox")
                .Add(new XElement(A + "hlinkHover", new XAttribute(R + "id", "rId7"))))
        );
        await using var doc = await LoadAsync(deck, openXmlEngine);
        _ = doc.Slides.InsertBlank(1, doc.Slides[0].Layout);
        _ = doc.Slides.AddClone(doc.Slides[0]);

        _ = await SaveAsync(doc, openXmlEngine);
        var bytes = await SaveAsync(doc, openXmlEngine);
        foreach (var slide in (int[])[0, doc.Slides.Count - 1])
        {
            HoverTarget(bytes, "ShapeHover", slide).ShouldBe("S3");
            HoverTarget(bytes, "DeepBox", slide).ShouldBe("https://example.com/loaded");
        }

        doc.Slides.RemoveAt(3);
        _ = doc.Slides.AddBlank(doc.Slides[0].Layout);
        bytes = await SaveAsync(doc, openXmlEngine);
        HoverTarget(bytes, "ShapeHover", 0).ShouldBeNull();
        HoverTarget(bytes, "DeepBox", 0).ShouldBe("https://example.com/loaded");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HoverLinksOfShapes_FromAnotherDeck_AreTreatedAsClickLinks(bool openXmlEngine)
    {
        var deck = Edit(
            await NestedDeckAsync(),
            (PptxTestConstants.Slide1Part, static root => root.Descendants(P + "cNvPr").Single(static e => (string?)e.Attribute("name") == "DeepBox")
                .Add(new XElement(A + "hlinkHover", new XAttribute(R + "id", "rId7"))))
        );
        await using var source = await LoadAsync(deck);
        await using var target = await LoadAsync(await NamedAsync(await SampleAsync(PptxTestConstants.ShapesDeck)), openXmlEngine);
        var count = target.Slides.Count;

        _ = target.Slides.AddClone(source.Slides[0]);
        var bytes = await SaveAsync(target, openXmlEngine);
        HoverTarget(bytes, "ShapeHover", count).ShouldBeNull();
        HoverTarget(bytes, "DeepBox", count).ShouldBe("https://example.com/loaded");

        _ = target.MergeSlidesFrom(source);
        bytes = await SaveAsync(target, openXmlEngine);
        HoverTarget(bytes, "ShapeHover", count + 1).ShouldBe("S3");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CustomShows_AreKept(bool openXmlEngine)
    {
        await using var source = await LoadAsync(await NamedAsync(await SampleAsync()));
        source.SlideShow.Loop = true;
        var deck = Edit(
            await SaveAsync(source),
            (PptxTestConstants.PresentationPart, static root =>
            {
                var ids = root.Element(P + "sldIdLst")!.Elements().Select(static e => (string)e.Attribute(R + "id")!).ToList();
                root.Element(P + "notesSz")!.AddAfterSelf(
                    new XElement(
                        P + "custShowLst",
                        new XElement(
                            P + "custShow",
                            new XAttribute("name", "Show"),
                            new XAttribute("id", 0),
                            new XElement(P + "sldLst", ((int[])[2, 0, 1]).Select(i => new XElement(P + "sld", new XAttribute(R + "id", ids[i]))))
                        )
                    )
                );
            }),
            ("ppt/presProps.xml", static root => root.Element(P + "showPr")!.Element(P + "present")!.AddAfterSelf(new XElement(P + "custShow", new XAttribute("id", 0))))
        );
        await using var doc = await LoadAsync(deck, openXmlEngine);
        doc.Slides.RemoveAt(1);
        _ = doc.Slides.AddBlank(doc.Slides[0].Layout);
        doc.Slides.MoveTo(1, 0);

        _ = await SaveAsync(doc, openXmlEngine);
        using var package = Sdk.Open(new MemoryStream(await SaveAsync(doc, openXmlEngine)), false);

        var show = Xml(package.PresentationPart!).Element(P + "custShowLst")!.Element(P + "custShow")!;
        ((string?)show.Attribute("name")).ShouldBe("Show");
        show.Descendants(P + "sld").Select(e => SlideName((SlidePart)package.PresentationPart!.GetPartById((string)e.Attribute(R + "id")!))).ShouldBe(["S3", "S1"]);
        Xml(package.PresentationPart!.PresentationPropertiesPart!).Element(P + "showPr")!.Element(P + "custShow").ShouldNotBeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NotesMaster_IsKept(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await SampleAsync(PptxTestConstants.NotesDeck), openXmlEngine);
        _ = doc.Slides.AddBlank(doc.Slides[0].Layout);
        doc.Slides[1].Notes.NotesText = "new";

        _ = await SaveAsync(doc, openXmlEngine);
        var bytes = await SaveAsync(doc, openXmlEngine);
        for (var i = 0; i < 2; i++)
        {
            using var package = Sdk.Open(new MemoryStream(bytes), false);
            var master = package.PresentationPart!.NotesMasterPart.ShouldNotBeNull();
            _ = master.ThemePart.ShouldNotBeNull();
            _ = master.ImageParts.ShouldHaveSingleItem();
            var id = Xml(package.PresentationPart!).Element(P + "notesMasterIdLst")!.Elements().Single().Attribute(R + "id")!.Value;
            package.PresentationPart.GetPartById(id).ShouldBe(master);
            foreach (var slide in (int[])[0, 1])
                Slide(package, slide).Part.NotesSlidePart!.NotesMasterPart.ShouldNotBeNull();
            package.GetAllParts().OfType<ThemePart>().Select(static t => t.Uri).ShouldBeUnique();

            await using var again = await LoadAsync(bytes, openXmlEngine);
            bytes = await SaveAsync(again, openXmlEngine);
        }
    }

    // ── 2. Animations and SmartArt of loaded slides ───────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditedAnimations_AreSaved(bool openXmlEngine)
    {
        await using var source = await LoadAsync(await SampleAsync(PptxTestConstants.ShapesDeck));
        var shapeId = source.Slides[0].Shapes.First().ShapeId;
        _ = source.Slides[0].Animations.MainSequence.AddEffect(shapeId, AnimationPreset.Appear);

        await using var doc = await LoadAsync(await SaveAsync(source), openXmlEngine);
        doc.Slides[0].Animations.MainSequence.Effects.Count.ShouldBe(1);
        _ = doc.Slides[0].Animations.MainSequence.AddEffect(shapeId, AnimationPreset.Fade, EffectCategory.Exit);
        _ = await SaveAsync(doc, openXmlEngine);
        await using var again = await LoadAsync(await SaveAsync(doc, openXmlEngine), openXmlEngine);
        again.Slides[0].Animations.MainSequence.Effects.Select(static e => e.Preset).ShouldBe([AnimationPreset.Appear, AnimationPreset.Fade]);

        again.Slides[0].Animations.MainSequence.Clear();
        await using var last = await LoadAsync(await SaveAsync(again, openXmlEngine));
        last.Slides[0].Animations.HasAnimations.ShouldBeFalse();
    }

    private static (PresentationDocument Doc, int Slide, SmartArtShape Art) SmartArt(PresentationDocument doc)
    {
        var (slide, i) = doc.Slides.Select(static (s, i) => (s, i)).First(static x => x.s.Shapes.OfType<SmartArtShape>().Any());
        return (doc, i, slide.Shapes.OfType<SmartArtShape>().First());
    }

    private static IEnumerable<XElement> DiagramPoints(byte[] deck, int slide)
    {
        using var package = Sdk.Open(new MemoryStream(deck), false);
        return Xml(Slide(package, slide).Part.DiagramDataParts.First()).Descendants().Where(static e => e.Name.LocalName == "pt").ToList();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditedSmartArtText_IsSaved_AndOtherNodesStayAsLoaded(bool openXmlEngine)
    {
        var original = await SampleAsync(PptxTestConstants.ShapesDeck);
        var (doc, slide, art) = SmartArt(await LoadAsync(original, openXmlEngine));
        await using var _ = doc;
        art.Nodes.ShouldNotBeEmpty();
        var id = art.Nodes[0].ModelId;
        art.Nodes[0].Text = "Edited";

        await SaveAsync(doc, openXmlEngine);
        var bytes = await SaveAsync(doc, openXmlEngine);

        var (again, _, saved) = SmartArt(await LoadAsync(bytes));
        await using var __ = again;
        saved.Nodes[0].Text.ShouldBe("Edited");
        static IEnumerable<string> Others(IEnumerable<XElement> points, string id) =>
            points.Where(p => (string?)p.Attribute("modelId") != id).Select(static p => string.Concat(p.DescendantsAndSelf().Select(static e => $"<{e.Name.LocalName} {string.Join(' ', e.Attributes().Where(static a => !a.IsNamespaceDeclaration))}>{(e.HasElements ? "" : e.Value)}")));
        Others(DiagramPoints(bytes, slide), id).ShouldBe(Others(DiagramPoints(original, slide), id));
    }

    // ── 3. A deck without a slide list ────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SlidesAddedToADeckWithoutASlideList_AreSaved(bool keepSlides)
    {
        var deck = Edit(await SampleAsync(), (PptxTestConstants.PresentationPart, static root => root.Element(P + "sldIdLst")!.Remove()));
        if (!keepSlides)
        {
            using var ms = new MemoryStream();
            ms.Write(deck);
            using (var package = Sdk.Open(ms, true))
            {
                foreach (var slide in package.PresentationPart!.SlideParts.ToList())
                    package.PresentationPart.DeletePart(slide);
            }

            deck = ms.ToArray();
        }

        await using var doc = await LoadAsync(deck, true);
        doc.Slides.Count.ShouldBe(keepSlides ? 3 : 0);
        doc.Slides.AddBlank(doc.Masters[0].Layouts[0]).Name = "Added";

        _ = await SaveAsync(doc, true);
        var bytes = await SaveAsync(doc, true);

        await using var again = await LoadAsync(bytes);
        again.Slides.Count.ShouldBe(doc.Slides.Count);
        again.Slides[^1].Name.ShouldBe("Added");
        using var saved = Sdk.Open(new MemoryStream(bytes), false);
        saved.PresentationPart!.SlideParts.Count().ShouldBe(doc.Slides.Count);
    }

    [Fact]
    public async Task SlidesRemovedFromADeckWithoutASlideList_StayRemoved()
    {
        var deck = Edit(await SampleAsync(), (PptxTestConstants.PresentationPart, static root => root.Element(P + "sldIdLst")!.Remove()));
        await using var doc = await LoadAsync(deck, true);
        while (doc.Slides.Count > 0)
            doc.Slides.RemoveAt(0);

        await using var again = await LoadAsync(await SaveAsync(doc, true), true);

        again.Slides.Count.ShouldBe(0);
    }

    // ── 4. Notes of copied slides ─────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CopiedSlides_HaveTheNotes(bool openXmlEngine)
    {
        await using var source = await LoadAsync(await SampleAsync(PptxTestConstants.NotesDeck));
        source.Slides[0].Notes.NotesText = "loaded";
        _ = source.Slides.AddBlank(source.Slides[0].Layout);
        source.Slides[1].Notes.NotesText = "linked";
        source.Slides[1].Notes.NotesTextFrame!.Paragraphs[0].Runs[0].Format.Hyperlink = RunHyperlink.ToUrl("https://example.com/note");
        await using var loaded = await LoadAsync(await SaveAsync(source), openXmlEngine);
        loaded.Slides[0].Notes.NotesTextFrame!.Paragraphs[0].Runs[0].Format.Bold = InheritableBool.True;
        loaded.Slides[1].Notes.NotesTextFrame!.Paragraphs[0].Runs[0].Format.Hyperlink.ShouldNotBeNull();
        await using var target = await LoadAsync(await SampleAsync(), openXmlEngine);
        var count = target.Slides.Count;

        _ = loaded.Slides.AddClone(loaded.Slides[0]);
        _ = loaded.Slides.InsertClone(0, loaded.Slides[1]);
        _ = target.MergeSlidesFrom(loaded);
        loaded.Slides[^1].Notes.NotesText = "changed"; // the copy has its own text

        var copies = await SaveAsync(loaded, openXmlEngine);
        var merged = await SaveAsync(target, openXmlEngine);
        await using var first = await LoadAsync(copies);
        first.Slides.Select(static s => s.Notes.NotesText).ShouldBe(["linked", "loaded", "linked", "changed"]);
        await using var second = await LoadAsync(merged);
        second.Slides.Skip(count).Select(static s => s.Notes.NotesText).ShouldBe(["linked", "loaded", "linked", "loaded"]);
        second.Slides[count + 1].Notes.NotesTextFrame!.Paragraphs[0].Runs[0].Format.Bold.Value.ShouldBe(true);
        foreach (var (deck, slide) in ((byte[], int)[])[(copies, 0), (merged, count)])
        {
            using var package = Sdk.Open(new MemoryStream(deck), false);
            var notes = Slide(package, slide).Part.NotesSlidePart!;
            var id = (string)Xml(notes).Descendants(A + "hlinkClick").Single().Attribute(R + "id")!;
            notes.HyperlinkRelationships.Single(r => r.Id == id).Uri.OriginalString.ShouldBe("https://example.com/note");
            notes.SlidePart.ShouldNotBeNull();
        }
    }

    // ── 5. Hover links on new text ────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HoverLinkOnNewText_IsSaved(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await NamedAsync(await SampleAsync()), openXmlEngine);
        _ = doc.Slides[0].Shapes.AddTextBox(Inch, Inch, Inch, Inch, "Over");
        Text(doc, "Over").Format.HoverHyperlink = RunHyperlink.ToSlide(3);
        _ = doc.Slides[0].Shapes.AddTextBox(Inch, Inch, Inch, Inch, "Both");
        Text(doc, "Both").Format.Hyperlink = RunHyperlink.ToUrl("https://example.com/click");
        Text(doc, "Both").Format.HoverHyperlink = RunHyperlink.ToUrl("https://example.com/hover");

        _ = await SaveAsync(doc, openXmlEngine);
        var bytes = await SaveAsync(doc, openXmlEngine);

        TextLink(bytes, "Over", 0, "hlinkMouseOver").ShouldBe((Jump, "S3"));
        TextLink(bytes, "Both", 0, "hlinkMouseOver").Target.ShouldBe("https://example.com/hover");
        TextLink(bytes, "Both").Target.ShouldBe("https://example.com/click");
    }

    // A link without a target is not written, in notes either.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NotesLinksWithoutATarget_AreNotWritten(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await SampleAsync(), openXmlEngine);
        doc.Slides[0].Notes.NotesText = "note";
        var format = doc.Slides[0].Notes.NotesTextFrame!.Paragraphs[0].Runs[0].Format;
        format.Hyperlink = RunHyperlink.ToSlide(99);
        format.HoverHyperlink = RunHyperlink.ToSlide(0);

        _ = await SaveAsync(doc, openXmlEngine);
        await using var again = await LoadAsync(await SaveAsync(doc, openXmlEngine), openXmlEngine);
        again.Slides[0].Notes.NotesText.ShouldBe("note");
        again.Slides[0].Notes.NotesTextFrame!.Paragraphs[0].Runs[0].Format.Hyperlink = RunHyperlink.ToSlide(99);
        _ = await SaveAsync(again, openXmlEngine);
    }

    // A saved link has a relationship id, which means nothing once its target is cleared.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LinksClearedAfterASave_AreNotWritten(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await SampleAsync(), openXmlEngine);
        doc.Slides[0].Notes.NotesText = "note";
        var master = doc.Masters[0].Shapes.AddTextBox(Inch, Inch, Inch, Inch, "master");
        master.ClickAction = HyperlinkAction.ToUrl("https://example.com/shape");
        var links = new[]
        {
            doc.Slides[0].Notes.NotesTextFrame!.Paragraphs[0].Runs[0].Format,
            master.TextFrame.Paragraphs[0].Runs[0].Format
        };
        foreach (var format in links)
        {
            format.Hyperlink = RunHyperlink.ToUrl("https://example.com/click");
            format.HoverHyperlink = RunHyperlink.ToUrl("https://example.com/hover");
        }

        _ = await SaveAsync(doc, openXmlEngine);
        master.ClickAction.Url = null;
        foreach (var format in links)
        {
            format.Hyperlink!.Url = null;
            format.HoverHyperlink!.Url = null;
        }

        _ = await SaveAsync(doc, openXmlEngine);
        _ = await SaveAsync(doc, openXmlEngine);
    }

    // ── 6. Jumps of copied slides and masters ─────────────────────────────────

    // Slide 1 has a jump to slide 3 and one to itself in content the model does not know.
    private async Task<byte[]> UnknownJumpDeckAsync()
    {
        var jump = Linked(101, "Equation", """r:id="rId8" action="ppaction://hlinksldjump" """);
        var self = Linked(102, "Self", """r:id="rId9" action="ppaction://hlinksldjump" """);
        static string Wrap(string box) =>
            $"""<mc:AlternateContent><mc:Choice xmlns:a14="http://schemas.microsoft.com/office/drawing/2010/main" Requires="a14">{box}</mc:Choice><mc:Fallback>{box}</mc:Fallback></mc:AlternateContent>""";

        return await NamedAsync(
            await DeckAsync(
                $"""<x xmlns:p="{P}" xmlns:a="{A}" xmlns:r="{R}" xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006">{Wrap(jump)}{Wrap(self)}</x>""",
                ("rId8", "slide", "slide3.xml", null),
                ("rId9", "slide", "slide1.xml", null)
            )
        );
    }

    private static string?[] UnknownJumps(byte[] deck, int slide, string name)
    {
        using var package = Sdk.Open(new MemoryStream(deck), false);
        var (part, xml) = Slide(package, slide);
        return
        [
            .. xml.Descendants(P + "cNvPr").Where(e => (string?)e.Attribute("name") == name)
                .Select(static e => (string?)e.Element(A + "hlinkClick")?.Attribute(R + "id"))
                .Select(id => id is null ? null : ((SlidePart)part.GetPartById(id)) == part ? "itself" : SlideName((SlidePart)part.GetPartById(id)))
        ];
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MergedJumpsOfUnknownContent_LeadToTheMergedCopies(bool openXmlEngine)
    {
        await using var source = await LoadAsync(await UnknownJumpDeckAsync());
        await using var target = await LoadAsync(await SampleAsync(PptxTestConstants.ShapesDeck), openXmlEngine);
        var count = target.Slides.Count;

        _ = target.MergeSlidesFrom(source);
        _ = target.MergeSlidesFrom(source);

        _ = await SaveAsync(target, openXmlEngine);
        var bytes = await SaveAsync(target, openXmlEngine);
        foreach (var first in (int[])[count, count + 3])
        {
            UnknownJumps(bytes, first, "Equation").ShouldBe(["S3", "S3"]);
            UnknownJumps(bytes, first, "Self").ShouldBe(["itself", "itself"]);
            using var package = Sdk.Open(new MemoryStream(bytes), false);
            var (part, xml) = Slide(package, first);
            var id = (string)xml.Descendants(A + "hlinkClick").First().Attribute(R + "id")!;
            part.GetPartById(id).Uri.ShouldBe(Slide(package, first + 2).Part.Uri);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task JumpsMergedIntoTheSameDeck_LeadToTheCopies(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await UnknownJumpDeckAsync(), openXmlEngine);
        doc.Slides[1].Shapes.AddTextBox(Inch, Inch, Inch, Inch, "Modelled").ClickAction = HyperlinkAction.ToSlide(1);

        _ = doc.MergeSlidesFrom(doc);

        _ = await SaveAsync(doc, openXmlEngine);
        var bytes = await SaveAsync(doc, openXmlEngine);
        UnknownJumps(bytes, 3, "Self").ShouldBe(["itself", "itself"]);
        UnknownJumps(bytes, 0, "Self").ShouldBe(["itself", "itself"]);
        using var package = Sdk.Open(new MemoryStream(bytes), false);
        foreach (var (from, to) in ((int, int)[])[(0, 2), (3, 5)])
        {
            var (part, xml) = Slide(package, from);
            part.GetPartById((string)xml.Descendants(A + "hlinkClick").First().Attribute(R + "id")!).Uri.ShouldBe(Slide(package, to).Part.Uri);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClonedJumpsOfUnknownContent_AreRemoved_UnlessTheyLeadToTheirOwnSlide(bool openXmlEngine)
    {
        await using var source = await LoadAsync(await UnknownJumpDeckAsync());
        await using var target = await LoadAsync(await SampleAsync(PptxTestConstants.ShapesDeck), openXmlEngine);
        var count = target.Slides.Count;

        var clone = target.Slides.AddClone(source.Slides[0]);
        _ = target.Slides.AddClone(clone); // a clone of the clone leads where a clone in the same deck does

        _ = await SaveAsync(target, openXmlEngine);
        var bytes = await SaveAsync(target, openXmlEngine);
        UnknownJumps(bytes, count, "Equation").ShouldBe([null, null]);
        UnknownJumps(bytes, count, "Self").ShouldBe(["itself", "itself"]);
        UnknownJumps(bytes, count + 1, "Equation").ShouldBe([null, null]);
        using var package = Sdk.Open(new MemoryStream(bytes), false);
        var (part, xml) = Slide(package, count + 1);
        part.GetPartById((string)xml.Descendants(A + "hlinkClick").First().Attribute(R + "id")!).Uri.ShouldBe(Slide(package, count).Part.Uri);
    }

    // A master of another deck with a jump to slide 2, loaded from the file or set in code.
    private async Task<PresentationDocument> MasterJumpDeckAsync(bool isLoaded)
    {
        var deck = await NamedAsync(await SampleAsync());
        if (isLoaded)
        {
            deck = AddRelationships(
                Edit(
                    deck,
                    (PptxTestConstants.SlideMaster1Part, static root => root.Descendants(P + "spTree").Single().Add(
                        XElement.Parse($"""<x xmlns:p="{P}" xmlns:a="{A}" xmlns:r="{R}">{Linked(100, "Home", """r:id="rId80" action="ppaction://hlinksldjump" """)}</x>""").Elements()
                    ))
                ),
                "ppt/slideMasters/_rels/slideMaster1.xml.rels",
                ("rId80", "slide", "../slides/slide2.xml")
            );
        }

        var doc = await LoadAsync(deck);
        if (!isLoaded)
        {
            var box = doc.Masters[0].Shapes.AddTextBox(Inch, Inch, Inch, Inch, "Home");
            box.Name = "Home";
            box.ClickAction = HyperlinkAction.ToSlide(2);
        }

        return doc;
    }

    private static string? MasterJump(byte[] deck)
    {
        using var package = Sdk.Open(new MemoryStream(deck), false);
        var master = package.PresentationPart!.SlideMasterParts.Single(static m => Xml(m).Descendants(P + "cNvPr").Any(static e => (string?)e.Attribute("name") == "Home"));
        var id = (string?)Xml(master).Descendants(P + "cNvPr").Single(static e => (string?)e.Attribute("name") == "Home").Element(A + "hlinkClick")?.Attribute(R + "id");
        return id is null ? null : SlideName((SlidePart)master.GetPartById(id));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task JumpsOfMergedMasters_LeadToTheMergedCopies(bool openXmlEngine, bool isLoaded, bool cloneFirst)
    {
        await using var source = await MasterJumpDeckAsync(isLoaded);
        await using var target = await LoadAsync(await SampleAsync(PptxTestConstants.ShapesDeck), openXmlEngine);
        if (cloneFirst)
            _ = target.Slides.AddClone(source.Slides[0]);

        var merged = target.MergeSlidesFrom(source);
        _ = target.MergeSlidesFrom(source);

        _ = await SaveAsync(target, openXmlEngine);
        var bytes = await SaveAsync(target, openXmlEngine);
        MasterJump(bytes).ShouldBe("S2");
        using var package = Sdk.Open(new MemoryStream(bytes), false);
        var master = Slide(package, merged[0].SlideNumber - 1).Part.SlideLayoutPart!.SlideMasterPart!;
        master.Parts.Select(static p => p.OpenXmlPart).OfType<SlidePart>().ShouldHaveSingleItem().Uri.ShouldBe(Slide(package, merged[1].SlideNumber - 1).Part.Uri);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task JumpsOfAClonedMaster_AreRemoved(bool openXmlEngine, bool isLoaded)
    {
        await using var source = await MasterJumpDeckAsync(isLoaded);
        await using var target = await LoadAsync(await SampleAsync(PptxTestConstants.ShapesDeck), openXmlEngine);

        _ = target.Slides.AddClone(source.Slides[0]);

        _ = await SaveAsync(target, openXmlEngine);
        MasterJump(await SaveAsync(target, openXmlEngine)).ShouldBeNull();
    }

    // AddClone of the jump's target gives the master a jump to that copy; a merge gives it the merged one.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task JumpsOfAMasterImportedWithItsTarget_LeadToThatCopy_AndThenToTheMergedOne(bool openXmlEngine, bool isLoaded)
    {
        await using var source = await MasterJumpDeckAsync(isLoaded);
        await using var target = await LoadAsync(await SampleAsync(PptxTestConstants.ShapesDeck), openXmlEngine);
        var clone = target.Slides.AddClone(source.Slides[1]);

        _ = await SaveAsync(target, openXmlEngine);
        LeadsTo(await SaveAsync(target, openXmlEngine)).ShouldBe(clone.SlideNumber);

        var merged = target.MergeSlidesFrom(source);

        _ = await SaveAsync(target, openXmlEngine);
        LeadsTo(await SaveAsync(target, openXmlEngine)).ShouldBe(merged[1].SlideNumber);

        int LeadsTo(byte[] deck)
        {
            using var package = Sdk.Open(new MemoryStream(deck), false);
            var master = package.PresentationPart!.SlideMasterParts.Single(static m => Xml(m).Descendants(P + "cNvPr").Any(static e => (string?)e.Attribute("name") == "Home"));
            var linked = master.Parts.Select(static p => p.OpenXmlPart).OfType<SlidePart>().ShouldHaveSingleItem().Uri;
            return Enumerable.Range(0, target.Slides.Count).Single(i => Slide(package, i).Part.Uri == linked) + 1;
        }
    }

    // A removed slide keeps the number it had, which another slide has now.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CloneOfARemovedSlideOfAnotherDeck_HasNoJumpToItself_ForTheSlideThatTookItsNumber(bool openXmlEngine)
    {
        await using var source = await LoadAsync(await NamedAsync(await SampleAsync()));
        var removed = source.Slides[1];
        removed.Shapes.AddTextBox(Inch, Inch, Inch, Inch, "Go").ClickAction = HyperlinkAction.ToSlide(3);
        source.Slides.Remove(removed);
        await using var target = await LoadAsync(await SampleAsync(PptxTestConstants.ShapesDeck), openXmlEngine);

        var clone = target.Slides.AddClone(removed);

        clone.Shapes.Last().ClickAction.ShouldBeNull();
    }

    // A removed slide is kept only while the caller can still copy it back, with all its pictures and data.
    [Fact]
    public async Task RemovedSlide_IsFreedWithTheLastReferenceToIt()
    {
        await using var doc = await LoadAsync(await SampleAsync());
        var removed = Remove(doc);

        GC.Collect();

        removed.IsAlive.ShouldBeFalse();

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference Remove(PresentationDocument doc)
        {
            var slide = doc.Slides[1];
            doc.Slides.Remove(slide);
            return new WeakReference(slide);
        }
    }

    // What PowerPoint 2016 wrote for shape 100 appearing on click, shape 101 fading in with it and
    // shape 100 disappearing after them.
    private const string PowerPointTiming = """<p:timing><p:tnLst><p:par><p:cTn id="1" dur="indefinite" restart="never" nodeType="tmRoot"><p:childTnLst><p:seq concurrent="1" nextAc="seek"><p:cTn id="2" dur="indefinite" nodeType="mainSeq"><p:childTnLst><p:par><p:cTn id="3" fill="hold"><p:stCondLst><p:cond delay="indefinite"/></p:stCondLst><p:childTnLst><p:par><p:cTn id="4" fill="hold"><p:stCondLst><p:cond delay="0"/></p:stCondLst><p:childTnLst><p:par><p:cTn id="5" presetID="1" presetClass="entr" presetSubtype="0" fill="hold" grpId="0" nodeType="clickEffect"><p:stCondLst><p:cond delay="0"/></p:stCondLst><p:childTnLst><p:set><p:cBhvr><p:cTn id="6" dur="1" fill="hold"><p:stCondLst><p:cond delay="0"/></p:stCondLst></p:cTn><p:tgtEl><p:spTgt spid="100"/></p:tgtEl><p:attrNameLst><p:attrName>style.visibility</p:attrName></p:attrNameLst></p:cBhvr><p:to><p:strVal val="visible"/></p:to></p:set></p:childTnLst></p:cTn></p:par><p:par><p:cTn id="7" presetID="10" presetClass="entr" presetSubtype="0" fill="hold" grpId="0" nodeType="withEffect"><p:stCondLst><p:cond delay="0"/></p:stCondLst><p:childTnLst><p:set><p:cBhvr><p:cTn id="8" dur="1" fill="hold"><p:stCondLst><p:cond delay="0"/></p:stCondLst></p:cTn><p:tgtEl><p:spTgt spid="101"/></p:tgtEl><p:attrNameLst><p:attrName>style.visibility</p:attrName></p:attrNameLst></p:cBhvr><p:to><p:strVal val="visible"/></p:to></p:set><p:animEffect transition="in" filter="fade"><p:cBhvr><p:cTn id="9" dur="500"/><p:tgtEl><p:spTgt spid="101"/></p:tgtEl></p:cBhvr></p:animEffect></p:childTnLst></p:cTn></p:par></p:childTnLst></p:cTn></p:par><p:par><p:cTn id="10" fill="hold"><p:stCondLst><p:cond delay="500"/></p:stCondLst><p:childTnLst><p:par><p:cTn id="11" presetID="1" presetClass="exit" presetSubtype="0" fill="hold" grpId="1" nodeType="afterEffect"><p:stCondLst><p:cond delay="0"/></p:stCondLst><p:childTnLst><p:set><p:cBhvr><p:cTn id="12" dur="1" fill="hold"><p:stCondLst><p:cond delay="0"/></p:stCondLst></p:cTn><p:tgtEl><p:spTgt spid="100"/></p:tgtEl><p:attrNameLst><p:attrName>style.visibility</p:attrName></p:attrNameLst></p:cBhvr><p:to><p:strVal val="hidden"/></p:to></p:set></p:childTnLst></p:cTn></p:par></p:childTnLst></p:cTn></p:par></p:childTnLst></p:cTn></p:par></p:childTnLst></p:cTn><p:prevCondLst><p:cond evt="onPrev" delay="0"><p:tgtEl><p:sldTgt/></p:tgtEl></p:cond></p:prevCondLst><p:nextCondLst><p:cond evt="onNext" delay="0"><p:tgtEl><p:sldTgt/></p:tgtEl></p:cond></p:nextCondLst></p:seq></p:childTnLst></p:cTn></p:par></p:tnLst><p:bldLst><p:bldP spid="100" grpId="0"/><p:bldP spid="100" grpId="1"/><p:bldP spid="101" grpId="0"/></p:bldLst></p:timing>""";

    private async Task<byte[]> AnimatedDeckAsync() => Edit(
        await DeckAsync($"""<x xmlns:p="{P}" xmlns:a="{A}">{Box(100, "One")}{Box(101, "Two")}</x>"""),
        (PptxTestConstants.Slide1Part, static root => root.Add(XElement.Parse(PowerPointTiming.Replace("<p:timing>", $"<p:timing xmlns:p=\"{P}\">"))))
    );

    private static (uint, AnimationPreset, EffectCategory, EffectTrigger, double)[] Effects(PresentationDocument doc) =>
        [.. doc.Slides[0].Animations.MainSequence.Effects.Select(static e => (e.TargetShapeId, e.Preset, e.Category, e.Trigger, e.Timing.DurationSeconds))];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnimationsOfPowerPoint_AreReadAndKept(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await AnimatedDeckAsync(), openXmlEngine);
        var loaded = Effects(doc);
        loaded.Select(static e => (e.Item1, e.Item2, e.Item3, e.Item4)).ShouldBe(
            [
                (100u, AnimationPreset.Appear, EffectCategory.Entrance, EffectTrigger.OnClick),
                (101u, AnimationPreset.Fade, EffectCategory.Entrance, EffectTrigger.WithPrevious),
                (100u, AnimationPreset.Appear, EffectCategory.Exit, EffectTrigger.AfterPrevious)
            ]
        );
        loaded[1].Item5.ShouldBe(0.5);

        _ = doc.Slides[0].Animations.MainSequence.AddEffect(101, AnimationPreset.Appear, EffectCategory.Exit);
        _ = await SaveAsync(doc, openXmlEngine);
        var bytes = await SaveAsync(doc, openXmlEngine);

        await using var again = await LoadAsync(bytes, openXmlEngine);
        Effects(again).Take(3).ShouldBe(loaded);
        Effects(again).Length.ShouldBe(4);
        using var package = Sdk.Open(new MemoryStream(bytes), false);
        var timing = Slide(package, 0).Xml.Element(P + "timing")!;
        // Each effect is in a step of a click group, which is in the main sequence.
        foreach (var effect in timing.Descendants(P + "cTn").Where(static e => e.Attribute("presetID") != null))
        {
            ((string?)effect.Ancestors(P + "cTn").ElementAt(2).Attribute("nodeType")).ShouldBe("mainSeq");
        }

        // The groups that a shape builds in are numbered per shape and listed once.
        var builds = timing.Element(P + "bldLst")!.Elements().Select(static e => ((string?)e.Attribute("spid"), (string?)e.Attribute("grpId"))).ToList();
        builds.ShouldBeUnique();
        builds.Order().ShouldBe(timing.Descendants(P + "cTn").Where(static e => e.Attribute("presetID") != null)
            .Select(static e => ((string?)e.Descendants(P + "spTgt").First().Attribute("spid"), (string?)e.Attribute("grpId"))).Order());
        timing.Descendants(P + "cTn").Select(static e => (string?)e.Attribute("id")).ShouldBeUnique();
    }

    // Removing a shape takes its effects with it, and every kind of effect gives a valid slide.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnimationsOfRemovedShapes_AreNotSaved(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await AnimatedDeckAsync(), openXmlEngine);
        var shapes = doc.Slides[0].Shapes;
        shapes.Remove(shapes.Single(static s => s.Name == "One"));
        _ = doc.Slides[0].Animations.MainSequence.AddEffect(101, AnimationPreset.Spin, EffectCategory.Emphasis);
        _ = doc.Slides[0].Animations.AddInteractiveSequence(101).Sequence.AddEffect(101, AnimationPreset.Appear);
        _ = doc.Slides[0].Animations.AddInteractiveSequence(100).Sequence.AddEffect(101, AnimationPreset.Appear);

        await using var again = await LoadAsync(await SaveAsync(doc, openXmlEngine), openXmlEngine);

        Effects(again).Select(static e => e.Item1).ShouldBe([101u, 101u]);
        again.Slides[0].Animations.InteractiveSequences.ShouldHaveSingleItem().TriggerShapeId.ShouldBe(101u);
    }
}
