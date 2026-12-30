using System.Xml.Linq;
using Unchained.Ooxml;
using Unchained.Ooxml.Xml;
using Unchained.Pptx.Animations;
using Unchained.Pptx.Core.Xml;
using Unchained.Pptx.Writing;

namespace Unchained.Pptx.Parsing;

/// <summary>
///     Parses a <c>&lt;p:timing&gt;</c> element into an <see cref="AnimationTimeline" />.
///     Extracts preset-based effects from the main sequence and interactive sequences;
///     complex custom animations that cannot be represented in the model are silently ignored
///     (the raw element is preserved for round-trip by the caller).
/// </summary>
internal static class AnimationParser
{
    /// <summary>
    ///     Populates <paramref name="timeline" /> from the <c>&lt;p:timing&gt;</c> element.
    /// </summary>
    public static void Parse(XElement timingEl, AnimationTimeline timeline)
    {
        var pml = PmlNames.Pml;
        timeline.Source = timingEl;

        // Navigate to the main sequence
        var tnLst = timingEl.Element(PmlNames.TimeNodeList);
        var rootPar = tnLst?.Element(PmlNames.ParallelTimeNode);
        var rootCtn = rootPar?.Element(PmlNames.AnimationContainer);
        var rootChildren = rootCtn?.Element(PmlNames.ChildTimingElements);
        if (rootChildren == null)
            return;

        // Main sequence: the first <p:seq> inside the root that is not an interactive one
        var mainSeq = rootChildren.Elements(PmlNames.SequenceTimeNode)
            .FirstOrDefault(static s => (string?)s.Element(PmlNames.AnimationContainer)?.Attribute(PmlNames.AttributeNodeType) != "interactiveSeq");
        if (mainSeq != null)
            ParseMainSequence(mainSeq, timeline.MainSequence, pml);

        // Interactive sequences: the other <p:seq> elements
        foreach (var interSeq in rootChildren.Elements(PmlNames.SequenceTimeNode).Where(s => s != mainSeq))
        {
            var triggerShapeId = GetInteractiveTriggerShapeId(interSeq, pml);
            if (triggerShapeId == 0)
                continue;

            var interactive = timeline.AddInteractiveSequence(triggerShapeId);
            var seqCtn = interSeq.Element(PmlNames.AnimationContainer);
            var seqChildren = seqCtn?.Element(PmlNames.ChildTimingElements);
            if (seqChildren != null)
                ParseClickGroups(seqChildren, interactive.Sequence, pml);
        }
    }

    // ── Main sequence ─────────────────────────────────────────────────────────

    private static void ParseMainSequence(XContainer seqEl, AnimationSequence sequence, XNamespace pml)
    {
        var ctn = seqEl.Element(PmlNames.AnimationContainer);
        var children = ctn?.Element(PmlNames.ChildTimingElements);
        if (children == null)
            return;

        ParseClickGroups(children, sequence, pml);
    }

    private static void ParseClickGroups(XContainer childrenEl, AnimationSequence sequence, XNamespace pml)
    {
        // Each <p:par> inside children is a click group
        foreach (var clickGroup in childrenEl.Elements(PmlNames.ParallelTimeNode))
        {
            var groupCtn = clickGroup.Element(PmlNames.AnimationContainer);
            var groupChildren = groupCtn?.Element(PmlNames.ChildTimingElements);
            if (groupChildren == null)
                continue;

            // Determine if this is an OnClick group (has delay=RepeatIndefinite condition)
            var isOnClick = IsClickGroup(groupCtn!, pml);

            // PowerPoint puts the effects in a <p:par> for each step of the click group; one without
            // steps, as earlier versions of this library wrote it, has them in the group itself.
            var isFirst = true;
            foreach (var effectPar in groupChildren.Elements(PmlNames.ParallelTimeNode).SelectMany(par =>
                         par.Element(PmlNames.AnimationContainer)?.Attribute(PmlNames.AttributePresetId) != null
                             ? [par]
                             : par.Element(PmlNames.AnimationContainer)?.Element(PmlNames.ChildTimingElements)?.Elements(PmlNames.ParallelTimeNode) ?? []
                     ))
            {
                var effect = ParseEffect(effectPar);
                if (effect == null)
                    continue;

                // Assign trigger based on group type and position
                effect.Trigger = isFirst && isOnClick
                    ? EffectTrigger.OnClick
                    : GetTrigger(effectPar.Element(PmlNames.AnimationContainer));

                // Add the fully-parsed effect (preserves duration, accel/decel, auto-reverse,
                // repeat) rather than reconstructing it from a handful of fields.
                sequence.AddParsed(effect);
                isFirst = false;
            }
        }
    }

