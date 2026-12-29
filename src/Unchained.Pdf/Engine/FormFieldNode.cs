using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;

namespace Unchained.Pdf.Engine;

/// <summary>A field that holds a value (ISO 32000-1 §12.7.3), with the widgets that show it. Direct objects have the number 0.</summary>
internal sealed record FormFieldNode(int Number, PdfDictionary Dict, string Name, IReadOnlyList<(int Number, PdfDictionary Dict)> Widgets)
{
    /// <summary>
    ///     Reads the field tree in document order. Kids with a name are fields of their own, kids without one are
    ///     widgets of the same field (§12.7.3.2).
    /// </summary>
    internal static List<FormFieldNode> ReadAll(PdfDocumentCore core)
    {
        var result = new List<FormFieldNode>();
        var seen = new HashSet<int>();
        var pending = new Stack<((int Number, PdfDictionary Dict) Field, string Parent)>();
        Push(core.ResolveDict(core.Catalog[PdfName.AcroForm])?[PdfName.Fields], string.Empty);
        while (pending.TryPop(out var next))
        {
            var (number, dict) = next.Field;
            if (number != 0 && !seen.Add(number))
                continue;

            var name = string.Join('.', new[] { next.Parent, (core.ResolveAny(dict[PdfName.T]) as PdfString)?.ToText() }.Where(static n => !string.IsNullOrEmpty(n)));
            var kids = Resolve(dict[PdfName.Kids]);
            if (kids.Any(static k => k.Dict[PdfName.T] is not null))
                Push(dict[PdfName.Kids], name);
            else
                result.Add(new FormFieldNode(number, dict, name, kids.Count == 0 ? [next.Field] : kids));
        }

        return result;

        void Push(PdfObject? fields, string parent)
        {
            foreach (var field in Enumerable.Reverse(Resolve(fields)))
                pending.Push((field, parent));
        }

        List<(int Number, PdfDictionary Dict)> Resolve(PdfObject? array) =>
        [
            .. (core.ResolveAny(array) as PdfArray)?.Elements
               .Select(e => ((e as PdfIndirectReference)?.ObjectNumber ?? 0, core.ResolveDict(e)!))
               .Where(static e => e.Item2 is not null) ?? []
        ];
    }

    /// <summary>The choices of the field: the value that is stored, and the text that is shown (§12.7.4.4).</summary>
    internal IReadOnlyList<(string Export, string Display)> GetOptions(PdfDocumentCore core) =>
    [
        .. (core.ResolveAny(core.GetInherited(Dict, PdfName.Get("Opt"))) as PdfArray)?.Elements.Select(e => core.ResolveAny(e) switch
            {
                PdfArray { Count: >= 2 } pair => (Text(pair[0]), Text(pair[1])),
                var single => (Text(single), Text(single))
            }
        ) ?? []
    ];

    /// <summary>The value as text: none, one, or the selection of a list (§12.7.4.4, Table 231).</summary>
    internal IReadOnlyList<string> GetValues(PdfDocumentCore core) => core.GetInherited(Dict, PdfName.V) switch
    {
        PdfString s => [s.ToText()],
        PdfName n => [n.Value],
        PdfStream s => [new PdfString(core.DecodeStream(s).ToArray()).ToText()],
        PdfArray a => [.. a.Elements.Select(e => Text(core.ResolveAny(e)))],
        _ => []
    };

    private static string Text(PdfObject? value) => (value as PdfString)?.ToText() ?? (value as PdfName)?.Value ?? string.Empty;
}
