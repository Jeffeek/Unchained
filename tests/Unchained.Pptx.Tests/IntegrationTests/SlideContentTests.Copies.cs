using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using Shouldly;
using Unchained.Pptx.Animations;
using Unchained.Pptx.Comments;
using Unchained.Pptx.Slides;
using Xunit;
using PresentationDocument = Unchained.Pptx.Engine.PresentationDocument;
using Sdk = DocumentFormat.OpenXml.Packaging.PresentationDocument;

namespace Unchained.Pptx.Tests.IntegrationTests;

public sealed partial class SlideContentTests
{
    private static readonly XNamespace Mc = "http://schemas.openxmlformats.org/markup-compatibility/2006";

    private const string MediaRelationship = "http://schemas.microsoft.com/office/2007/relationships/media";

    private static readonly byte[] Sound = [5, 6, 7, 8];

    // A transition as PowerPoint 2016 writes one that PowerPoint 2007 does not know, with a sound.
    private static string NewerTransition =>
        $"""
         <mc:AlternateContent xmlns:mc="{Mc}" xmlns:p="{P}" xmlns:r="{R}">
           <mc:Choice xmlns:p14="{P14}" Requires="p14"><p:transition spd="slow" p14:dur="2000" advTm="3000"><p14:ripple/><p:sndAc><p:stSnd><p:snd r:embed="rId5" name="beep.wav"/></p:stSnd></p:sndAc></p:transition></mc:Choice>
           <mc:Fallback><p:transition spd="slow" advTm="3000"><p:fade/><p:sndAc><p:stSnd><p:snd r:embed="rId5" name="beep.wav"/></p:stSnd></p:sndAc></p:transition></mc:Fallback>
         </mc:AlternateContent>
         """;

    // The sound that plays with an effect, as PowerPoint writes it.
    private const string EffectSound =
        """<p:subTnLst><p:audio><p:cMediaNode><p:cTn display="0" masterRel="sameClick"/><p:tgtEl><p:sndTgt r:embed="rId5" name="beep.wav"/></p:tgtEl></p:cMediaNode></p:audio></p:subTnLst>""";

    private static void SetAfterColorMap(XElement slide, params object[] content)
    {
        slide.Elements().Where(static e => e.Name == P + "transition" || e.Name == P + "timing" || e.Name == Mc + "AlternateContent").Remove();
        slide.Element(P + "clrMapOvr")!.AddAfterSelf(content);
    }

    private static XElement Timing(string extra = "")
    {
        var xml = PowerPointTiming.Replace("<p:timing>", $"<p:timing xmlns:p=\"{P}\" xmlns:r=\"{R}\">");
        var first = xml.IndexOf("</p:childTnLst></p:cTn></p:par>", StringComparison.Ordinal);
        return XElement.Parse(xml.Insert(first + "</p:childTnLst>".Length, extra));
    }

    // Slide 1: two animated boxes, the first effect with a sound, a transition and a colour map of its own.
    private async Task<byte[]> CopyDeckAsync(XElement transition) => Edit(
        await DeckAsync(
            $"""<x xmlns:p="{P}" xmlns:a="{A}">{Box(100, "One")}{Box(101, "Two")}</x>""",
            ("rId5", "audio", "../media/audio1.wav", Sound)
        ),
        (PptxTestConstants.Slide1Part, root =>
        {
            root.Element(P + "clrMapOvr")!.ReplaceNodes(
                XElement.Parse($"""<a:overrideClrMapping xmlns:a="{A}" bg1="dk1" tx1="lt1" bg2="dk2" tx2="lt2" accent1="accent1" accent2="accent2" accent3="accent3" accent4="accent4" accent5="accent5" accent6="accent6" hlink="hlink" folHlink="folHlink"/>""")
            );
            SetAfterColorMap(root, transition, Timing(EffectSound));
        })
    );

    private static void AddCopiedContent(PresentationDocument doc)
    {
        var author = doc.CommentAuthors.Add("Ann Author", "AA");
        _ = doc.Slides[0].AddComment("Look here", new SlidePosition(Inch, Inch), author);
        _ = doc.Slides[0].Animations.AddInteractiveSequence(100).Sequence.AddEffect(101);
    }

