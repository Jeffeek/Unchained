using System.Xml.Linq;
using Unchained.Pptx.Animations;
using Unchained.Pptx.Core.Xml;

namespace Unchained.Pptx.Writing;

/// <summary>
///     Serializes a <see cref="SlideTransition" /> into a <c>&lt;p:transition&gt;</c> element.
///     Returns <see langword="null" /> when the transition has no effect and no timing overrides
///     (nothing needs to be written).
/// </summary>
internal static class TransitionWriter
{
    private const int FastMilliseconds = 500;
    private const int MediumMilliseconds = 750;

    /// <summary>
    ///     Writes the transition model to XML. Returns <see langword="null" /> if the transition
    ///     does not need a <c>&lt;p:transition&gt;</c> element (no effect, default click-advance,
    ///     no auto-advance timer). As PowerPoint does, a duration that <c>spd</c> cannot say and a newer effect are
    ///     written in alternate content, with a fallback for older readers.
    /// </summary>
    /// <param name="transition">The transition to write.</param>
    /// <param name="loaded">
    ///     The element the effect was read from; its effect and sound are written again, as the model may not know them.
    /// </param>
    public static XElement? Write(SlideTransition transition, XElement? loaded = null)
    {
        // No element needed if everything is default / no effect configured
        if (transition is { Effect: TransitionEffect.None, AdvanceOnClick: true, AutoAdvanceSeconds: null })
            return null;

        var pml = PmlNames.Pml;
        var mc = PmlNames.MarkupCompatibility;
        var effect = WriteEffectElement(transition.Effect, pml);
        var isMorph = transition.Effect == TransitionEffect.Morph;
        var requires = isMorph ? "p159" : null;
        IEnumerable<XElement?> content = [effect];
        IEnumerable<XElement?> fallback = [isMorph ? new XElement(PmlNames.FadeTransition) : effect];
        var loadedChoice = loaded?.Element(PmlNames.AlternateContentChoice);
        if (loaded != null)
        {
            // As the parser reads it: the first transition in alternate content, or the element itself.
            var choice = loaded.Elements().Elements(PmlNames.Transition).FirstOrDefault() ?? loaded;
            content = choice.Elements();
            fallback = loaded.Element(PmlNames.AlternateContentFallback)?.Element(PmlNames.Transition)?.Elements() ?? content;
            requires = (string?)loadedChoice?.Attribute("Requires");
        }

        // Duration in milliseconds; 0 leaves it to the presenting application.
        var durMs = (int)(transition.DurationSeconds * 1000);
        var speed = durMs switch
        {
            <= 0 => null,
            <= FastMilliseconds => "fast",
            <= MediumMilliseconds => "med",
            _ => "slow"
        };
        var isSpeed = durMs is <= 0 or FastMilliseconds or MediumMilliseconds;
        if (requires == null && isSpeed)
            return Element(content, false);

        requires ??= "p14";
        var choiceElement = new XElement(
            PmlNames.AlternateContentChoice,
            new XAttribute(XNamespace.Xmlns + "p14", PmlNames.PowerPoint2010.NamespaceName)
        );
        foreach (var prefix in requires.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(static prefix => prefix != "p14"))
        {
            if ((loadedChoice?.GetNamespaceOfPrefix(prefix) ?? (prefix == "p159" ? PmlNames.PowerPoint2015 : null)) is { } required)
                choiceElement.Add(new XAttribute(XNamespace.Xmlns + prefix, required.NamespaceName));
        }

        choiceElement.Add(new XAttribute("Requires", requires), Element(content, !isSpeed));
        return new XElement(
            PmlNames.AlternateContent,
            new XAttribute(XNamespace.Xmlns + "mc", mc.NamespaceName),
            choiceElement,
            new XElement(PmlNames.AlternateContentFallback, Element(fallback, false))
        );

        XElement Element(IEnumerable<XElement?> children, bool withDuration) =>
            new(
                PmlNames.Transition,
                speed == null ? null : new XAttribute("spd", speed),
                withDuration ? new XAttribute(PmlNames.PowerPoint2010 + PmlNames.AttributeDuration, durMs) : null,
                new XAttribute("advClick", transition.AdvanceOnClick ? "1" : "0"),
                transition.AutoAdvanceSeconds is { } seconds ? new XAttribute("advTm", (int)(seconds * 1000)) : null,
                children
            );
    }

