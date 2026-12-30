using System.Globalization;
using System.Xml.Linq;
using Unchained.Ooxml.Drawing;
using Unchained.Ooxml.Xml;

namespace Unchained.Ooxml.Charts;

/// <summary>
///     Serializes a <see cref="ChartModel" /> to a <c>c:chartSpace</c> XML tree. The chart part XML
///     is identical across formats (PPTX, XLSX), so this is the single shared implementation. Data is
///     written as inline literals (<c>c:numLit</c> / <c>c:strLit</c>) so no embedded workbook is
///     required. A caller-supplied hook (passed to <see cref="Write" />)
///     injects format-specific per-series fill (<c>c:spPr</c>) serialization; pass <see langword="null" />
///     to omit per-series fills.
/// </summary>
public static class ChartXmlWriter
{
    // Stable axis IDs — the same values office applications use for new charts.
    private const long CategoryAxisId = 2_094_986_368;
    private const long ValueAxisId = 2_094_991_872;

    /// <summary>Writes <paramref name="model" /> and returns the UTF-8 chart XML bytes.</summary>
    /// <param name="model">The chart to serialize.</param>
    /// <param name="fillWriter">
    ///     Optional hook that appends a fill to a <c>c:spPr</c> element for a series; when null,
    ///     per-series fills are not written.
    /// </param>
    public static byte[] Write(ChartModel model, Action<XElement, FillFormat>? fillWriter = null) =>
        WriteChartSpace(model, fillWriter).ToPartBytes();

    /// <summary>Builds the <c>c:chartSpace</c> element for <paramref name="model" />.</summary>
    public static XElement WriteChartSpace(ChartModel model, Action<XElement, FillFormat>? fillWriter = null)
    {
        var c = CmlNames.Cml;
        var a = DmlNames.Dml;
        var r = XNamespace.Get(OoxmlNamespaces.OfficeDocument);

        var chartSpace = new XElement(
            CmlNames.ChartSpace,
            new XAttribute(XNamespace.Xmlns + "c", c.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "a", a.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "r", r.NamespaceName)
        );

        chartSpace.Add(new XElement(CmlNames.Language, new XAttribute(DmlNames.AttributeValue, DmlNames.DefaultLanguage)));

        var chartEl = new XElement(CmlNames.Chart);

        if (model.HasTitle)
            chartEl.Add(WriteTitle(model.Title, true));

        chartEl.Add(new XElement(CmlNames.AutoTitleDeleted, new XAttribute(DmlNames.AttributeValue, model.HasTitle ? "0" : "1")));
        chartEl.Add(WritePlotArea(model, fillWriter));

        if (model.Legend.IsVisible)
            chartEl.Add(WriteLegend(model.Legend));

        chartEl.Add(new XElement(CmlNames.PlotVisibleOnly, new XAttribute(DmlNames.AttributeValue, "1")));
        chartSpace.Add(chartEl);
        return chartSpace;
    }

    // ── Title ─────────────────────────────────────────────────────────────────

    // The chart title carries run properties (lang/dirty); axis titles do not.
    private static XElement WriteTitle(string titleText, bool withRunProperties)
    {
        var run = new XElement(DmlNames.Run);
        if (withRunProperties)
            run.Add(new XElement(DmlNames.RunProperties, new XAttribute(DmlNames.AttributeLanguage, DmlNames.DefaultLanguage), new XAttribute(DmlNames.AttributeDirty, "0")));
        run.Add(new XElement(DmlNames.Text, titleText));

        return new XElement(
            CmlNames.Title,
            new XElement(
                CmlNames.Text,
                new XElement(CmlNames.Rich, new XElement(DmlNames.BodyProperties), new XElement(DmlNames.ListStyle), new XElement(DmlNames.Paragraph, run))
            ),
            new XElement(
                CmlNames.Overlay,
                new XAttribute(DmlNames.AttributeValue, "0")
            )
        );
    }

    // ── Plot area ─────────────────────────────────────────────────────────────

