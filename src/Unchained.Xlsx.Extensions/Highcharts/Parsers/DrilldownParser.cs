using Unchained.Ooxml.Charts;
using Unchained.Xlsx.Abstractions;
using Unchained.Xlsx.Drawings;
using Unchained.Xlsx.Extensions.Highcharts.Models;

namespace Unchained.Xlsx.Extensions.Highcharts;

/// <summary>Maps <c>options.Drilldown</c> using hybrid detection (auto + explicit).</summary>
internal sealed class DrilldownParser : IChartSectionParser
{
    public int Priority => 40;

    public void Configure(HighchartsConverter converter, ChartModel model, ChartDrawing chartDrawing, HighchartsOptions options)
    {
        var workbook = chartDrawing.Workbook;
        if (workbook is null) return;

        var drilldown = new Drilldown();
        var detected = DetectDrilldownFromWorkbook(workbook, model);

        foreach (var dd in detected)
        {
            if (dd.ParentSeriesName is null) continue;
            if (!drilldown.Series.ContainsKey(dd.ParentSeriesName))
                drilldown.Series[dd.ParentSeriesName] = new();
            drilldown.Series[dd.ParentSeriesName].Add(dd);
        }

        if (drilldown.Series.Count > 0)
            options.Drilldown = drilldown;
    }

    private static List<DrilldownSeries> DetectDrilldownFromWorkbook(
        ISpreadsheetDocument workbook, ChartModel model)
    {
        var results = new List<DrilldownSeries>();

        foreach (var sheet in workbook.Sheets)
        {
            var sheetName = sheet.Name;

            // Heuristic: "ParentName Detail" or "ParentName-Child" or "ParentName.Child"
            foreach (var parentSeries in model.Data.Series)
            {
                var parentName = parentSeries.Name;
                if (string.IsNullOrEmpty(parentName)) continue;

                if (MatchesNamingConvention(sheetName, parentName))
                {
                    results.Add(new DrilldownSeries
                    {
                        ParentSeriesName = parentName,
                        ChildSheetName = sheetName,
                        Title = sheetName
                    });
                }
            }
        }

        return results;
    }

    private static bool MatchesNamingConvention(string sheetName, string parentName)
    {
        // "Parent Detail" — space-separated
        if (sheetName.StartsWith(parentName, StringComparison.OrdinalIgnoreCase)
            && sheetName.Length > parentName.Length
            && char.IsWhiteSpace(sheetName[parentName.Length]))
            return true;

        // "Parent-Child" or "Parent.Child"
        if (sheetName.StartsWith(parentName, StringComparison.OrdinalIgnoreCase)
            && sheetName.Length > parentName.Length)
        {
            var sep = sheetName[parentName.Length];
            return sep == '-' || sep == '.';
        }

        return false;
    }
}