    private static XElement? WriteEffectElement(TransitionEffect effect, XNamespace pml) =>
        effect switch
        {
            TransitionEffect.None => null,
            TransitionEffect.Cut => new XElement(pml + "cut"),
            TransitionEffect.Fade => new XElement(PmlNames.FadeTransition),
            TransitionEffect.Circle => new XElement(pml + "circle"),
            TransitionEffect.Wedge => new XElement(pml + "wedge"),
            TransitionEffect.Wheel => new XElement(pml + "wheel"),
            TransitionEffect.Random => new XElement(pml + "random"),
            TransitionEffect.Newsflash => new XElement(pml + "newsflash"),
            TransitionEffect.Morph => new XElement(PmlNames.PowerPoint2015 + "morph", new XAttribute("option", "byObject")),

            TransitionEffect.PushLeft => new XElement(PmlNames.PushTransition, new XAttribute(PmlNames.AttributeDirection, "l")),
            TransitionEffect.PushRight => new XElement(PmlNames.PushTransition, new XAttribute(PmlNames.AttributeDirection, "r")),
            TransitionEffect.PushUp => new XElement(PmlNames.PushTransition, new XAttribute(PmlNames.AttributeDirection, "u")),
            TransitionEffect.PushDown => new XElement(PmlNames.PushTransition, new XAttribute(PmlNames.AttributeDirection, "d")),

            TransitionEffect.WipeLeft => new XElement(PmlNames.WipeTransition, new XAttribute(PmlNames.AttributeDirection, "l")),
            TransitionEffect.WipeRight => new XElement(PmlNames.WipeTransition, new XAttribute(PmlNames.AttributeDirection, "r")),
            TransitionEffect.WipeUp => new XElement(PmlNames.WipeTransition, new XAttribute(PmlNames.AttributeDirection, "u")),
            TransitionEffect.WipeDown => new XElement(PmlNames.WipeTransition, new XAttribute(PmlNames.AttributeDirection, "d")),

            TransitionEffect.CoverLeft => new XElement(PmlNames.CoverTransition, new XAttribute(PmlNames.AttributeDirection, "l")),
            TransitionEffect.CoverRight => new XElement(PmlNames.CoverTransition, new XAttribute(PmlNames.AttributeDirection, "r")),
            TransitionEffect.CoverUp => new XElement(PmlNames.CoverTransition, new XAttribute(PmlNames.AttributeDirection, "u")),
            TransitionEffect.CoverDown => new XElement(PmlNames.CoverTransition, new XAttribute(PmlNames.AttributeDirection, "d")),

            TransitionEffect.UncoverLeft => new XElement(PmlNames.PullTransition, new XAttribute(PmlNames.AttributeDirection, "l")),
            TransitionEffect.UncoverRight => new XElement(PmlNames.PullTransition, new XAttribute(PmlNames.AttributeDirection, "r")),
            TransitionEffect.UncoverUp => new XElement(PmlNames.PullTransition, new XAttribute(PmlNames.AttributeDirection, "u")),
            TransitionEffect.UncoverDown => new XElement(PmlNames.PullTransition, new XAttribute(PmlNames.AttributeDirection, "d")),

            TransitionEffect.ZoomIn => new XElement(PmlNames.ZoomTransition, new XAttribute(PmlNames.AttributeDirection, TransitionStrings.ZoomDirIn)),
            TransitionEffect.ZoomOut => new XElement(PmlNames.ZoomTransition, new XAttribute(PmlNames.AttributeDirection, TransitionStrings.ZoomDirOut)),

            TransitionEffect.BlindsHorizontal => new XElement(PmlNames.BlindsTransition, new XAttribute(PmlNames.AttributeDirection, TransitionStrings.DirHorz)),
            TransitionEffect.BlindsVertical => new XElement(PmlNames.BlindsTransition, new XAttribute(PmlNames.AttributeDirection, TransitionStrings.DirVert)),

            TransitionEffect.CheckerHorizontal => new XElement(PmlNames.CheckerTransition, new XAttribute(PmlNames.AttributeDirection, TransitionStrings.DirHorz)),
            TransitionEffect.CheckerVertical => new XElement(PmlNames.CheckerTransition, new XAttribute(PmlNames.AttributeDirection, TransitionStrings.DirVert)),

            TransitionEffect.CombHorizontal => new XElement(PmlNames.CombTransition, new XAttribute(PmlNames.AttributeDirection, TransitionStrings.DirHorz)),
            TransitionEffect.CombVertical => new XElement(PmlNames.CombTransition, new XAttribute(PmlNames.AttributeDirection, TransitionStrings.DirVert)),

            _ => null
        };
}