    private static XElement WritePlotArea(ChartModel model, Action<XElement, FillFormat>? fillWriter)
    {
        var plotArea = new XElement(CmlNames.PlotArea);
        plotArea.Add(new XElement(CmlNames.Layout));

        var (chartTypeEl, needsCatValAxes) = WriteChartTypeElement(model, fillWriter);
        plotArea.Add(chartTypeEl);

        if (!needsCatValAxes)
            return plotArea;

        plotArea.Add(WriteCategoryAxis(model.Type, model.CategoryAxis));
        plotArea.Add(WriteValueAxis(model.Type, model.ValueAxis));
        return plotArea;
    }

    // ── Shared chart body helpers ───────────────────────────────────────────

    private static void WriteBarLikeChartBody(
        XContainer el,
        ChartModel model,
        XName? typeAttr,
        object? typeValue,
        string grouping,
        Action<XElement, FillFormat>? fw
    )
    {
        if (typeAttr is not null && typeValue is not null)
            el.Add(new XElement(typeAttr, new XAttribute(DmlNames.AttributeValue, typeValue)));
        WriteChartBody(el, model, grouping, false, fw);
    }

    private static void WriteChartBody(XContainer el, ChartModel model, string grouping, bool includeMarker, Action<XElement, FillFormat>? fw)
    {
        el.Add(new XElement(CmlNames.Grouping, new XAttribute(DmlNames.AttributeValue, grouping)));
        AddStandardSeries(el, model, includeMarker, fw);
    }

    // Writes <c:varyColors val="0"/>, one standard series per model series, then the axis ids.
    private static void AddStandardSeries(XContainer el, ChartModel model, bool includeMarker, Action<XElement, FillFormat>? fw)
    {
        el.Add(new XElement(CmlNames.VaryColors, new XAttribute(DmlNames.AttributeValue, "0")));
        for (var i = 0; i < model.Data.Series.Count; i++)
            el.Add(WriteStandardSeries(model.Data.Series[i], i, model.Data.Categories, includeMarker, fw));
        AddAxisIds(el);
    }

    // Writes <c:varyColors val="0"/>, one scatter series per model series, then the axis ids.
    private static void AddScatterSeries(XContainer el, ChartModel model)
    {
        el.Add(new XElement(CmlNames.VaryColors, new XAttribute(DmlNames.AttributeValue, "0")));
        for (var i = 0; i < model.Data.Series.Count; i++)
            el.Add(WriteScatterSeries(model.Data.Series[i], i));
        AddAxisIds(el);
    }

    private static void WriteScatterLikeChartBody(XContainer el, ChartModel model, XName styleAttr, object styleValue)
    {
        el.Add(new XElement(styleAttr, new XAttribute(DmlNames.AttributeValue, styleValue)));
        AddScatterSeries(el, model);
    }

    private static (XElement element, bool needsAxes) WriteChartTypeElement(ChartModel model, Action<XElement, FillFormat>? fw) =>
        model.Type switch
        {
            ChartType.ColumnClustered or ChartType.ColumnStacked or ChartType.ColumnFullStacked
                or ChartType.BarClustered or ChartType.BarStacked or ChartType.BarFullStacked
                => (WriteBarChart(model, fw), true),
            ChartType.Line or ChartType.LineStacked or ChartType.LineFullStacked
                or ChartType.LineWithMarkers or ChartType.LineWithMarkersStacked or ChartType.LineWithMarkersFullStacked
                => (WriteLineChart(model, fw), true),
            ChartType.Pie or ChartType.PieExploded => (WritePieChart(model, fw), false),
            ChartType.Doughnut or ChartType.DoughnutExploded => (WriteDoughnutChart(model, fw), false),
            ChartType.Area or ChartType.AreaStacked or ChartType.AreaFullStacked => (WriteAreaChart(model, fw), true),
            ChartType.ScatterWithMarkersOnly or ChartType.ScatterWithStraightLines or ChartType.ScatterWithSmoothLines
                or ChartType.ScatterWithStraightLinesAndMarkers or ChartType.ScatterWithSmoothLinesAndMarkers
                => (WriteScatterChart(model), true),
            ChartType.Radar or ChartType.RadarWithMarkers or ChartType.RadarFilled => (WriteRadarChart(model, fw), true),
            ChartType.Bubble => (WriteBubbleChart(model), true),
            _ => (WriteBarChart(model, fw), true)
        };