    private static void ShouldBeACopy(Slide copy, Slide source)
    {
        copy.GetComments().Select(static c => (c.Author.Name, c.Author.Initials, c.Text, c.Position.X, c.CreatedAt))
            .ShouldBe(source.GetComments().Select(static c => (c.Author.Name, c.Author.Initials, c.Text, c.Position.X, c.CreatedAt)));
        Sequence(copy.Animations.MainSequence).ShouldBe(Sequence(source.Animations.MainSequence));
        var interactive = copy.Animations.InteractiveSequences.ShouldHaveSingleItem();
        interactive.TriggerShapeId.ShouldBe(100u);
        Sequence(interactive.Sequence).ShouldBe(Sequence(source.Animations.InteractiveSequences[0].Sequence));
        (copy.Transition.Effect, copy.Transition.DurationSeconds, copy.Transition.AutoAdvanceSeconds)
            .ShouldBe((source.Transition.Effect, source.Transition.DurationSeconds, source.Transition.AutoAdvanceSeconds));

        static IEnumerable<(uint, AnimationPreset, EffectCategory, EffectTrigger)> Sequence(AnimationSequence sequence) =>
            sequence.Effects.Select(static e => (e.TargetShapeId, e.Preset, e.Category, e.Trigger));
    }

    // What the saved slide has: the loaded transition and effect sound, which refer to the sound, and the colour map.
    private static void ShouldHaveCopiedXml(byte[] deck, int index)
    {
        using var package = Sdk.Open(new MemoryStream(deck), false);
        var (part, xml) = Slide(package, index);

        xml.Descendants(A + "overrideClrMapping").ShouldHaveSingleItem();
        var transitions = xml.Elements(Mc + "AlternateContent").ShouldHaveSingleItem();
        transitions.Descendants(P14 + "ripple").ShouldHaveSingleItem();
        var timing = xml.Element(P + "timing")!;
        var sound = timing.Descendants(P + "sndTgt").ShouldHaveSingleItem();
        foreach (var id in transitions.Descendants(P + "snd").Append(sound).Select(static e => (string)e.Attribute(R + "embed")!))
        {
            using var stream = part.DataPartReferenceRelationships.Single(r => r.Id == id).DataPart.GetStream();
            using var data = new MemoryStream();
            stream.CopyTo(data);
            data.ToArray().ShouldBe(Sound);
        }

        timing.Descendants(P + "cTn").Count(static e => e.Attribute("presetID") != null).ShouldBe(4);
        _ = part.SlideCommentsPart.ShouldNotBeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Clone_CopiesTransitionAnimationsCommentsAndColorMap(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await CopyDeckAsync(XElement.Parse(NewerTransition)), openXmlEngine);
        AddCopiedContent(doc);

        var appended = doc.Slides.AddClone(doc.Slides[0]);
        var inserted = doc.Slides.InsertClone(1, doc.Slides[0]);

        _ = await SaveAsync(doc, openXmlEngine);
        var bytes = await SaveAsync(doc, openXmlEngine);
        foreach (var copy in (Slide[])[appended, inserted])
        {
            ShouldBeACopy(copy, doc.Slides[0]);
            ShouldHaveCopiedXml(bytes, copy.SlideNumber - 1);
        }

        // Each comment has a number of its own.
        using var package = Sdk.Open(new MemoryStream(bytes), false);
        Enumerable.Range(0, doc.Slides.Count)
            .Select(i => Slide(package, i).Part.SlideCommentsPart)
            .OfType<SlideCommentsPart>()
            .SelectMany(static part => Xml(part).Elements())
            .Select(static comment => ((string?)comment.Attribute("authorId"), (string?)comment.Attribute("idx")))
            .ShouldBeUnique();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task CopyIntoAnotherDeck_CopiesTransitionAnimationsCommentsAndColorMap(bool openXmlEngine, bool merge)
    {
        await using var source = await LoadAsync(await CopyDeckAsync(XElement.Parse(NewerTransition)));
        AddCopiedContent(source);
        await using var target = await LoadAsync(await SampleAsync(PptxTestConstants.ShapesDeck), openXmlEngine);
        _ = target.CommentAuthors.Add("Bob");

        var copy = merge ? target.MergeSlidesFrom(source)[0] : target.Slides.AddClone(source.Slides[0]);

        var bytes = await SaveAsync(target, openXmlEngine);
        ShouldBeACopy(copy, source.Slides[0]);
        ShouldHaveCopiedXml(bytes, copy.SlideNumber - 1);
        target.CommentAuthors.Select(static a => a.Name).ShouldBe(["Bob", "Ann Author"]);
    }

    [Fact]
    public async Task Clone_HasAnimationsAndTransitionOfItsOwn()
    {
        await using var doc = await LoadAsync(await CopyDeckAsync(XElement.Parse($"""<p:transition xmlns:p="{P}" spd="slow"><p:wipe dir="r"/></p:transition>""")));
        var source = doc.Slides[0];
        var copy = doc.Slides.AddClone(source);
        copy.Transition.Effect.ShouldBe(TransitionEffect.WipeRight);

        copy.Transition.Effect = TransitionEffect.Fade;
        copy.Animations.MainSequence.Effects[0].Timing.DelaySeconds = 1;
        copy.Animations.MainSequence.Remove(copy.Animations.MainSequence.Effects[1]);

        source.Transition.Effect.ShouldBe(TransitionEffect.WipeRight);
        source.Animations.MainSequence.Effects.Count.ShouldBe(3);
        source.Animations.MainSequence.Effects[0].Timing.DelaySeconds.ShouldBe(0);
    }

    // Alternate content is not read into the model, so it is saved as it was loaded.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TransitionAndTimingInAlternateContent_AreKept(bool openXmlEngine)
    {
        var timing = new XElement(
            Mc + "AlternateContent",
            new XElement(Mc + "Choice", new XAttribute(XNamespace.Xmlns + "p14", P14.NamespaceName), new XAttribute("Requires", "p14"), Timing()),
            new XElement(Mc + "Fallback", Timing())
        );
        // PowerPoint declares the prefix on the choice; others do it on the root.
        var deck = Edit(
            await CopyDeckAsync(XElement.Parse(NewerTransition)),
            (PptxTestConstants.Slide1Part, root =>
            {
                root.SetAttributeValue(XNamespace.Xmlns + "p14", P14.NamespaceName);
                SetAfterColorMap(root, XElement.Parse(NewerTransition), timing);
                foreach (var choice in root.Descendants(Mc + "Choice"))
                    choice.Attribute(XNamespace.Xmlns + "p14")!.Remove();
            })
        );
        await using var doc = await LoadAsync(deck, openXmlEngine);
        doc.Slides[0].Name = "edited";

        _ = await SaveAsync(doc, openXmlEngine);
        using var package = Sdk.Open(new MemoryStream(await SaveAsync(doc, openXmlEngine)), false);

        var xml = Slide(package, 0).Xml;
        var content = xml.Elements(Mc + "AlternateContent").ToList();
        content.Count.ShouldBe(2);
        content[0].Descendants(P14 + "ripple").ShouldHaveSingleItem();
        content[1].Descendants(P + "timing").Count().ShouldBe(2);
        foreach (var choice in content.Elements(Mc + "Choice"))
            choice.GetNamespaceOfPrefix("p14").ShouldBe(P14);
    }

    // Timing in alternate content is not in the model; the effects of the other shapes stay.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TimingInAlternateContent_OfARemovedShape_IsNotSaved_AndTheOthersStay(bool openXmlEngine)
    {
        var timing = new XElement(
            Mc + "AlternateContent",
            new XElement(Mc + "Choice", new XAttribute(XNamespace.Xmlns + "p14", P14.NamespaceName), new XAttribute("Requires", "p14"), Timing()),
            new XElement(Mc + "Fallback", Timing())
        );
        var deck = Edit(await CopyDeckAsync(XElement.Parse(NewerTransition)), (PptxTestConstants.Slide1Part, root => SetAfterColorMap(root, timing)));
        await using var doc = await LoadAsync(deck, openXmlEngine);
        var shapes = doc.Slides[0].Shapes;
        shapes.Remove(shapes.Single(static s => s.Name == "One"));

        using var package = Sdk.Open(new MemoryStream(await SaveAsync(doc, openXmlEngine)), false);

        var branches = Slide(package, 0).Xml.Elements(Mc + "AlternateContent").Single(static e => e.Descendants(P + "timing").Any()).Elements().ToList();
        branches.Count.ShouldBe(2);
        foreach (var targets in branches.Select(static branch => branch.Descendants(P + "spTgt").Select(static e => (string?)e.Attribute("spid")).ToList()))
        {
            targets.ShouldNotBeEmpty();
            targets.ShouldAllBe(static id => id == "101");
        }
    }

    // ── Media ─────────────────────────────────────────────────────────────────

    private static string MediaPicture() =>
        $"""
         <p:pic><p:nvPicPr><p:cNvPr id="102" name="Media"><a:hlinkClick r:id="" action="ppaction://media"/></p:cNvPr><p:cNvPicPr/>
           <p:nvPr><a:audioFile r:link="rId6"/><p:extLst><p:ext uri="{"{DAA4B4D4-6D71-4841-9C94-3DE7FCFB9230}"}"><p14:media xmlns:p14="{P14}" r:embed="rId7"/></p:ext></p:extLst></p:nvPr></p:nvPicPr>
           <p:blipFill><a:blip r:embed="rId4"/><a:stretch><a:fillRect/></a:stretch></p:blipFill>
           <p:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="900" cy="900"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom></p:spPr></p:pic>
         """;

    // A picture that plays a sound, alone and in a group, and the same sound as that of the transition.
    private static async Task<byte[]> MediaDeckAsync() => Edit(
        await DeckAsync(
        $"""
         <x xmlns:p="{P}" xmlns:a="{A}" xmlns:r="{R}">{MediaPicture()}
           <p:grpSp><p:nvGrpSpPr><p:cNvPr id="103" name="Group"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr/>{MediaPicture().Replace("id=\"102\"", "id=\"104\"")}</p:grpSp>
         </x>
         """,
        ("rId4", "image", "../media/preview.png", Preview),
        ("rId6", "audio", "../media/media1.wav", Sound),
        ("rId7", MediaRelationship, "../media/media1.wav", null),
        ("rId8", "audio", "../media/audio1.wav", Sound)
    ),
        (PptxTestConstants.Slide1Part, static root => SetAfterColorMap(
            root,
            XElement.Parse($"""<p:transition xmlns:p="{P}" xmlns:r="{R}"><p:fade/><p:sndAc><p:stSnd><p:snd r:embed="rId8" name="beep.wav"/></p:stSnd></p:sndAc></p:transition>""")
        ))
    );

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MediaOfAPicture_SurvivesASaveAndACopy(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await MediaDeckAsync(), openXmlEngine);
        _ = doc.Slides.AddClone(doc.Slides[0]);
        await using var other = await LoadAsync(await SampleAsync(PptxTestConstants.ShapesDeck), openXmlEngine);
        var merged = other.Slides.AddClone(doc.Slides[0]);

        _ = await SaveAsync(doc, openXmlEngine);
        foreach (var (bytes, index) in ((byte[], int)[])
                 [
                     (await SaveAsync(doc, openXmlEngine), 0),
                     (await SaveAsync(doc, openXmlEngine), doc.Slides.Count - 1),
                     (await SaveAsync(other, openXmlEngine), merged.SlideNumber - 1)
                 ])
        {
            using var package = Sdk.Open(new MemoryStream(bytes), false);
            var (part, xml) = Slide(package, index);
            var ids = xml.Descendants(A + "audioFile").Select(static e => (string)e.Attribute(R + "link")!)
                .Concat(xml.Descendants(P14 + "media").Select(static e => (string)e.Attribute(R + "embed")!))
                .ToList();
            ids.Count.ShouldBe(4);
            foreach (var id in ids)
                part.DataPartReferenceRelationships.Select(static r => r.Id).ShouldContain(id);
            // PowerPoint does not open a file whose effect sound and played media are one part.
            var media = part.DataPartReferenceRelationships.Where(r => ids.Contains(r.Id)).Select(static r => r.DataPart.Uri).Distinct().ShouldHaveSingleItem();
            var effect = (string)xml.Descendants(P + "snd").ShouldHaveSingleItem().Attribute(R + "embed")!;
            part.DataPartReferenceRelationships.Single(r => r.Id == effect).DataPart.Uri.ShouldNotBe(media);
        }
    }

