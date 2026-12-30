using System.IO.Compression;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using Shouldly;
using Unchained.Pptx.Animations;
using Unchained.Pptx.Shapes;
using Unchained.Pptx.Slides;
using Xunit;
using PresentationDocument = Unchained.Pptx.Engine.PresentationDocument;
using Sdk = DocumentFormat.OpenXml.Packaging.PresentationDocument;

namespace Unchained.Pptx.Tests.IntegrationTests;

public sealed partial class SlideContentTests
{
    private static readonly XNamespace P159 = "http://schemas.microsoft.com/office/powerpoint/2015/09/main";

    // ── Timing of removed shapes ──────────────────────────────────────────────

    // Both boxes are animated; the first also has media playback and starts a sequence when clicked.
    private static XElement TimingWithMedia()
    {
        var timing = Timing();
        timing.Element(P + "tnLst")!.Element(P + "par")!.Element(P + "cTn")!.Element(P + "childTnLst")!.Add(
            XElement.Parse(
                $"""<p:video xmlns:p="{P}"><p:cMediaNode><p:cTn id="20" fill="hold" display="0"><p:stCondLst><p:cond delay="indefinite"/></p:stCondLst></p:cTn><p:tgtEl><p:spTgt spid="100"/></p:tgtEl></p:cMediaNode></p:video>"""
            ),
            XElement.Parse(
                $"""<p:seq xmlns:p="{P}" concurrent="1" nextAc="seek"><p:cTn id="21" restart="whenNotActive" fill="hold" evtFilter="cancelBubble" nodeType="interactiveSeq"><p:stCondLst><p:cond evt="onClick" delay="0"><p:tgtEl><p:spTgt spid="100"/></p:tgtEl></p:cond></p:stCondLst><p:childTnLst><p:par><p:cTn id="22" fill="hold"><p:stCondLst><p:cond delay="0"/></p:stCondLst></p:cTn></p:par></p:childTnLst></p:cTn></p:seq>"""
            )
        );
        return timing;
    }

    private async Task<byte[]> AnimatedMasterAndLayoutAsync() => Edit(
        await SampleAsync(),
        (PptxTestConstants.SlideMaster1Part, static root =>
        {
            root.Descendants(P + "spTree").Single().Add(XElement.Parse($"""<x xmlns:p="{P}" xmlns:a="{A}">{Box(100, "One")}{Box(101, "Two")}</x>""").Elements());
            root.Element(P + "sldLayoutIdLst")!.AddAfterSelf(TimingWithMedia());
        }),
        ("ppt/slideLayouts/slideLayout1.xml", static root =>
        {
            root.Descendants(P + "spTree").Single().Add(XElement.Parse($"""<x xmlns:p="{P}" xmlns:a="{A}">{Box(100, "One")}{Box(101, "Two")}</x>""").Elements());
            root.Element(P + "clrMapOvr")!.AddAfterSelf(TimingWithMedia());
        })
    );

    private static XElement[] MasterAndLayoutXml(Sdk package)
    {
        var master = package.PresentationPart!.SlideMasterParts.Single();
        return [Xml(master), Xml(master.SlideLayoutParts.Single(static l => l.Uri.OriginalString.EndsWith("slideLayout1.xml", StringComparison.Ordinal)))];
    }

    private static void RemoveFromMasterAndLayouts(PresentationDocument doc, params string[] names)
    {
        foreach (var shapes in doc.Masters.SelectMany(static m => m.Layouts.Select(static l => l.Shapes).Prepend(m.Shapes)))
        {
            foreach (var shape in shapes.Where(s => names.Contains(s.Name)).ToList())
                shapes.Remove(shape);
        }
    }

    // PowerPoint does not open a file whose timing plays a shape that is not there.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemovedMasterAndLayoutShape_IsNotAnimated_AndTheOthersStay(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await AnimatedMasterAndLayoutAsync(), openXmlEngine);
        RemoveFromMasterAndLayouts(doc, "One");