    private static XElement WriteBarChart(ChartModel model, Action<XElement, FillFormat>? fw)
    {
        var el = new XElement(CmlNames.BarChart);
        var (dir, grouping) = model.Type switch
        {
            ChartType.BarClustered => (CmlNames.BarDirBar, CmlNames.GroupingClustered),
            ChartType.BarStacked => (CmlNames.BarDirBar, CmlNames.GroupingStacked),
            ChartType.BarFullStacked => (CmlNames.BarDirBar, CmlNames.GroupingPercentStacked),
            ChartType.ColumnStacked => (CmlNames.BarDirColumn, CmlNames.GroupingStacked),
            ChartType.ColumnFullStacked => (CmlNames.BarDirColumn, CmlNames.GroupingPercentStacked),
            _ => (CmlNames.BarDirColumn, CmlNames.GroupingClustered)
        };
        // ReSharper disable once BadListLineBreaks
        WriteBarLikeChartBody(el, model, CmlNames.BarDirection, dir, grouping, fw);
        return el;
    }

    private static XElement WriteLineChart(ChartModel model, Action<XElement, FillFormat>? fw)
    {
        var el = new XElement(CmlNames.LineChart);
        var grouping = model.Type switch
        {
            ChartType.LineStacked or ChartType.LineWithMarkersStacked => CmlNames.GroupingStacked,
            ChartType.LineFullStacked or ChartType.LineWithMarkersFullStacked => CmlNames.GroupingPercentStacked,
            _ => CmlNames.GroupingStandard
        };
        var includeMarker = model.Type is ChartType.LineWithMarkers or ChartType.LineWithMarkersStacked
            or ChartType.LineWithMarkersFullStacked;
        WriteChartBody(el, model, grouping, includeMarker, fw);
        return el;
    }

    private static XElement WritePieChart(ChartModel model, Action<XElement, FillFormat>? fw)
    {
        var el = new XElement(CmlNames.PieChart);
        el.Add(new XElement(CmlNames.VaryColors, new XAttribute(DmlNames.AttributeValue, "1")));
        var series = model.Data.Series.FirstOrDefault() ?? new ChartSeries();
        el.Add(WriteStandardSeries(series, 0, model.Data.Categories, false, fw));
        return el;
    }

    private static XElement WriteDoughnutChart(ChartModel model, Action<XElement, FillFormat>? fw)
    {
        var el = new XElement(CmlNames.DoughnutChart);
        el.Add(new XElement(CmlNames.VaryColors, new XAttribute(DmlNames.AttributeValue, "1")));
        var series = model.Data.Series.FirstOrDefault() ?? new ChartSeries();
        el.Add(WriteStandardSeries(series, 0, model.Data.Categories, false, fw));
        el.Add(new XElement(CmlNames.HoleSize, new XAttribute(DmlNames.AttributeValue, "50")));
        return el;
    }

    private static XElement WriteAreaChart(ChartModel model, Action<XElement, FillFormat>? fw)
    {
        var el = new XElement(CmlNames.AreaChart);
        var grouping = model.Type switch
        {
            ChartType.AreaStacked => CmlNames.GroupingStacked,
            ChartType.AreaFullStacked => CmlNames.GroupingPercentStacked,
            _ => CmlNames.GroupingStandard
        };
        // ReSharper disable once BadListLineBreaks
        WriteBarLikeChartBody(el, model, null, null, grouping, fw);
        return el;
    }