    // PowerPoint does not open a file whose timing plays a shape that is not there.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemovedMediaShape_IsNotPlayed(bool openXmlEngine)
    {
        var timing =
            $"""<p:timing xmlns:p="{P}"><p:tnLst><p:par><p:cTn id="1" dur="indefinite" restart="never" nodeType="tmRoot"><p:childTnLst><p:audio><p:cMediaNode vol="80000"><p:cTn id="2" fill="hold" display="0"/><p:tgtEl><p:spTgt spid="102"/></p:tgtEl></p:cMediaNode></p:audio></p:childTnLst></p:cTn></p:par></p:tnLst></p:timing>""";
        var deck = Edit(await MediaDeckAsync(), (PptxTestConstants.Slide1Part, root => root.Element(P + "transition")!.AddAfterSelf(XElement.Parse(timing))));
        await using var doc = await LoadAsync(deck, openXmlEngine);
        var shapes = doc.Slides[0].Shapes;
        shapes.Remove(shapes.Single(static s => s.ShapeId == 102));

        using var package = Sdk.Open(new MemoryStream(await SaveAsync(doc, openXmlEngine)), false);

        Slide(package, 0).Xml.Descendants(P + "spTgt").ShouldBeEmpty();
    }

    // ── Parts of the presentation ─────────────────────────────────────────────