        _ = await SaveAsync(doc, openXmlEngine);
        using var package = Sdk.Open(new MemoryStream(await SaveAsync(doc, openXmlEngine)), false);

        foreach (var xml in MasterAndLayoutXml(package))
        {
            var targets = xml.Descendants(P + "spTgt").Select(static e => (string?)e.Attribute("spid")).ToList();
            targets.ShouldNotBeEmpty();
            targets.ShouldAllBe(static id => id == "101");
            xml.Descendants(P + "bldP").Select(static e => (string?)e.Attribute("spid")).ShouldBe(["101"]);
            xml.Descendants(P + "video").ShouldBeEmpty();
            xml.Descendants(P + "seq").ShouldHaveSingleItem();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemovingAllAnimatedShapes_RemovesTheTiming(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await AnimatedMasterAndLayoutAsync(), openXmlEngine);
        RemoveFromMasterAndLayouts(doc, "One", "Two");

        using var package = Sdk.Open(new MemoryStream(await SaveAsync(doc, openXmlEngine)), false);

        foreach (var xml in MasterAndLayoutXml(package))
            xml.Elements(P + "timing").ShouldBeEmpty();
    }

    // ── Transitions ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EveryTransition_IsValid_AndKeepsItsDuration(bool openXmlEngine)
    {
        var effects = Enum.GetValues<TransitionEffect>();
        await using var doc = await LoadAsync(await SampleAsync(), openXmlEngine);
        while (doc.Slides.Count < effects.Length)
            _ = doc.Slides.AddBlank(doc.Slides[0].Layout);
        for (var i = 0; i < effects.Length; i++)
        {
            doc.Slides[i].Transition.Effect = effects[i];
            doc.Slides[i].Transition.DurationSeconds = i % 2 == 0 ? 2.0 : 0.5;
        }

        _ = await SaveAsync(doc, openXmlEngine);
        await using var again = await LoadAsync(await SaveAsync(doc, openXmlEngine), openXmlEngine);

        again.Slides.Select(static s => s.Transition.Effect).ShouldBe(effects);
        again.Slides.Skip(1).Select(static s => s.Transition.DurationSeconds).ShouldBe(effects.Skip(1).Select(static (_, i) => i % 2 == 0 ? 0.5 : 2.0));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UncoverAndMorph_AreWrittenAsPowerPointWritesThem(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await SampleAsync(), openXmlEngine);
        doc.Slides[0].Transition.Effect = TransitionEffect.UncoverUp;
        doc.Slides[1].Transition.Effect = TransitionEffect.Morph;

        using var package = Sdk.Open(new MemoryStream(await SaveAsync(doc, openXmlEngine)), false);

        ((string?)Slide(package, 0).Xml.Descendants(P + "pull").ShouldHaveSingleItem().Attribute("dir")).ShouldBe("u");
        var morph = Slide(package, 1).Xml.Elements(Mc + "AlternateContent").ShouldHaveSingleItem();
        morph.Element(Mc + "Choice")!.Descendants(P159 + "morph").ShouldHaveSingleItem();
        morph.Element(Mc + "Fallback")!.Descendants(P + "fade").ShouldHaveSingleItem();
    }

    private async Task<byte[]> NewerTransitionDeckAsync() => await CopyDeckAsync(XElement.Parse(NewerTransition));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TransitionInAlternateContent_IsRead_AndKeepsItsEffectAndSound(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await NewerTransitionDeckAsync(), openXmlEngine);
        var transition = doc.Slides[0].Transition;
        (transition.Effect, transition.DurationSeconds, transition.AutoAdvanceSeconds).ShouldBe((TransitionEffect.Fade, 2.0, 3.0));

        transition.DurationSeconds = 4;
        _ = await SaveAsync(doc, openXmlEngine);
        using var package = Sdk.Open(new MemoryStream(await SaveAsync(doc, openXmlEngine)), false);