    private static XElement WriteScatterChart(ChartModel model)
    {
        var el = new XElement(CmlNames.ScatterChart);
        var style = model.Type switch
        {
            ChartType.ScatterWithStraightLines => CmlNames.ScatterStyleLine,
            ChartType.ScatterWithStraightLinesAndMarkers => CmlNames.ScatterStyleLineMarker,
            ChartType.ScatterWithSmoothLines => CmlNames.ScatterStyleSmooth,
            ChartType.ScatterWithSmoothLinesAndMarkers => CmlNames.ScatterStyleSmoothMarker,
            _ => CmlNames.ScatterStyleMarker
        };
        WriteScatterLikeChartBody(el, model, CmlNames.ScatterStyle, style);
        return el;
    }

    private static XElement WriteRadarChart(ChartModel model, Action<XElement, FillFormat>? fw)
    {
        var el = new XElement(CmlNames.RadarChart);
        var style = model.Type switch
        {
            ChartType.RadarWithMarkers => CmlNames.RadarStyleMarker,
            ChartType.RadarFilled => CmlNames.RadarStyleFilled,
            _ => CmlNames.GroupingStandard
        };
        el.Add(new XElement(CmlNames.RadarStyle, new XAttribute(DmlNames.AttributeValue, style)));
        AddStandardSeries(el, model, false, fw);
        return el;
    }

    private static XElement WriteBubbleChart(ChartModel model)
    {
        var el = new XElement(CmlNames.BubbleChart);
        AddScatterSeries(el, model);
        return el;
    }

    private static void AddAxisIds(XContainer parent)
    {
        parent.Add(new XElement(CmlNames.AxisId, new XAttribute(DmlNames.AttributeValue, CategoryAxisId)));
        parent.Add(new XElement(CmlNames.AxisId, new XAttribute(DmlNames.AttributeValue, ValueAxisId)));
    }

    // ── Series ────────────────────────────────────────────────────────────────

    private static XElement WriteStandardSeries(
        ChartSeries series,
        int index,
        IReadOnlyList<string> categories,
        bool includeMarker,
        Action<XElement, FillFormat>? fillWriter
    )
    {
        var ser = WriteSeriesHeader(series, index);

        if (series.Fill is { } fill && fillWriter != null)
        {
            var spPr = new XElement(DmlNames.ShapeProperties);
            fillWriter(spPr, fill);
            ser.Add(spPr);
        }

        if (includeMarker)
            ser.Add(new XElement(CmlNames.Marker, new XElement(CmlNames.MarkerSymbol, new XAttribute(DmlNames.AttributeValue, CmlNames.MarkerSymbolCircle))));

        if (series.DataLabels is { } dl)
            ser.Add(WriteDataLabels(dl));
        if (series.Trendline is { } tl)
            ser.Add(WriteTrendline(tl));

        if (categories.Count > 0)
            ser.Add(new XElement(CmlNames.Category, WriteStringLiteral(categories)));

        ser.Add(new XElement(CmlNames.Values, WriteNumberLiteral(series.Values)));
        return ser;
    }

    private static XElement WriteScatterSeries(ChartSeries series, int index)
    {
        var ser = WriteSeriesHeader(series, index);

        var xValues = series.XValues.Count > 0
            ? series.XValues
            : [.. Enumerable.Range(1, series.Values.Count).Select(static n => (double)n)];
        ser.Add(new XElement(CmlNames.XValues, WriteNumberLiteral(xValues)));
        ser.Add(new XElement(CmlNames.YValues, WriteNumberLiteral(series.Values)));
        return ser;
    }

    private static XElement WriteDataLabels(ChartDataLabels labels)
    {
        var c = CmlNames.Cml;
        var dLbls = new XElement(CmlNames.DataLabels);
        if (!string.IsNullOrEmpty(labels.NumberFormat))
            dLbls.Add(new XElement(CmlNames.NumberFormat, new XAttribute(CmlNames.AttributeFormatCode, labels.NumberFormat), new XAttribute("sourceLinked", "0")));

        if (!string.IsNullOrEmpty(labels.Position))
            dLbls.Add(new XElement(CmlNames.DataLabelPosition, new XAttribute(DmlNames.AttributeValue, labels.Position)));
        dLbls.Add(new XElement(c + "showLegendKey", new XAttribute(DmlNames.AttributeValue, labels.ShowLegendKey ? "1" : "0")));
        dLbls.Add(new XElement(c + "showVal", new XAttribute(DmlNames.AttributeValue, labels.ShowValue ? "1" : "0")));
        dLbls.Add(new XElement(c + "showCatName", new XAttribute(DmlNames.AttributeValue, labels.ShowCategoryName ? "1" : "0")));
        dLbls.Add(new XElement(c + "showSerName", new XAttribute(DmlNames.AttributeValue, labels.ShowSeriesName ? "1" : "0")));
        dLbls.Add(new XElement(c + "showPercent", new XAttribute(DmlNames.AttributeValue, labels.ShowPercentage ? "1" : "0")));
        return dLbls;
    }

