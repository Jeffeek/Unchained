using System.Globalization;
using System.Xml.Linq;
using Unchained.Ooxml;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Animations;
using Unchained.Pptx.Core.Xml;
using Unchained.Pptx.Parsing;

namespace Unchained.Pptx.Writing;

/// <summary>
///     Serializes an <see cref="AnimationTimeline" /> into a <c>&lt;p:timing&gt;</c> element.
///     Uses the standard OOXML click-group nesting required by PowerPoint.
/// </summary>
internal static class AnimationWriter
{
    private static readonly XNamespace Pml = PmlNames.Pml;

    /// <summary>
    ///     Writes the animation timeline to XML. Returns <see langword="null" /> when there are no
    ///     animations and no element needs to be written. Effects of shapes that are not in
    ///     <paramref name="shapeIds" /> are left out, when it is given.
    /// </summary>
    public static XElement? Write(AnimationTimeline timeline, IReadOnlySet<uint>? shapeIds = null)
    {
        var main = Present(timeline.MainSequence.Effects);
        var interactive = timeline.InteractiveSequences
            .Where(sequence => shapeIds?.Contains(sequence.TriggerShapeId) != false)
            .Select(sequence => (sequence.TriggerShapeId, Effects: Present(sequence.Sequence.Effects)))
            .Where(static sequence => sequence.Effects.Count > 0)
            .ToList();

        // Video and audio playback is not in the model. That of a removed shape goes with it.
        var loaded = timeline.Source;
        var media = loaded?.Element(Pml + "tnLst")?.Element(Pml + "par")?.Element(PmlNames.AnimationContainer)?.Element(Pml + "childTnLst")
            ?.Elements().Where(e => e.Name != Pml + "seq" && e.Descendants(Pml + "spTgt").All(IsPresent)).ToList() ?? [];
        if (main.Count == 0 && interactive.Count == 0 && media.Count == 0)
            return null;

        var all = main.Concat(interactive.SelectMany(static sequence => sequence.Effects)).ToList();
        var groupIds = GroupIds(all);
        var ids = new IdCounter();

        var rootCtn = new XElement(
            PmlNames.AnimationContainer,
            new XAttribute("id", ids.Next()),
            new XAttribute(PmlNames.AttributeDuration, AnimationStrings.RepeatIndefinite),
            new XAttribute("restart", "whenNotActive"),
            new XAttribute("nodeType", "tmRoot")
        );
        var rootChildren = new XElement(Pml + "childTnLst");
        rootCtn.Add(rootChildren);

        if (main.Count > 0)
            rootChildren.Add(WriteMainSeq(main, groupIds, ids));
        foreach (var (trigger, effects) in interactive)
            rootChildren.Add(WriteInteractiveSeq(trigger, effects, groupIds, ids));
        foreach (var node in media)
            rootChildren.Add(Renumbered(node, ids));

        var builds = WriteBuildList(loaded?.Element(Pml + "bldLst"), all, groupIds);
        return new XElement(
            PmlNames.Timing,
            new XElement(Pml + "tnLst", new XElement(Pml + "par", rootCtn)),
            builds.HasElements ? builds : null
        );

        bool IsPresent(XElement target) => shapeIds == null || (uint.TryParse((string?)target.Attribute("spid"), out var id) && shapeIds.Contains(id));

        List<AnimationEffect> Present(IEnumerable<AnimationEffect> effects) =>
            [.. effects.Where(effect => shapeIds?.Contains(effect.TargetShapeId) != false)];
    }

    // The group a shape builds in (grpId), which tells its effects apart. A loaded effect keeps its own, or none
    // when it has none, as for media playback.
    private static Dictionary<AnimationEffect, int?> GroupIds(List<AnimationEffect> effects)
    {
        var result = new Dictionary<AnimationEffect, int?>(ReferenceEqualityComparer.Instance);
        var used = new HashSet<(uint, int)>();
        foreach (var effect in effects)
        {
            if (LoadedAs(effect) == null)
                continue;

            var id = (int?)effect.Source!.Element(PmlNames.AnimationContainer)!.Attribute("grpId");
            result[effect] = id;
            if (id is { } group)
                _ = used.Add((effect.TargetShapeId, group));
        }

        foreach (var effect in effects.Where(effect => !result.ContainsKey(effect)))
        {
            var id = 0;
            while (!used.Add((effect.TargetShapeId, id)))
                id++;
            result[effect] = id;
        }

        return result;
    }