        var content = Slide(package, 0).Xml.Elements(Mc + "AlternateContent").ShouldHaveSingleItem();
        var choice = content.Element(Mc + "Choice")!.Element(P + "transition")!;
        ((string?)choice.Attribute(P14 + "dur")).ShouldBe("4000");
        ((string?)choice.Attribute("advTm")).ShouldBe("3000");
        choice.Elements().Select(static e => e.Name.LocalName).ShouldBe(["ripple", "sndAc"]);
        content.Element(Mc + "Fallback")!.Descendants(P + "snd").ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task RemovedTransition_IsNotSaved(bool openXmlEngine, bool isAlternateContent)
    {
        var deck = await CopyDeckAsync(XElement.Parse(isAlternateContent ? NewerTransition : $"""<p:transition xmlns:p="{P}"><p:fade/></p:transition>"""));
        await using var doc = await LoadAsync(deck, openXmlEngine);
        doc.Slides[0].Transition.Effect = TransitionEffect.None;
        doc.Slides[0].Transition.AutoAdvanceSeconds = null;

        using var package = Sdk.Open(new MemoryStream(await SaveAsync(doc, openXmlEngine)), false);

        Slide(package, 0).Xml.Descendants(P + "transition").ShouldBeEmpty();
    }

    // ── Effects with behaviors the model does not have ────────────────────────

    // PowerPoint's "play" effect of a video, and a motion path.
    private static XElement PlaybackAndPathTiming()
    {
        var timing = Timing();
        timing.Descendants(P + "cTn").Single(static e => (string?)e.Attribute("id") == "11").Parent!.AddAfterSelf(
            XElement.Parse(
                $"""<p:par xmlns:p="{P}"><p:cTn id="13" presetID="1" presetClass="mediacall" presetSubtype="0" fill="hold" nodeType="afterEffect"><p:stCondLst><p:cond delay="0"/></p:stCondLst><p:childTnLst><p:cmd type="call" cmd="playFrom(0.0)"><p:cBhvr><p:cTn id="14" dur="2000" fill="hold"/><p:tgtEl><p:spTgt spid="101"/></p:tgtEl></p:cBhvr></p:cmd></p:childTnLst></p:cTn></p:par>"""
            ),
            XElement.Parse(
                $"""<p:par xmlns:p="{P}"><p:cTn id="15" presetID="42" presetClass="path" presetSubtype="0" fill="hold" nodeType="afterEffect"><p:stCondLst><p:cond delay="0"/></p:stCondLst><p:childTnLst><p:animMotion origin="layout" path="M 0 0 L 0.25 0" pathEditMode="relative"><p:cBhvr><p:cTn id="16" dur="2000" fill="hold"/><p:tgtEl><p:spTgt spid="101"/></p:tgtEl><p:attrNameLst><p:attrName>ppt_x</p:attrName><p:attrName>ppt_y</p:attrName></p:attrNameLst></p:cBhvr></p:animMotion></p:childTnLst></p:cTn></p:par>"""
            )
        );
        return timing;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditedTiming_KeepsWhatTheEffectDoes(bool openXmlEngine)
    {
        var deck = Edit(await CopyDeckAsync(XElement.Parse(NewerTransition)), (PptxTestConstants.Slide1Part, static root => SetAfterColorMap(root, PlaybackAndPathTiming())));
        await using var doc = await LoadAsync(deck, openXmlEngine);
        var effects = doc.Slides[0].Animations.MainSequence.Effects;
        foreach (var effect in effects.Skip(effects.Count - 2))
        {
            effect.Timing.DelaySeconds = 1;
            effect.Timing.DurationSeconds = 4;
        }

        _ = await SaveAsync(doc, openXmlEngine);
        using var package = Sdk.Open(new MemoryStream(await SaveAsync(doc, openXmlEngine)), false);

        var xml = Slide(package, 0).Xml;
        foreach (var (presetClass, behavior) in ((string, string)[])[("mediacall", "cmd"), ("path", "animMotion")])
        {
            var ctn = xml.Descendants(P + "cTn").Single(e => (string?)e.Attribute("presetClass") == presetClass);
            ((string?)ctn.Element(P + "stCondLst")!.Element(P + "cond")!.Attribute("delay")).ShouldBe("1000");
            var child = ctn.Element(P + "childTnLst")!.Elements().ShouldHaveSingleItem();
            child.Name.LocalName.ShouldBe(behavior);
            ((string?)child.Descendants(P + "cTn").Single().Attribute("dur")).ShouldBe("4000");
        }
    }

    // ── Sections ──────────────────────────────────────────────────────────────

    // PowerPoint puts a slide that no section lists into the section of the slide before it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddedAndMovedSlides_JoinTheSectionOfTheSlideBefore(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await SampleAsync(), openXmlEngine);
        var (one, two, three) = (doc.Slides[0].SlideId, doc.Slides[1].SlideId, doc.Slides[2].SlideId);
        var a = doc.Sections.Add("A", [one, two]);
        var b = doc.Sections.Add("B", [three]);

        var first = doc.Slides.InsertBlank(0, doc.Slides[0].Layout).SlideId; // 0 1 2 | 3
        a.SlideIds.ShouldBe([first, one, two]);
        var boundary = doc.Slides.InsertBlank(3, doc.Slides[0].Layout).SlideId; // first one two boundary | three
        a.SlideIds.ShouldBe([first, one, two, boundary]);
        var last = doc.Slides.AddBlank(doc.Slides[0].Layout).SlideId;
        var clone = doc.Slides.InsertClone(2, doc.Slides[0]).SlideId;
        a.SlideIds.ShouldBe([first, one, clone, two, boundary]);
        b.SlideIds.ShouldBe([three, last]);

        doc.Slides.MoveTo(1, doc.Slides.Count - 1); // "one" to the end
        a.SlideIds.ShouldBe([first, clone, two, boundary]);
        b.SlideIds.ShouldBe([three, last, one]);
        doc.Slides.MoveTo(doc.Slides.Count - 1, 0); // and to the start
        a.SlideIds.ShouldBe([one, first, clone, two, boundary]);

        await using var source = await LoadAsync(await SampleAsync(), openXmlEngine);
        var merged = doc.MergeSlidesFrom(source);
        b.SlideIds.ShouldBe([three, last, .. merged.Select(static s => s.SlideId)]);

        await using var again = await LoadAsync(await SaveAsync(doc, openXmlEngine), openXmlEngine);
        again.Sections.SelectMany(static s => s.SlideIds).ShouldBe(again.Slides.Select(static s => s.SlideId));
    }

