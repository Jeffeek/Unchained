using System.Globalization;
using System.Xml.Linq;
using Unchained.Ooxml.Opc;
using Unchained.Ooxml.Properties;
using Unchained.Ooxml.Xml;
using Unchained.Xlsx.Abstractions;
using Unchained.Xlsx.Core.Xml;
using Unchained.Xlsx.Engine;
using Unchained.Xlsx.Models;
using Unchained.Xlsx.Models.Sheets;
using Unchained.Xlsx.Styles;

namespace Unchained.Xlsx.Writing;

/// <summary>
///     Serializes a <see cref="SpreadsheetDocument" /> back to an OPC package (<c>.xlsx</c>) byte
///     array. When the document was loaded from a package, all parts Unchained does not model are
///     preserved verbatim; only <c>workbook.xml</c>, its relationships, the worksheet parts, and the
///     document properties are regenerated from the model. A freshly created document is written as a
///     minimal but valid package from scratch.
/// </summary>
internal static partial class WorkbookWriter
{
    private const string WorkbookUri = "/xl/workbook.xml";
    private const string StylesUri = "/xl/styles.xml";

    // ── sharedStrings.xml ──────────────────────────────────────────────────────

    private const string SharedStringsUri = "/xl/sharedStrings.xml";

    public static byte[] Write(SpreadsheetDocument document, XlsxSaveOptions options)
    {
        var package = document.Package ?? CreateMinimalPackage();

        AssignSheetIdentities(package, document);
        AssignTableIdentities(package, document);
        AssignDrawingIdentities(package, document);
        WriteWorksheetParts(package, document);
        WriteTableParts(package, document);
        WriteDrawingParts(package, document);
        WritePivotParts(package, document);
        RemoveOrphanedWorksheetParts(package, document);
        WriteSharedStrings(package, document);
        WriteWorkbookRelationships(package, document);
        WriteWorkbookPart(package, document, options);
        WriteProperties(package, document);
        WriteStylesPart(package, document);

        return package.Save();
    }

    // ── Sheet identity assignment ───────────────────────────────────────────────

    private static void AssignSheetIdentities(OpcPackage package, ISpreadsheetDocument document)
    {
        var usedUris = new HashSet<string>(
            document.Sheets.Where(static s => !string.IsNullOrEmpty(s.PartUri)).Select(static s => s.PartUri),
            StringComparer.OrdinalIgnoreCase
        );

        var nextSheet = 1;
        var nextRel = 1;
        var usedRelIds = new HashSet<string>(
            document.Sheets.Where(static s => !string.IsNullOrEmpty(s.RelationshipId))
                .Select(static s => s.RelationshipId)
                .Concat(package.GetRelationships(WorkbookUri).Select(static r => r.Id)),
            StringComparer.Ordinal
        );

        foreach (var sheet in document.Sheets)
        {
            if (string.IsNullOrEmpty(sheet.PartUri))
            {
                sheet.PartUri = NextPartUri(package, usedUris, ref nextSheet, "/xl/worksheets/sheet", ".xml");
            }

            if (!string.IsNullOrEmpty(sheet.RelationshipId))
                continue;

            string relId;
            do
                relId = $"rId{nextRel++}";
            while (!usedRelIds.Add(relId));
            sheet.RelationshipId = relId;
        }
    }

    private static string NextPartUri(OpcPackage package, HashSet<string> usedUris, ref int next, string prefix, string extension)
    {
        string uri;
        do
            uri = $"{prefix}{next++}{extension}";
        while (!usedUris.Add(uri) || package.TryGetPart(uri) != null);
        return uri;
    }

    private static void WriteWorksheetParts(OpcPackage package, ISpreadsheetDocument document)
    {
        foreach (var sheet in document.Sheets)
        {
            // Preserve the existing part's relationships (drawings, hyperlinks, comments, tables)
            // across the content replacement; AddOrReplacePart creates a fresh part with none.
            var existing = package.TryGetPart(sheet.PartUri);
            var preservedRels = existing?.Relationships.ToList() ?? [];

            var bytes = WorksheetWriter.Write(sheet);
            _ = package.AddOrReplacePart(sheet.PartUri, SmlNames.ContentTypeWorksheet, bytes);

            foreach (var rel in preservedRels)
                package.AddRelationship(sheet.PartUri, rel.Id, rel.RelationshipType, rel.TargetUri, rel.IsExternal);
        }
    }

