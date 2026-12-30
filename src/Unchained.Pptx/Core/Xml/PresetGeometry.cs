using System.Collections.Frozen;
using Unchained.Pptx.Models.Shapes;

namespace Unchained.Pptx.Core.Xml;

/// <summary>
///     The <c>a:prstGeom/@prst</c> name of every <see cref="AutoShapeType" />, read and written from one table.
/// </summary>
internal static class PresetGeometry
{
    private static readonly FrozenDictionary<AutoShapeType, string> Names = new Dictionary<AutoShapeType, string>
    {
        [AutoShapeType.Line] = "line",
        [AutoShapeType.StraightConnector] = "straightConnector1",
        [AutoShapeType.BentConnector] = "bentConnector3",
        [AutoShapeType.CurvedConnector] = "curvedConnector3",
        [AutoShapeType.Rectangle] = "rect",
        [AutoShapeType.RoundedRectangle] = "roundRect",
        [AutoShapeType.SnipSingleCornerRectangle] = "snip1Rect",
        [AutoShapeType.SnipSameSideCornerRectangle] = "snip2SameRect",
        [AutoShapeType.SnipDiagonalCornerRectangle] = "snip2DiagRect",
        [AutoShapeType.SnipRoundSingleCornerRectangle] = "snipRoundRect",
        [AutoShapeType.RoundSingleCornerRectangle] = "round1Rect",
        [AutoShapeType.RoundSameSideCornerRectangle] = "round2SameRect",
        [AutoShapeType.RoundDiagonalCornerRectangle] = "round2DiagRect",
        [AutoShapeType.Ellipse] = "ellipse",
        [AutoShapeType.RightTriangle] = "rtTriangle",
        [AutoShapeType.IsoscelesTriangle] = "triangle",
        [AutoShapeType.Trapezoid] = "trapezoid",
        [AutoShapeType.Parallelogram] = "parallelogram",
        [AutoShapeType.Diamond] = "diamond",
        [AutoShapeType.Pentagon] = "pentagon",
        [AutoShapeType.Hexagon] = "hexagon",
        [AutoShapeType.Heptagon] = "heptagon",
        [AutoShapeType.Octagon] = "octagon",
        [AutoShapeType.Decagon] = "decagon",
        [AutoShapeType.Dodecagon] = "dodecagon",
        [AutoShapeType.Pie] = "pie",
        [AutoShapeType.Chord] = "chord",
        [AutoShapeType.Teardrop] = "teardrop",
        [AutoShapeType.Frame] = "frame",
        [AutoShapeType.HalfFrame] = "halfFrame",
        [AutoShapeType.Corner] = "corner",
        [AutoShapeType.DiagonalStripe] = "diagStripe",
        [AutoShapeType.Plus] = "plus",
        [AutoShapeType.Donut] = "donut",
        [AutoShapeType.NoSymbol] = "noSmoking",
        [AutoShapeType.Cube] = "cube",
        [AutoShapeType.Can] = "can",
        [AutoShapeType.Bevel] = "bevel",
        [AutoShapeType.FoldedCorner] = "foldedCorner",
        [AutoShapeType.SmileyFace] = "smileyFace",
        [AutoShapeType.Heart] = "heart",
        [AutoShapeType.LightningBolt] = "lightningBolt",
        [AutoShapeType.Sun] = "sun",
        [AutoShapeType.Moon] = "moon",
        [AutoShapeType.Cloud] = "cloud",
        [AutoShapeType.Arc] = "arc",
        [AutoShapeType.Wave] = "wave",
        [AutoShapeType.DoubleWave] = "doubleWave",
        [AutoShapeType.RightArrow] = "rightArrow",
        [AutoShapeType.LeftArrow] = "leftArrow",
        [AutoShapeType.UpArrow] = "upArrow",
        [AutoShapeType.DownArrow] = "downArrow",
        [AutoShapeType.LeftRightArrow] = "leftRightArrow",
        [AutoShapeType.UpDownArrow] = "upDownArrow",
        [AutoShapeType.QuadArrow] = "quadArrow",
        [AutoShapeType.LeftRightUpArrow] = "leftRightUpArrow",
        [AutoShapeType.BentUpArrow] = "bentUpArrow",
        [AutoShapeType.BentArrow] = "bentArrow",
        [AutoShapeType.UTurnArrow] = "uturnArrow",
        [AutoShapeType.CircularArrow] = "circularArrow",
        [AutoShapeType.NotchedRightArrow] = "notchedRightArrow",
        [AutoShapeType.StripedRightArrow] = "stripedRightArrow",
        [AutoShapeType.Star4] = "star4",
        [AutoShapeType.Star5] = "star5",
        [AutoShapeType.Star6] = "star6",
        [AutoShapeType.Star7] = "star7",
        [AutoShapeType.Star8] = "star8",
        [AutoShapeType.Star10] = "star10",
        [AutoShapeType.Star12] = "star12",
        [AutoShapeType.Star16] = "star16",
        [AutoShapeType.Star24] = "star24",
        [AutoShapeType.Star32] = "star32",
        [AutoShapeType.IrregularSeal1] = "irregularSeal1",
        [AutoShapeType.IrregularSeal2] = "irregularSeal2",
        [AutoShapeType.Ribbon] = "ribbon",
        [AutoShapeType.Ribbon2] = "ribbon2",
        [AutoShapeType.EllipseRibbon] = "ellipseRibbon",
        [AutoShapeType.EllipseRibbon2] = "ellipseRibbon2",
        [AutoShapeType.RectangularCallout] = "wedgeRectCallout",
        [AutoShapeType.RoundedRectangularCallout] = "wedgeRoundRectCallout",
        [AutoShapeType.OvalCallout] = "wedgeEllipseCallout",
        [AutoShapeType.CloudCallout] = "cloudCallout",
        [AutoShapeType.LineCallout1] = "borderCallout1",
        [AutoShapeType.LineCallout2] = "borderCallout2",
        [AutoShapeType.LineCallout3] = "borderCallout3",
        [AutoShapeType.AccentCallout1] = "accentCallout1",
        [AutoShapeType.AccentCallout2] = "accentCallout2",
        [AutoShapeType.AccentCallout3] = "accentCallout3",
        [AutoShapeType.FlowChartProcess] = "flowChartProcess",
        [AutoShapeType.FlowChartDecision] = "flowChartDecision",
        [AutoShapeType.FlowChartInputOutput] = "flowChartInputOutput",
        [AutoShapeType.FlowChartPredefinedProcess] = "flowChartPredefinedProcess",
        [AutoShapeType.FlowChartInternalStorage] = "flowChartInternalStorage",
        [AutoShapeType.FlowChartDocument] = "flowChartDocument",
        [AutoShapeType.FlowChartMultiDocument] = "flowChartMultidocument",
        [AutoShapeType.FlowChartTerminator] = "flowChartTerminator",
        [AutoShapeType.FlowChartPreparation] = "flowChartPreparation",
        [AutoShapeType.FlowChartManualInput] = "flowChartManualInput",
        [AutoShapeType.FlowChartManualOperation] = "flowChartManualOperation",
        [AutoShapeType.FlowChartConnector] = "flowChartConnector",
        [AutoShapeType.FlowChartOffPageConnector] = "flowChartOffpageConnector",
        [AutoShapeType.FlowChartPunchedCard] = "flowChartPunchedCard",
        [AutoShapeType.FlowChartPunchedTape] = "flowChartPunchedTape",
        [AutoShapeType.FlowChartSummingJunction] = "flowChartSummingJunction",
        [AutoShapeType.FlowChartOr] = "flowChartOr",
        [AutoShapeType.FlowChartCollate] = "flowChartCollate",
        [AutoShapeType.FlowChartSort] = "flowChartSort",
        [AutoShapeType.FlowChartExtract] = "flowChartExtract",
        [AutoShapeType.FlowChartMerge] = "flowChartMerge",
        [AutoShapeType.FlowChartOfflineStorage] = "flowChartOfflineStorage",
        [AutoShapeType.FlowChartOnlineStorage] = "flowChartOnlineStorage",
        [AutoShapeType.FlowChartMagneticTape] = "flowChartMagneticTape",
        [AutoShapeType.FlowChartMagneticDisk] = "flowChartMagneticDisk",
        [AutoShapeType.FlowChartMagneticDrum] = "flowChartMagneticDrum",
        [AutoShapeType.FlowChartDisplay] = "flowChartDisplay",
        [AutoShapeType.FlowChartDelay] = "flowChartDelay",
        [AutoShapeType.MathPlus] = "mathPlus",
        [AutoShapeType.MathMinus] = "mathMinus",
        [AutoShapeType.MathMultiply] = "mathMultiply",
        [AutoShapeType.MathDivide] = "mathDivide",
        [AutoShapeType.MathEqual] = "mathEqual",
        [AutoShapeType.MathNotEqual] = "mathNotEqual"
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<string, AutoShapeType> Types = Names
        .Select(static pair => KeyValuePair.Create(pair.Value, pair.Key))
        .Concat(
            [
                // Variants that the model does not tell apart.
                new("bentConnector2", AutoShapeType.BentConnector), new("bentConnector4", AutoShapeType.BentConnector),
                new("bentConnector5", AutoShapeType.BentConnector), new("curvedConnector2", AutoShapeType.CurvedConnector),
                new("curvedConnector4", AutoShapeType.CurvedConnector), new("curvedConnector5", AutoShapeType.CurvedConnector),
                // Read since the first version, but never written: the last two are not in the schema.
                new("callout1", AutoShapeType.RectangularCallout), new("roundedRectCallout", AutoShapeType.RoundedRectangularCallout),
                new("ellipseCallout", AutoShapeType.OvalCallout)
            ]
        )
        .ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The preset name of <paramref name="type" />; a custom geometry has none and becomes a rectangle.</summary>
    public static string NameOf(AutoShapeType type) => Names.GetValueOrDefault(type, "rect");

    /// <summary>The type for a preset name; a name that the model does not know is read as a rectangle.</summary>
    public static AutoShapeType TypeOf(string name) => Types.GetValueOrDefault(name, AutoShapeType.Rectangle);
}