    // The effect as its source loads, while it has the same shape and preset: the source, with what it does, stays then.
    private static AnimationEffect? LoadedAs(AnimationEffect effect) =>
        effect.Source is { } source
        && AnimationParser.ParseEffect(source) is { } loaded
        && (loaded.TargetShapeId, loaded.Preset, loaded.Category) == (effect.TargetShapeId, effect.Preset, effect.Category)
            ? loaded
            : null;

    // Writes the edited timing values into a loaded effect.
    private static void Retime(XElement ctn, EffectTiming loaded, EffectTiming timing)
    {
        if (timing.DelaySeconds != loaded.DelaySeconds)
            ctn.Element(Pml + "stCondLst")?.Element(Pml + "cond")?.SetAttributeValue(PmlNames.AttributeDelay, (int)(timing.DelaySeconds * 1000));
        SetSpeed(ctn, timing, loaded);
        if (timing.DurationSeconds == loaded.DurationSeconds)
            return;

        // PowerPoint states the duration on the behaviors, which can start one after another; setting the visibility
        // takes none of it.
        var behaviors = ctn.Descendants(PmlNames.AnimationContainer)
            .Where(static e => e.Parent?.Name == Pml + "cBhvr" && e.Parent.Parent?.Name != Pml + "set")
            .ToList();
        var ratio = timing.DurationSeconds / loaded.DurationSeconds;
        foreach (var behavior in behaviors)
        {
            Scale(behavior.Attribute(PmlNames.AttributeDuration));
            Scale(behavior.Element(Pml + "stCondLst")?.Element(Pml + "cond")?.Attribute(PmlNames.AttributeDelay));
        }

        if (ctn.Attribute(PmlNames.AttributeDuration) != null || behaviors.Count == 0)
            ctn.SetAttributeValue(PmlNames.AttributeDuration, Math.Max(1, (int)(timing.DurationSeconds * 1000)));
        return;

        void Scale(XAttribute? attribute)
        {
            if (int.TryParse(attribute?.Value, out var value))
                attribute!.Value = ((int)Math.Round(value * ratio)).ToString(CultureInfo.InvariantCulture);
        }
    }

    // Acceleration / deceleration (ease-in / ease-out, as 1000ths of a percent), auto-reverse and repeat count.
    // Of a loaded effect only the edited values are written.
    private static void SetSpeed(XElement ctn, EffectTiming timing, EffectTiming? loaded = null)
    {
        if (timing.AccelerationPercent != loaded?.AccelerationPercent)
            ctn.SetAttributeValue("accel", timing.AccelerationPercent > 0 ? (int?)Math.Round(timing.AccelerationPercent * OoxmlScaling.PercentScale) : null);
        if (timing.DecelerationPercent != loaded?.DecelerationPercent)
            ctn.SetAttributeValue("decel", timing.DecelerationPercent > 0 ? (int?)Math.Round(timing.DecelerationPercent * OoxmlScaling.PercentScale) : null);
        if (timing.AutoReverse != loaded?.AutoReverse)
            ctn.SetAttributeValue("autoRev", timing.AutoReverse ? "1" : null);
        if (timing.RepeatCount == loaded?.RepeatCount)
            return;

        ctn.SetAttributeValue(
            "repeatCount",
            timing.RepeatCount switch
            {
                0 => null,
                < 0 => AnimationStrings.RepeatIndefinite,
                _ => (timing.RepeatCount * 1000).ToString(CultureInfo.InvariantCulture)
            }
        );
    }

    // ── Main sequence ─────────────────────────────────────────────────────────