    /// <summary>The effect of a <c>p:par</c>, or <see langword="null" /> when it is not a preset effect of a shape.</summary>
    internal static AnimationEffect? ParseEffect(XElement effectPar)
    {
        var pml = PmlNames.Pml;
        var ctn = effectPar.Element(PmlNames.AnimationContainer);
        if (ctn == null)
            return null;

        // Read preset metadata
        var presetIdRaw = ctn.GetAttr(PmlNames.AttributePresetId);
        if (!int.TryParse(presetIdRaw, out var presetId))
            return null;

        var presetClass = ctn.GetAttr("presetClass", "entr");
        // PowerPoint states the duration on the behaviors; setting the visibility takes none of it.
        var durRaw = ctn.GetAttr(PmlNames.AttributeDuration)
                     ?? ctn.Descendants(PmlNames.AnimationContainer)
                         .Where(e => e.Parent?.Name == PmlNames.CommonBehavior && e.Parent.Parent?.Name != PmlNames.SetBehavior)
                         .Select(static e => (int?)(int.TryParse((string?)e.Attribute(PmlNames.AttributeDuration), out var d) ? d : 0))
                         .Max()?.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var durationSeconds = 0.5;
        if (durRaw != null && int.TryParse(durRaw, out var durMs) && durMs > 0)
            durationSeconds = durMs / 1000.0;

        // Find the target shape ID from nested elements
        var targetShapePid = FindTargetShapeId(ctn, pml);
        if (targetShapePid == 0)
            return null;

        // Delay from the condition
        double delay = 0;
        var condDelay = ctn.Element(PmlNames.StartConditions)
            ?.Element(PmlNames.Condition)
            ?.GetAttr(PmlNames.AttributeDelay);
        if (condDelay != null && int.TryParse(condDelay, out var delayMs) && delayMs > 0)
            delay = delayMs / 1000.0;

        var category = presetClass switch
        {
            "exit" => EffectCategory.Exit,
            "emph" => EffectCategory.Emphasis,
            "path" => EffectCategory.Motion,
            _ => EffectCategory.Entrance
        };

        var preset = (AnimationPreset)presetId;

        var effect = new AnimationEffect
        {
            Source = effectPar,
            TargetShapeId = targetShapePid,
            Preset = preset,
            Category = category,
            Trigger = EffectTrigger.OnClick,
            Timing =
            {
                DurationSeconds = durationSeconds,
                DelaySeconds = delay
            }
        };

        // Acceleration / deceleration (1000ths of a percent), auto-reverse, repeat count.
        if (ctn.GetAttrInt("accel") is { } accel)
            effect.Timing.AccelerationPercent = accel / (double)OoxmlScaling.PercentScale;
        if (ctn.GetAttrInt("decel") is { } decel)
            effect.Timing.DecelerationPercent = decel / (double)OoxmlScaling.PercentScale;
        if (ctn.GetAttrBool("autoRev") is true)
            effect.Timing.AutoReverse = true;
        var repeat = ctn.GetAttr("repeatCount");
        if (repeat == AnimationStrings.RepeatIndefinite)
            effect.Timing.RepeatCount = -1;
        else if (repeat != null && int.TryParse(repeat, out var rc) && rc > 0)
            effect.Timing.RepeatCount = rc / 1000;

        return effect;
    }

    private static uint FindTargetShapeId(XContainer ctn, XNamespace pml)
    {
        // Target shape is in a nested <p:spTgt spid="N"/> element anywhere in descendants
        var spTgt = ctn.Descendants(PmlNames.ShapeTarget).FirstOrDefault();
        if (spTgt == null)
            return 0;

        var spid = spTgt.GetAttr(PmlNames.AttributeShapeId);
        return spid != null && uint.TryParse(spid, out var id) ? id : 0;
    }

    private static bool IsClickGroup(XContainer groupCtn, XNamespace pml)
    {
        // A group that starts by itself also waits indefinitely, and for the beginning of the sequence.
        var conditions = groupCtn.Element(PmlNames.StartConditions)?.Elements(PmlNames.Condition).ToList() ?? [];
        return conditions.FirstOrDefault()?.GetAttr(PmlNames.AttributeDelay) == AnimationStrings.RepeatIndefinite
               && conditions.All(static c => (string?)c.Attribute(PmlNames.AttributeEvent) != "onBegin");
    }

    private static EffectTrigger GetTrigger(XElement? ctn)
    {
        if (ctn == null)
            return EffectTrigger.WithPrevious;

        var nodeType = ctn.GetAttr(PmlNames.AttributeNodeType, string.Empty);
        return nodeType switch
        {
            "afterEffect" or "afterEffectSeq" => EffectTrigger.AfterPrevious,
            "clickEffect" => EffectTrigger.OnClick,
            _ => EffectTrigger.WithPrevious
        };
    }

    private static uint GetInteractiveTriggerShapeId(XContainer seqEl, XNamespace pml)
    {
        // The trigger shape ID is on a nested <p:spTgt spid="N"/>: PowerPoint has it on the start condition and
        // the next condition of the sequence, this library also wrote it on the previous condition.
        var spTgt = new[] { seqEl.Element(PmlNames.AnimationContainer)?.Element(PmlNames.StartConditions), seqEl.Element(PmlNames.NextConditions), seqEl.Element(PmlNames.PreviousConditions) }
            .SelectMany(list => list?.Descendants(PmlNames.ShapeTarget) ?? [])
            .FirstOrDefault();
        if (spTgt == null)
            return 0;

        var spid = spTgt.GetAttr(PmlNames.AttributeShapeId);
        return spid != null && uint.TryParse(spid, out var id) ? id : 0;
    }
}