    private const string ColorMap =
        """bg1="lt1" tx1="dk1" bg2="lt2" tx2="dk2" accent1="accent1" accent2="accent2" accent3="accent3" accent4="accent4" accent5="accent5" accent6="accent6" hlink="hlink" folHlink="folHlink" """;

    private async Task<byte[]> HandoutDeckAsync()
    {
        using var ms = new MemoryStream();
        ms.Write(await SampleAsync());
        using (var package = Sdk.Open(ms, true))
        {
            var presentation = package.PresentationPart!;
            var handout = presentation.AddNewPart<HandoutMasterPart>("rId50");
            Feed(
                handout,
                Encoding.UTF8.GetBytes(
                    $"""<p:handoutMaster xmlns:p="{P}" xmlns:a="{A}"><p:cSld><p:spTree><p:nvGrpSpPr><p:cNvPr id="1" name=""/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr/>{Box(2, "HandoutText")}</p:spTree></p:cSld><p:clrMap {ColorMap}/></p:handoutMaster>"""
                )
            );
            Feed(handout.AddNewPart<ThemePart>(), Data(presentation.SlideMasterParts.First().ThemePart!));
        }

        return Edit(
            ms.ToArray(),
            (PptxTestConstants.PresentationPart, static root => root.Element(P + "sldIdLst")!.AddBeforeSelf(
                new XElement(P + "handoutMasterIdLst", new XElement(P + "handoutMasterId", new XAttribute(R + "id", "rId50")))
            ))
        );

        static void Feed(OpenXmlPart part, byte[] data)
        {
            using var stream = new MemoryStream(data);
            part.FeedData(stream);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HandoutMaster_IsKept(bool openXmlEngine)
    {
        await using var doc = await LoadAsync(await HandoutDeckAsync(), openXmlEngine);

        _ = await SaveAsync(doc, openXmlEngine);
        using var package = Sdk.Open(new MemoryStream(await SaveAsync(doc, openXmlEngine)), false);

        var handout = package.PresentationPart!.HandoutMasterPart.ShouldNotBeNull();
        Xml(handout).Descendants(P + "cNvPr").Select(static e => (string?)e.Attribute("name")).ShouldContain("HandoutText");
        _ = handout.ThemePart.ShouldNotBeNull();
        var id = (string?)Xml(package.PresentationPart).Descendants(P + "handoutMasterId").ShouldHaveSingleItem().Attribute(R + "id");
        package.PresentationPart.GetIdOfPart(handout).ShouldBe(id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OtherPresentationProperties_AreKept(bool openXmlEngine)
    {
        var deck = Edit(
            await SampleAsync(),
            ("ppt/presProps.xml", static root => root.ReplaceNodes(
                XElement.Parse(
                    $"""
                     <x xmlns:p="{P}" xmlns:a="{A}" xmlns:p14="{P14}">
                       <p:showPr showNarration="1"><p:present/><p:sldAll/><p:extLst><p:ext uri="show"><p14:showMediaCtrls val="1"/></p:ext></p:extLst></p:showPr>
                       <p:clrMru><a:srgbClr val="CC6633"/></p:clrMru>
                       <p:extLst><p:ext uri="other"><p14:defaultImageDpi val="220"/></p:ext></p:extLst>
                     </x>
                     """
                ).Elements()
            ))
        );
        await using var doc = await LoadAsync(deck, openXmlEngine);
        Properties(await SaveAsync(doc, openXmlEngine)).Descendants().Select(static e => e.Name.LocalName)
            .ShouldBe(["showPr", "present", "sldAll", "extLst", "ext", "showMediaCtrls", "clrMru", "srgbClr", "extLst", "ext", "defaultImageDpi"]);

        doc.SlideShow.Loop = true;
        doc.Protection.ReadOnlyRecommended = true;
        _ = await SaveAsync(doc, openXmlEngine);
        var edited = Properties(await SaveAsync(doc, openXmlEngine));

        ((string?)edited.Element(P + "showPr")!.Attribute("loop")).ShouldBe("1");
        edited.Descendants(P14 + "showMediaCtrls").ShouldHaveSingleItem();
        edited.Descendants(P14 + "defaultImageDpi").ShouldHaveSingleItem();
        _ = edited.Element(P + "clrMru").ShouldNotBeNull();
        await using var again = await LoadAsync(await SaveAsync(doc, openXmlEngine));
        again.Protection.ReadOnlyRecommended.ShouldBeTrue();
        again.SlideShow.Loop.ShouldBeTrue();

        static XElement Properties(byte[] bytes)
        {
            using var package = Sdk.Open(new MemoryStream(bytes), false);
            return Xml(package.PresentationPart!.PresentationPropertiesPart!);
        }
    }

    // ── Files of earlier versions ─────────────────────────────────────────────

    // saltValue and hashValue with an algorithm id, and the iteration number before the hash.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriteProtectionOfAnEarlierVersion_IsReadAndKept(bool openXmlEngine)
    {
        var salt = new byte[16];
        new Random(1).NextBytes(salt);
        var hash = SHA512.HashData([.. salt, .. Encoding.Unicode.GetBytes("secret")]);
        var buffer = new byte[hash.Length + 4];
        for (var i = 0; i < 100_000; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(buffer, i);
            hash.CopyTo(buffer, 4);
            hash = SHA512.HashData(buffer);
        }

        var verifier = new XElement(
            P + "modifyVerifier",
            new XAttribute("cryptProviderType", "rsaAES"),
            new XAttribute("cryptAlgorithmClass", "hash"),
            new XAttribute("cryptAlgorithmType", "typeAny"),
            new XAttribute("cryptAlgorithmSid", "14"),
            new XAttribute("spinCount", 100_000),
            new XAttribute("saltValue", Convert.ToBase64String(salt)),
            new XAttribute("hashValue", Convert.ToBase64String(hash))
        );
        var deck = Edit(await SampleAsync(), (PptxTestConstants.PresentationPart, root => root.Add(verifier)));
        await using var doc = await LoadAsync(deck, openXmlEngine);

        doc.Protection.CheckWriteProtection("secret").ShouldBeTrue();
        doc.Protection.CheckWriteProtection("wrong").ShouldBeFalse();
    }
}