    private static XElement WriteMainSeq(List<AnimationEffect> effects, Dictionary<AnimationEffect, int?> groupIds, IdCounter ids)
    {
        var id = ids.Next();
        var seqChildren = new XElement(Pml + "childTnLst");
        var seqCtn = new XElement(
            PmlNames.AnimationContainer,
            new XAttribute("id", id),
            new XAttribute(PmlNames.AttributeDuration, AnimationStrings.RepeatIndefinite),
            new XAttribute("nodeType", "mainSeq"),
            seqChildren
        );

        WriteClickGroups(effects, seqChildren, groupIds, ids, id);

        return new XElement(
            Pml + "seq",
            new XAttribute("concurrent", "1"),
            new XAttribute("nextAc", "seek"),
            seqCtn,
            SlideCondition("prevCondLst", "onPrev"),
            SlideCondition("nextCondLst", "onNext")
        );

        static XElement SlideCondition(string list, string evt) =>
            new(
                Pml + list,
                new XElement(
                    Pml + "cond",
                    new XAttribute("evt", evt),
                    new XAttribute(PmlNames.AttributeDelay, "0"),
                    new XElement(Pml + "tgtEl", new XElement(Pml + "sldTgt"))
                )
            );
    }

    // A click starts a group; a group has a step for each effect that waits for the ones before it.
    // mainSequenceId is null for an interactive sequence, whose click on the shape starts the first group.
    private static void WriteClickGroups(
        List<AnimationEffect> effects,
        XContainer parent,
        Dictionary<AnimationEffect, int?> groupIds,
        IdCounter ids,
        int? mainSequenceId
    )
    {
        for (var next = 0; next < effects.Count;)
        {
            var isFirstGroup = next == 0;
            var startsOnClick = effects[next].Trigger == EffectTrigger.OnClick;
            var condition = mainSequenceId == null && isFirstGroup
                ? Condition(0)
                : new XElement(Pml + "cond", new XAttribute(PmlNames.AttributeDelay, AnimationStrings.RepeatIndefinite));
            var conditions = new XElement(Pml + "stCondLst", condition);
            if (!startsOnClick && isFirstGroup && mainSequenceId is { } sequenceId)
            {
                conditions.Add(
                    new XElement(
                        Pml + "cond",
                        new XAttribute("evt", "onBegin"),
                        new XAttribute(PmlNames.AttributeDelay, "0"),
                        new XElement(Pml + "tn", new XAttribute(DmlNames.AttributeValue, sequenceId))
                    )
                );
            }

            var steps = new XElement(Pml + "childTnLst");
            parent.Add(Par(ids.Next(), conditions, steps));

            var end = 0;
            do
            {
                var stepChildren = new XElement(Pml + "childTnLst");
                steps.Add(Par(ids.Next(), new XElement(Pml + "stCondLst", Condition(end)), stepChildren));

                var stepEnd = end;
                do
                {
                    var effect = effects[next];
                    stepChildren.Add(WriteEffect(effect, groupIds[effect], ids));
                    stepEnd = Math.Max(stepEnd, end + (int)((effect.Timing.DelaySeconds + effect.Timing.DurationSeconds) * 1000));
                    next++;
                } while (next < effects.Count && effects[next].Trigger == EffectTrigger.WithPrevious);

                end = stepEnd;
            } while (next < effects.Count && effects[next].Trigger == EffectTrigger.AfterPrevious);
        }

        return;

        static XElement Condition(int delay) => new(Pml + "cond", new XAttribute(PmlNames.AttributeDelay, delay));

        static XElement Par(int id, XElement conditions, XElement children) =>
            new(
                Pml + "par",
                new XElement(
                    PmlNames.AnimationContainer,
                    new XAttribute("id", id),
                    new XAttribute("fill", AnimationStrings.FillHold),
                    conditions,
                    children
                )
            );
    }

    // A copy of loaded time nodes with new ids.
    private static XElement Renumbered(XElement node, IdCounter ids)
    {
        var copy = new XElement(node);
        foreach (var ctn in copy.DescendantsAndSelf(PmlNames.AnimationContainer))
            ctn.SetAttributeValue("id", ids.Next());
        return copy;
    }