    private static XElement WriteTrendline(ChartTrendline trend)
    {
        var tl = new XElement(CmlNames.Trendline);
        tl.Add(new XElement(CmlNames.TrendlineType, new XAttribute(DmlNames.AttributeValue, trend.Type)));
        if (trend.Order is { } order)
            tl.Add(new XElement(CmlNames.Order, new XAttribute(DmlNames.AttributeValue, order)));
        if (trend.Forward is { } fwd)
            tl.Add(new XElement(CmlNames.TrendlineForward, new XAttribute(DmlNames.AttributeValue, Num(fwd))));
        if (trend.Backward is { } bwd)
            tl.Add(new XElement(CmlNames.TrendlineBackward, new XAttribute(DmlNames.AttributeValue, Num(bwd))));
        tl.Add(new XElement(CmlNames.DisplayRSquared, new XAttribute(DmlNames.AttributeValue, trend.DisplayRSquared ? "1" : "0")));
        tl.Add(new XElement(CmlNames.DisplayEquation, new XAttribute(DmlNames.AttributeValue, trend.DisplayEquation ? "1" : "0")));
        return tl;
    }

    // <c:ser> opened with idx, order and the name; callers append the remaining children in schema order.
    private static XElement WriteSeriesHeader(ChartSeries series, int index) =>
        new(
            CmlNames.Series,
            new XElement(CmlNames.Index, new XAttribute(DmlNames.AttributeValue, index)),
            new XElement(CmlNames.Order, new XAttribute(DmlNames.AttributeValue, index)),
            WriteSeriesName(series.Name)
        );

    // A series-name <c:tx> (CT_SerTx) accepts <c:strRef> or a plain <c:v>, NOT <c:strLit>.
    private static XElement WriteSeriesName(string name) =>
        new(CmlNames.Text, new XElement(CmlNames.PointValue, name));

    private static XElement WriteStringLiteral(IReadOnlyList<string> values)
    {
        var strLit = new XElement(CmlNames.StringLiteral);
        strLit.Add(new XElement(CmlNames.PointCount, new XAttribute(DmlNames.AttributeValue, values.Count)));
        for (var i = 0; i < values.Count; i++)
        {
            strLit.Add(
                new XElement(
                    CmlNames.Point,
                    new XAttribute(CmlNames.AttributeIndex, i),
                    new XElement(CmlNames.PointValue, values[i])
                )
            );
        }

        return strLit;
    }

    private static XElement WriteNumberLiteral(IReadOnlyList<double> values)
    {
        var numLit = new XElement(CmlNames.NumberLiteral);
        numLit.Add(new XElement(CmlNames.FormatCode, "General"));
        numLit.Add(new XElement(CmlNames.PointCount, new XAttribute(DmlNames.AttributeValue, values.Count)));
        for (var i = 0; i < values.Count; i++)
        {
            numLit.Add(
                new XElement(
                    CmlNames.Point,
                    new XAttribute(CmlNames.AttributeIndex, i),
                    new XElement(CmlNames.PointValue, values[i].ToString("G", CultureInfo.InvariantCulture))
                )
            );
        }

        return numLit;
    }

    // ── Axes ──────────────────────────────────────────────────────────────────