    // ── Tables (ListObjects) ────────────────────────────────────────────────────

    private static void AssignTableIdentities(OpcPackage package, ISpreadsheetDocument document)
    {
        var nextTableNumber = 1;
        var usedUris = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var sheet in document.Sheets)
        {
            if (!sheet.TablesMaterialised)
                continue;

            var sheetRelIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var table in sheet.TablesOrNull!.All)
            {
                if (string.IsNullOrEmpty(table.PartUri))
                {
                    table.PartUri = NextPartUri(package, usedUris, ref nextTableNumber, "/xl/tables/table", ".xml");
                }
                else
                    _ = usedUris.Add(table.PartUri);

                if (string.IsNullOrEmpty(table.RelationshipId))
                {
                    var n = 1;
                    string relId;
                    do
                        relId = $"rIdTbl{n++}";
                    while (!sheetRelIds.Add(relId));
                    table.RelationshipId = relId;
                }
                else
                    _ = sheetRelIds.Add(table.RelationshipId);
            }
        }
    }

    private static void WriteTableParts(OpcPackage package, ISpreadsheetDocument document)
    {
        foreach (var sheet in document.Sheets)
        {
            if (!sheet.TablesMaterialised)
                continue;

            foreach (var table in sheet.TablesOrNull!.All)
            {
                _ = package.AddOrReplacePart(table.PartUri, SmlNames.ContentTypeTable, TableWriter.Write(table));

                EnsureRelationship(package, sheet.PartUri, table.RelationshipId, SmlNames.RelTypeTable, RelativeToSheet(table.PartUri));
            }
        }
    }

    private static string RelativeToSheet(string tableUri) =>
        tableUri.StartsWith("/xl/", StringComparison.OrdinalIgnoreCase)
            ? "../" + tableUri["/xl/".Length..]
            : tableUri;

    private static void RemoveOrphanedWorksheetParts(OpcPackage package, ISpreadsheetDocument document)
    {
        var live = new HashSet<string>(document.Sheets.Select(static s => s.PartUri), StringComparer.OrdinalIgnoreCase);
        var orphans = package.Parts
            .Where(static p => p.ContentType.Equals(SmlNames.ContentTypeWorksheet, StringComparison.Ordinal))
            .Where(p => !live.Contains(p.Uri))
            .Select(static p => p.Uri)
            .ToList();

        foreach (var uri in orphans)
            package.RemovePart(uri);
    }

    private static void WriteSharedStrings(OpcPackage package, SpreadsheetDocument document)
    {
        var table = document.SharedStrings;

        // Only (re)write when entries changed or the part already exists; an untouched empty table
        // needs no part.
        if (!table.IsDirty && package.TryGetPart(SharedStringsUri) == null)
            return;

        _ = package.AddOrReplacePart(SharedStringsUri, SmlNames.ContentTypeSharedStrings, table.Serialize());
    }

    // ── workbook.xml ─────────────────────────────────────────────────────────

    private static void WriteWorkbookPart(OpcPackage package, ISpreadsheetDocument document, XlsxSaveOptions options)
    {
        var workbookPart = package.GetPart(WorkbookUri);
        var root = new XElement(OoXmlHelper.ParseXml(workbookPart.Data).Root!);

        WriteDateSystem(root, document);
        WriteSheetList(root, document);
        WriteDefinedNames(root, document);
        WriteWorkbookProtection(root, document);
        WriteCalcPr(root, options);

        // <pivotCaches> registers each pivot cache + adds workbook → cacheDefinition relationships, whose
        // IDs must not repeat those of WriteWorkbookRelationships, which ran before. Per CT_Workbook, pivotCaches
        // comes AFTER calcPr (…definedNames → calcPr → oleSize → customWorkbookViews → pivotCaches…).
        var existingCaches = root.Child(SmlNames.PivotCaches);
        var pivotCaches = existingCaches ?? new XElement(SmlNames.PivotCaches);
        UpdatePivotCaches(pivotCaches, package, document);
        if (!pivotCaches.HasElements)
            existingCaches?.Remove();
        else if (existingCaches == null)
        {
            var afterAnchor = root.Child(SmlNames.CalcPr)
                              ?? root.Child(SmlNames.DefinedNames)
                              ?? root.Child(SmlNames.Sheets);
            if (afterAnchor != null)
                afterAnchor.AddAfterSelf(pivotCaches);
            else
                root.Add(pivotCaches);
        }

        // Replacing the part would drop its relationships.
        workbookPart.Data = root.ToPartBytes();
    }

    private static XElement CreateWorkbookRoot() =>
        new(
            SmlNames.Workbook,
            new XAttribute("xmlns", SmlNames.X.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "r", SmlNames.R.NamespaceName)
        );

    private static void WriteDateSystem(XElement root, ISpreadsheetDocument document)
    {
        var workbookPr = root.Child(SmlNames.WorkbookPr);
        if (!document.Date1904)
        {
            // 1900 is the default; drop a redundant date1904="0" only, keep other attributes.
            workbookPr?.Attribute("date1904")?.Remove();
            return;
        }

        if (workbookPr == null)
        {
            workbookPr = new XElement(SmlNames.WorkbookPr);
            root.AddFirst(workbookPr);
        }

        workbookPr.SetAttributeValue("date1904", "1");
    }

    private static void WriteSheetList(XElement root, ISpreadsheetDocument document)
    {
        root.Child(SmlNames.Sheets)?.Remove();

        var sheets = new XElement(SmlNames.Sheets);
        foreach (var sheet in document.Sheets)
        {
            var element = new XElement(
                SmlNames.Sheet,
                new XAttribute(SmlNames.AttributeName, sheet.Name),
                new XAttribute("sheetId", sheet.SheetId.ToString(CultureInfo.InvariantCulture)),
                new XAttribute(RelationshipNames.Id, sheet.RelationshipId)
            );

            if (sheet.State != SheetState.Visible)
                element.SetAttributeValue(SmlNames.AttributeState, sheet.State == SheetState.Hidden ? "hidden" : "veryHidden");

            sheets.Add(element);
        }

        // <sheets> follows workbookPr/fileVersion/bookViews; inserting after the last of those
        // (or first) keeps a schema-valid ordering for the common case.
        var anchor = root.Child(SmlNames.BookViews)
                     ?? root.Child(SmlNames.WorkbookPr)
                     ?? root.Child(SmlNames.FileVersion);
        if (anchor != null)
            anchor.AddAfterSelf(sheets);
        else
            root.AddFirst(sheets);
    }

    private static void WriteDefinedNames(XElement root, ISpreadsheetDocument document)
    {
        root.Child(SmlNames.DefinedNames)?.Remove();

        var names = document.DefinedNames.All;
        if (names.Count == 0)
            return;

        var definedNames = new XElement(SmlNames.DefinedNames);
        foreach (var name in names)
        {
            var element = new XElement(
                SmlNames.DefinedName,
                new XAttribute(SmlNames.AttributeName, name.Name),
                name.Formula
            );

            if (name.LocalSheetId is { } sheetId)
                element.SetAttributeValue("localSheetId", sheetId.ToString(CultureInfo.InvariantCulture));
            if (!string.IsNullOrEmpty(name.Comment))
                element.SetAttributeValue("comment", name.Comment);
            if (name.IsHidden)
                element.SetAttributeValue(SmlNames.AttributeHidden, "1");

            definedNames.Add(element);
        }

        // <definedNames> follows <sheets>.
        var sheets = root.Child(SmlNames.Sheets);
        if (sheets != null)
            sheets.AddAfterSelf(definedNames);
        else
            root.Add(definedNames);
    }

    private static void WriteWorkbookProtection(XElement root, ISpreadsheetDocument document)
    {
        root.Child(SmlNames.WorkbookProtection)?.Remove();

        var protection = document.Protection;
        if (!protection.IsProtected)
            return;

        var element = new XElement(SmlNames.WorkbookProtection);
        if (protection.LockStructure)
            element.SetAttributeValue("lockStructure", "1");
        if (protection.LockWindows)
            element.SetAttributeValue("lockWindows", "1");
        if (protection.PasswordHash != null)
            element.SetAttributeValue("workbookPassword", protection.PasswordHash);

        // <workbookProtection> follows <fileVersion>/<workbookPr> and precedes <bookViews>/<sheets>.
        var anchor = root.Child(SmlNames.Sheets);
        if (anchor != null)
            anchor.AddBeforeSelf(element);
        else
            root.AddFirst(element);
    }

    private static void WriteCalcPr(XElement root, XlsxSaveOptions options)
    {
        if (!options.RecalcAll)
            return;

        var calcPr = root.Child(SmlNames.CalcPr);
        if (calcPr == null)
        {
            calcPr = new XElement(SmlNames.CalcPr);
            root.Add(calcPr);
        }

        calcPr.SetAttributeValue("fullCalcOnLoad", "1");
    }

    // ── workbook.xml.rels ──────────────────────────────────────────────────────

    private static void WriteWorkbookRelationships(OpcPackage package, ISpreadsheetDocument document)
    {
        var workbookPart = package.GetPart(WorkbookUri);

        // Preserve every relationship that is not written here (theme, pivotCache, externalLink, …);
        // worksheet rels are rebuilt from the live sheet list. A calculation chain that names a cell
        // without a formula makes the file corrupt; spreadsheet applications rebuild a missing one.
        var sheetRelIds = document.Sheets.Select(static s => s.RelationshipId).ToHashSet(StringComparer.Ordinal);
        var preserved = workbookPart.Relationships
            .Where(r => !sheetRelIds.Contains(r.Id))
            .Where(static r => r.RelationshipType
                is not (SmlNames.RelTypeWorksheet or SmlNames.RelTypeStyles or SmlNames.RelTypeSharedStrings or SmlNames.RelTypeCalcChain)
            )
            .ToList();
        if (workbookPart.FindRelationship(SmlNames.RelTypeCalcChain) is { } calcChain)
            package.RemovePart(workbookPart.ResolveUri(calcChain.TargetUri));

        package.ClearRelationships(WorkbookUri);

        foreach (var sheet in document.Sheets)
        {
            var target = RelativeToWorkbook(sheet.PartUri);
            package.AddRelationship(WorkbookUri, sheet.RelationshipId, SmlNames.RelTypeWorksheet, target);
        }

        foreach (var rel in preserved)
            package.AddRelationship(WorkbookUri, rel.Id, rel.RelationshipType, rel.TargetUri, rel.IsExternal);

        EnsureWorkbookRelationship(package, workbookPart, SmlNames.RelTypeStyles, "styles.xml");
        if (package.TryGetPart(SharedStringsUri) != null)
            EnsureWorkbookRelationship(package, workbookPart, SmlNames.RelTypeSharedStrings, "sharedStrings.xml");
    }

    private static void EnsureWorkbookRelationship(OpcPackage package, OpcPart workbookPart, string relType, string target)
    {
        if (workbookPart.FindRelationship(relType) != null)
            return;

        package.AddRelationship(WorkbookUri, package.NextFreeRelId(WorkbookUri, RelationshipNames.IdPrefix), relType, target);
    }

    private static string RelativeToWorkbook(string sheetUri) => OpcPackage.GetRelativeUri(WorkbookUri, sheetUri);

    // ── styles.xml ─────────────────────────────────────────────────────────────

    private static void WriteStylesPart(OpcPackage package, SpreadsheetDocument document)
    {
        // When the style book was materialised (loaded or mutated), serialize it. Otherwise keep the
        // existing raw part, or emit a minimal valid one for a fresh document.
        var styles = document.MaterialisedStyles;
        if (styles != null)
        {
            _ = package.AddOrReplacePart(StylesUri, SmlNames.ContentTypeStyles, StylesWriter.Write(styles));
            return;
        }

        if (package.TryGetPart(StylesUri) == null)
            _ = package.AddOrReplacePart(StylesUri, SmlNames.ContentTypeStyles, StylesWriter.Write(StyleBook.CreateDefault()));
    }

    // ── Minimal package for CreateBlank ─────────────────────────────────────────

    private static OpcPackage CreateMinimalPackage()
    {
        var package = OpcPackage.CreateEmpty();
        _ = package.AddOrReplacePart(WorkbookUri, SmlNames.ContentTypeWorkbook, EmptyWorkbookBytes());
        package.AddPackageRelationship("rId1", SmlNames.RelTypeOfficeDocument, "xl/workbook.xml");
        return package;
    }

    private static byte[] EmptyWorkbookBytes() =>
        CreateWorkbookRoot().ToPartBytes();

    // ── Document properties ──────────────────────────────────────────────────

    private static void WriteProperties(OpcPackage package, ISpreadsheetDocument document)
    {
        var props = document.Properties;

        PropertiesWriter.Write(package, props, static (pkg, innerProps) => PropertiesWriter.WriteApp(pkg, innerProps, "Unchained.Xlsx"));
    }
}