    private static XElement WriteEffect(AnimationEffect effect, int? grpId, IdCounter ids)
    {
        var nodeType = effect.Trigger switch
        {
            EffectTrigger.OnClick => "clickEffect",
            EffectTrigger.AfterPrevious => "afterEffect",
            _ => "withEffect"
        };

        if (LoadedAs(effect) is { } loaded)
        {
            var node = Renumbered(effect.Source!, ids);
            var loadedCtn = node.Element(PmlNames.AnimationContainer)!;
            loadedCtn.SetAttributeValue("grpId", grpId);
            loadedCtn.SetAttributeValue("nodeType", nodeType);
            Retime(loadedCtn, loaded.Timing, effect.Timing);
            return node;
        }

        var delayMs = (int)(effect.Timing.DelaySeconds * 1000);
        var durMs = Math.Max(1, (int)(effect.Timing.DurationSeconds * 1000));
        var presetClass = effect.Category switch
        {
            EffectCategory.Exit => "exit",
            EffectCategory.Emphasis => "emph",
            EffectCategory.Motion => "path",
            _ => "entr"
        };

        var ctn = new XElement(
            PmlNames.AnimationContainer,
            new XAttribute("id", ids.Next()),
            new XAttribute("presetID", (int)effect.Preset),
            new XAttribute("presetClass", presetClass),
            new XAttribute("presetSubtype", "0"),
            new XAttribute("fill", AnimationStrings.FillHold),
            new XAttribute("grpId", grpId!),
            new XAttribute("nodeType", nodeType),
            new XAttribute(PmlNames.AttributeDuration, durMs)
        );

        SetSpeed(ctn, effect.Timing);

        ctn.Add(
            new XElement(
                Pml + "stCondLst",
                new XElement(
                    Pml + "cond",
                    new XAttribute(PmlNames.AttributeDelay, delayMs)
                )
            )
        );

        var children = new XElement(Pml + "childTnLst");
        ctn.Add(children);

        switch (effect.Category)
        {
            // Visibility set (entrance → visible; exit → hidden)
            case EffectCategory.Entrance:
                children.Add(WriteVisibilitySet(effect.TargetShapeId, "visible", ids));
            break;
            case EffectCategory.Exit:
                children.Add(WriteVisibilitySet(effect.TargetShapeId, "hidden", ids));
            break;
            // A time node needs a behavior; the preset says what an emphasis or a path does.
            case EffectCategory.Emphasis:
            case EffectCategory.Motion:
                children.Add(WriteVisibilitySet(effect.TargetShapeId, "visible", ids));
            break;
            default:
                throw new ArgumentOutOfRangeException();
        }

        // Animation filter (for effects that have a visual filter)
        var filter = GetAnimFilter(effect.Preset);
        if (!string.IsNullOrEmpty(filter))
        {
            children.Add(
                WriteAnimEffect(
                    effect.TargetShapeId,
                    effect.Category == EffectCategory.Exit ? "out" : "in",
                    filter,
                    durMs,
                    ids
                )
            );
        }

        return new XElement(Pml + "par", ctn);
    }

    private static XElement WriteVisibilitySet(uint spid, string visValue, IdCounter ids)
    {
        var setBhvr = new XElement(
            Pml + "cBhvr",
            new XElement(
                PmlNames.AnimationContainer,
                new XAttribute("id", ids.Next()),
                new XAttribute(PmlNames.AttributeDuration, "1"),
                new XAttribute("fill", AnimationStrings.FillHold)
            ),
            new XElement(
                Pml + "tgtEl",
                new XElement(Pml + "spTgt", new XAttribute("spid", spid))
            ),
            new XElement(
                Pml + "attrNameLst",
                new XElement(Pml + "attrName", "style.visibility")
            )
        );

        return new XElement(
            Pml + "set",
            setBhvr,
            new XElement(
                Pml + "to",
                new XElement(Pml + "strVal", new XAttribute(DmlNames.AttributeValue, visValue))
            )
        );
    }

    private static XElement WriteAnimEffect(
        uint spid,
        string transition,
        string filter,
        int durMs,
        IdCounter ids
    )
    {
        var bhvr = new XElement(
            Pml + "cBhvr",
            new XElement(
                PmlNames.AnimationContainer,
                new XAttribute("id", ids.Next()),
                new XAttribute(PmlNames.AttributeDuration, durMs)
            ),
            new XElement(
                Pml + "tgtEl",
                new XElement(Pml + "spTgt", new XAttribute("spid", spid))
            )
        );

        return new XElement(
            Pml + "animEffect",
            new XAttribute("transition", transition),
            new XAttribute("filter", filter),
            bhvr
        );
    }

