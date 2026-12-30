using System.Globalization;
using System.Xml.Linq;
using Unchained.Ooxml.Opc;
using Unchained.Ooxml.Xml;
using Unchained.Xlsx.Abstractions;
using Unchained.Xlsx.Core.Xml;
using Unchained.Xlsx.Pivot;
using Unchained.Xlsx.Worksheets;

namespace Unchained.Xlsx.Writing;

internal static partial class WorkbookWriter
{
    // Pivot tables span three parts each (table definition, cache definition, cache records) plus a
    // workbook-level <pivotCaches> registration. Identities are assigned, then parts + relationships
    // are written; the workbook part registration is handled in WriteWorkbookPart via UpdatePivotCaches().

    private static void WritePivotParts(OpcPackage package, ISpreadsheetDocument document)
    {
        var pivots = CollectPivots(document);
        if (pivots.Count == 0)
            return;

        var usedUris = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var nextTable = 1;
        var nextCache = 1;
        var nextRecords = 1;

        foreach (var (sheet, pivot) in pivots)
        {
            if (string.IsNullOrEmpty(pivot.TablePartUri))
                pivot.TablePartUri = NextPartUri(package, usedUris, ref nextTable, "/xl/pivotTables/pivotTable", ".xml");
            if (string.IsNullOrEmpty(pivot.CacheDefinitionUri))
                pivot.CacheDefinitionUri = NextPartUri(package, usedUris, ref nextCache, "/xl/pivotCache/pivotCacheDefinition", ".xml");
            if (string.IsNullOrEmpty(pivot.CacheRecordsUri))
                pivot.CacheRecordsUri = NextPartUri(package, usedUris, ref nextRecords, "/xl/pivotCache/pivotCacheRecords", ".xml");

            // 1. Cache records part.
            _ = package.AddOrReplacePart(pivot.CacheRecordsUri, SmlNames.ContentTypePivotCacheRecords, PivotWriter.WriteCacheRecords(pivot));

            // 2. Cache definition part + def → records relationship.
            const string recordsRelId = "rId1";
            _ = package.AddOrReplacePart(
                pivot.CacheDefinitionUri,
                SmlNames.ContentTypePivotCacheDefinition,
                PivotWriter.WriteCacheDefinition(pivot, recordsRelId)
            );
            package.ClearRelationships(pivot.CacheDefinitionUri);
            package.AddRelationship(
                pivot.CacheDefinitionUri,
                recordsRelId,
                SmlNames.RelTypePivotCacheRecords,
                OpcPackage.GetRelativeUri(pivot.CacheDefinitionUri, pivot.CacheRecordsUri)
            );

            // 3. Table definition part + table → cacheDefinition relationship.
            _ = package.AddOrReplacePart(pivot.TablePartUri, SmlNames.ContentTypePivotTable, PivotWriter.WriteTableDefinition(pivot));
            package.ClearRelationships(pivot.TablePartUri);
            pivot.CacheDefinitionRelId = "rId1";
            package.AddRelationship(
                pivot.TablePartUri,
                pivot.CacheDefinitionRelId,
                SmlNames.RelTypePivotCacheDefinition,
                OpcPackage.GetRelativeUri(pivot.TablePartUri, pivot.CacheDefinitionUri)
            );

            // 4. Worksheet → pivot table relationship.
            if (string.IsNullOrEmpty(pivot.TableRelationshipId))
                pivot.TableRelationshipId = package.NextFreeRelId(sheet.PartUri, "rIdPv");
            EnsureRelationship(
                package,
                sheet.PartUri,
                pivot.TableRelationshipId,
                SmlNames.RelTypePivotTable,
                OpcPackage.GetRelativeUri(sheet.PartUri, pivot.TablePartUri)
            );
        }
    }

    /// <summary>
    ///     Registers the pivot caches of the pivot tables that were read or added. The entries of the other
    ///     ones stay as loaded; an entry without a cache definition is dropped.
    /// </summary>
    private static void UpdatePivotCaches(XElement caches, OpcPackage package, ISpreadsheetDocument document)
    {
        var workbookPart = package.GetPart(WorkbookUri);
        foreach (var cache in caches.Elements().ToList())
        {
            if (package.TryGetPart(CacheUri((string?)cache.Attribute(RelationshipNames.Id))) == null)
                cache.Remove();
        }

        foreach (var (_, pivot) in CollectPivots(document))
        {
            // Several pivot tables can share one cache.
            if (caches.Elements().Any(c => CacheUri((string?)c.Attribute(RelationshipNames.Id)).Equals(pivot.CacheDefinitionUri, StringComparison.OrdinalIgnoreCase)))
                continue;

            var relId = package.NextFreeRelId(WorkbookUri, RelationshipNames.IdPrefix);
            package.AddRelationship(
                WorkbookUri,
                relId,
                SmlNames.RelTypePivotCacheDefinition,
                RelativeToWorkbook(pivot.CacheDefinitionUri)
            );
            caches.Add(
                new XElement(
                    SmlNames.PivotCache,
                    new XAttribute(SmlNames.AttributeCacheId, pivot.CacheId.ToString(CultureInfo.InvariantCulture)),
                    new XAttribute(RelationshipNames.Id, relId)
                )
            );
        }

        return;

        string CacheUri(string? relId) =>
            relId != null && workbookPart.FindRelationshipById(relId) is { } rel ? workbookPart.ResolveUri(rel.TargetUri) : string.Empty;
    }

    private static List<(Worksheet Sheet, PivotTable Pivot)> CollectPivots(ISpreadsheetDocument document)
    {
        var result = new List<(Worksheet, PivotTable)>();
        foreach (var sheet in document.Sheets.Where(static sheet => sheet.PivotTablesMaterialised))
            result.AddRange(sheet.PivotTablesOrNull?.All.Select(pivot => (sheet, pivot)) ?? []);

        return result;
    }
}