    // Axis children shared by category and value axes, up to and including numFmt; callers add crossAx onwards.
    private static XElement WriteAxisStart(XName name, long id, ChartAxis axis, string defaultPosition)
    {
        var ax = new XElement(name);
        ax.Add(new XElement(CmlNames.AxisId, new XAttribute(DmlNames.AttributeValue, id)));
        ax.Add(WriteScaling(axis));
        ax.Add(new XElement(CmlNames.Delete, new XAttribute(DmlNames.AttributeValue, axis.IsVisible ? "0" : "1")));
        ax.Add(new XElement(CmlNames.AxisPosition, new XAttribute(DmlNames.AttributeValue, axis.Position ?? defaultPosition)));
        if (axis.HasMajorGridlines)
            ax.Add(new XElement(CmlNames.MajorGridlines));
        if (axis.HasMinorGridlines)
            ax.Add(new XElement(CmlNames.MinorGridlines));
        if (!string.IsNullOrEmpty(axis.Title))
            ax.Add(WriteTitle(axis.Title, false));
        if (!string.IsNullOrEmpty(axis.NumberFormat))
            ax.Add(new XElement(CmlNames.NumberFormat, new XAttribute(CmlNames.AttributeFormatCode, axis.NumberFormat), new XAttribute("sourceLinked", "0")));
        return ax;
    }

    private static XElement WriteCategoryAxis(ChartType type, ChartAxis axis)
    {
        var catPos = type is ChartType.BarClustered or ChartType.BarStacked or ChartType.BarFullStacked ? CmlNames.AxisPositionLeft : CmlNames.AxisPositionBottom;
        var ax = WriteAxisStart(CmlNames.CategoryAxis, CategoryAxisId, axis, catPos);
        ax.Add(new XElement(CmlNames.CrossAxis, new XAttribute(DmlNames.AttributeValue, ValueAxisId)));
        return ax;
    }

    private static XElement WriteValueAxis(ChartType type, ChartAxis axis)
    {
        var valPos = type is ChartType.BarClustered or ChartType.BarStacked or ChartType.BarFullStacked ? CmlNames.AxisPositionBottom : CmlNames.AxisPositionLeft;
        var ax = WriteAxisStart(CmlNames.ValueAxis, ValueAxisId, axis, valPos);
        ax.Add(new XElement(CmlNames.CrossAxis, new XAttribute(DmlNames.AttributeValue, CategoryAxisId)));
        if (axis.MajorUnit is { } mu)
            ax.Add(new XElement(CmlNames.MajorUnit, new XAttribute(DmlNames.AttributeValue, Num(mu))));
        if (axis.MinorUnit is { } nu)
            ax.Add(new XElement(CmlNames.MinorUnit, new XAttribute(DmlNames.AttributeValue, Num(nu))));
        return ax;
    }

    private static XElement WriteScaling(ChartAxis axis)
    {
        var scaling = new XElement(
            CmlNames.Scaling,
            new XElement(
                CmlNames.Orientation,
                new XAttribute(DmlNames.AttributeValue, CmlNames.OrientationMinMax)
            )
        );
        if (axis.Maximum is { } max)
            scaling.Add(new XElement(CmlNames.ScaleMaximum, new XAttribute(DmlNames.AttributeValue, Num(max))));
        if (axis.Minimum is { } min)
            scaling.Add(new XElement(CmlNames.ScaleMinimum, new XAttribute(DmlNames.AttributeValue, Num(min))));
        return scaling;
    }

    private static XElement WriteLegend(ChartLegend legend)
    {
        var posVal = legend.Position switch
        {
            ChartLegendPosition.Top => "t",
            ChartLegendPosition.Left => "l",
            ChartLegendPosition.Right => "r",
            ChartLegendPosition.TopRight => "tr",
            _ => "b"
        };
        return new XElement(
            CmlNames.Legend,
            new XElement(CmlNames.LegendPosition, new XAttribute(DmlNames.AttributeValue, posVal)),
            new XElement(
                CmlNames.Overlay,
                new XAttribute(DmlNames.AttributeValue, legend.IsOverlay ? "1" : "0")
            )
        );
    }

    private static string Num(double value) => value.ToString(CultureInfo.InvariantCulture);
}