    private static string GetAnimFilter(AnimationPreset preset) =>
        // Entrance/Exit presets that use animEffect with a filter name
        preset switch
        {
            AnimationPreset.Fade or AnimationPreset.Dissolve => "fade",
            AnimationPreset.Wipe => "wipe(right)",
            AnimationPreset.Wedge => "wedge",
            AnimationPreset.Wheel => "wheel(1)",
            AnimationPreset.RandomBars => "randombar(horizontal)",
            AnimationPreset.Strips => "strips(rightDown)",
            AnimationPreset.Fly => "fly",
            AnimationPreset.Zoom => "zoom",
            // ReSharper disable PatternIsRedundant
            AnimationPreset.Appear or AnimationPreset.GrowAndTurn or _ => string.Empty
            // ReSharper restore PatternIsRedundant
        };

    // ── Interactive sequences ─────────────────────────────────────────────────

    private static XElement WriteInteractiveSeq(
        uint triggerShapeId,
        List<AnimationEffect> effects,
        Dictionary<AnimationEffect, int?> groupIds,
        IdCounter ids
    )
    {
        var seqCtn = new XElement(
            PmlNames.AnimationContainer,
            new XAttribute("id", ids.Next()),
            new XAttribute(PmlNames.AttributeDuration, AnimationStrings.RepeatIndefinite),
            new XAttribute("restart", "whenNotActive"),
            new XAttribute("fill", AnimationStrings.FillHold),
            new XAttribute("evtFilter", "cancelBubble"),
            new XAttribute("nodeType", "interactiveSeq"),
            new XElement(Pml + "stCondLst", Trigger("onClick"))
        );
        var seqChildren = new XElement(Pml + "childTnLst");
        seqCtn.Add(seqChildren);

        WriteClickGroups(effects, seqChildren, groupIds, ids, null);

        // The trigger condition references the shape that was clicked
        return new XElement(
            Pml + "seq",
            new XAttribute("concurrent", "1"),
            new XAttribute("nextAc", "seek"),
            seqCtn,
            new XElement(Pml + "prevCondLst", Trigger("onBegin")),
            new XElement(Pml + "nextCondLst", Trigger("onClick"))
        );

        XElement Trigger(string evt) =>
            new(
                Pml + "cond",
                new XAttribute("evt", evt),
                new XAttribute(PmlNames.AttributeDelay, "0"),
                new XElement(Pml + "tgtEl", new XElement(Pml + "spTgt", new XAttribute("spid", triggerShapeId)))
            );
    }

    // ── bldLst (build list) ───────────────────────────────────────────────────

    // The loaded entries of the groups that are still there, which say how their text builds, and one for each other.
    private static XElement WriteBuildList(XElement? loaded, List<AnimationEffect> effects, Dictionary<AnimationEffect, int?> groupIds)
    {
        var groups = effects.Where(effect => groupIds[effect] != null)
            .Select(effect => (Shape: $"{effect.TargetShapeId}", Group: $"{groupIds[effect]}"))
            .Distinct()
            .ToList();
        var kept = loaded?.Elements().Where(e => groups.Contains(Key(e))).ToList() ?? [];
        var listed = kept.Select(Key).ToHashSet();

        return new XElement(
            Pml + "bldLst",
            kept,
            groups.Where(group => !listed.Contains(group))
                .Select(static group => new XElement(
                        Pml + "bldP",
                        new XAttribute("spid", group.Shape),
                        new XAttribute("grpId", group.Group),
                        new XAttribute("build", "allAtOnce")
                    )
                )
        );

        static (string, string) Key(XElement build) => ((string?)build.Attribute("spid") ?? string.Empty, (string?)build.Attribute("grpId") ?? string.Empty);
    }

    // ── Helper ────────────────────────────────────────────────────────────────

    private sealed class IdCounter
    {
        private int _value;
        public int Next() => ++_value;
    }
}