    // ── SmartArt ──────────────────────────────────────────────────────────────

    // LibreOffice shows the cached drawing, not the data.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditedSmartArtText_IsAlsoInTheDrawing(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await SampleAsync(PptxTestConstants.ShapesDeck), openXmlEngine);
        var node = doc.Slides.SelectMany(static s => s.Shapes).OfType<SmartArtShape>().First().Nodes.Single(static n => n.Text == " Smart Art");
        node.Text = "Edited\nTwice";

        _ = await SaveAsync(doc, openXmlEngine);
        var saved = await SaveAsync(doc, openXmlEngine);

        using var zip = new ZipArchive(new MemoryStream(saved));
        await using var stream = await zip.Entries.Single(static e => e.FullName.StartsWith("ppt/diagrams/drawing", StringComparison.Ordinal) && e.Name.EndsWith(".xml", StringComparison.Ordinal))
            .OpenAsync(TestContext.Current.CancellationToken);
        var texts = XDocument.Load(stream).Descendants(A + "p").Select(static p => string.Concat(p.Descendants(A + "t").Select(static t => t.Value))).ToList();
        texts.ShouldContain("Edited");
        texts.ShouldContain("Twice");
        texts.ShouldContain("shapes[5]");
        texts.ShouldNotContain(" Smart Art");
    }

    // ── What the default writer keeps ─────────────────────────────────────────

    [Fact]
    public async Task DefaultSave_KeepsPresentationContentTheModelDoesNotHave()
    {
        const string custom = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/customXml";
        var deck = Edit(
            await SampleAsync(),
            (PptxTestConstants.PresentationPart, static root =>
            {
                root.SetAttributeValue("firstSlideNum", 5);
                root.Element(P + "notesSz")!.SetAttributeValue("cx", 7000000);
                root.Add(XElement.Parse($"""<p:extLst xmlns:p="{P}"><p:ext uri="urn:test"><x xmlns="urn:test"/></p:ext></p:extLst>"""));
            }),
            (PptxTestConstants.PresentationRelationshipsPart, static root => root.Add(
                new XElement(Rels + "Relationship", new XAttribute("Id", "rId20"), new XAttribute("Type", custom), new XAttribute("Target", "../customXml/item1.xml"))
            )),
            (PptxTestConstants.Slide1Part, static root => root.SetAttributeValue("showMasterSp", 0))
        );
        using (var ms = new MemoryStream())
        {
            await ms.WriteAsync(deck, TestContext.Current.CancellationToken);
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, true))
            await using (var item = await zip.CreateEntry("customXml/item1.xml").OpenAsync(TestContext.Current.CancellationToken))
                await item.WriteAsync("<data/>"u8.ToArray(), TestContext.Current.CancellationToken);
            deck = ms.ToArray();
        }

        await using var doc = await LoadAsync(deck);
        _ = doc.Slides.AddBlank(doc.Slides[0].Layout);

        var saved = await SaveAsync(doc);
        await using var again = await LoadAsync(await SaveAsync(doc));
        using var package = Sdk.Open(new MemoryStream(saved), false);
        var presentation = Xml(package.PresentationPart!);
        ((string?)presentation.Attribute("firstSlideNum")).ShouldBe("5");
        ((string?)presentation.Attribute("saveSubsetFonts")).ShouldBe("1");
        ((string?)presentation.Element(P + "notesSz")!.Attribute("cx")).ShouldBe("7000000");
        ((string?)presentation.Element(P + "sldSz")!.Attribute("type")).ShouldBe("screen4x3");
        presentation.Element(P + "defaultTextStyle").ShouldNotBeNull();
        presentation.Descendants(P + "ext").Select(static e => (string?)e.Attribute("uri")).ShouldContain("urn:test");
        var slide = Slide(package, 0).Xml;
        ((string?)slide.Attribute("showMasterSp")).ShouldBe("0");
        ((string?)slide.Descendants(P14 + "creationId").ShouldHaveSingleItem().Attribute("val")).ShouldBe("2506543620");

        using var parts = new ZipArchive(new MemoryStream(saved));
        foreach (var name in (string[])["docProps/thumbnail.jpeg", "ppt/viewProps.xml", "ppt/printerSettings/printerSettings1.bin", "customXml/item1.xml"])
            parts.GetEntry(name).ShouldNotBeNull(name);
        again.Slides.Count.ShouldBe(doc.Slides.Count);
    }

    // ── Template and macro files ──────────────────────────────────────────────

    [Theory]
    [InlineData("application/vnd.ms-powerpoint.presentation.macroEnabled.main+xml")]
    [InlineData("application/vnd.ms-powerpoint.slideshow.macroEnabled.main+xml")]
    [InlineData("application/vnd.ms-powerpoint.template.macroEnabled.main+xml")]
    [InlineData("application/vnd.openxmlformats-officedocument.presentationml.template.main+xml")]
    public async Task TemplateAndMacroFiles_OpenWithTheSdkEngine(string contentType)
    {
        var deck = Edit(
            await SampleAsync(),
            (PptxTestConstants.ContentTypesPart, root => root.Elements().Single(static e => (string?)e.Attribute("PartName") == "/ppt/presentation.xml").SetAttributeValue("ContentType", contentType))
        );

        await using var doc = await LoadAsync(deck, true);

        doc.Slides.Count.ShouldBe(3);
    }
}
