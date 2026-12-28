using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;

namespace Unchained.Pdf.Rendering.Proprietary.Rendering;

/// <summary>Which layers of the document are visible in its default configuration (§8.11).</summary>
internal sealed class OptionalContent
{
    private const int MaxDepth = 20;

    private readonly PdfDocumentCore _core;
    private readonly HashSet<int> _exceptions;
    private readonly bool _isOnByDefault;

    internal OptionalContent(PdfDocumentCore core)
    {
        _core = core;
        var config = core.ResolveDict(core.ResolveDict(core.Catalog[PdfName.OCProperties])?[PdfName.D]);
        _isOnByDefault = (core.ResolveAny(config?["BaseState"]) as PdfName)?.Value != "OFF";
        _exceptions = [.. (core.ResolveAny(config?[_isOnByDefault ? "OFF" : "ON"]) as PdfArray)?.Elements.OfType<PdfIndirectReference>().Select(static r => r.ObjectNumber) ?? []];
    }

    /// <summary>Whether something that belongs to this group or membership dictionary is shown.</summary>
    internal bool IsVisible(PdfObject? content)
    {
        if (_core.ResolveDict(content) is not { } dict || _core.ResolveAny(dict[PdfName.Type]) is not PdfName { Value: "OCMD" })
            return IsOn(content);

        if (_core.ResolveAny(dict["VE"]) is PdfArray expression)
            return Evaluate(expression, 0);

        IReadOnlyList<PdfObject> groups = _core.ResolveAny(dict["OCGs"]) is PdfArray array ? array.Elements : dict["OCGs"] is { } single ? [single] : [];
        var states = groups.Where(g => _core.ResolveDict(g) is not null).Select(IsOn).ToList();
        return states.Count == 0 || (_core.ResolveAny(dict[PdfName.P]) as PdfName)?.Value switch
        {
            "AllOn" => states.TrueForAll(static s => s),
            "AnyOff" => states.Contains(false),
            "AllOff" => !states.Contains(true),
            _ => states.Contains(true)
        };
    }

    private bool IsOn(PdfObject? group) => group is not PdfIndirectReference reference || _exceptions.Contains(reference.ObjectNumber) != _isOnByDefault;

    private bool Evaluate(PdfObject? expression, int depth)
    {
        if (_core.ResolveAny(expression) is not PdfArray { Count: > 0 } array || depth > MaxDepth)
            return IsOn(expression);

        var operands = array.Elements.Skip(1);
        return (_core.ResolveAny(array[0]) as PdfName)?.Value switch
        {
            "And" => operands.All(o => Evaluate(o, depth + 1)),
            "Or" => operands.Any(o => Evaluate(o, depth + 1)),
            "Not" => !operands.Any(o => Evaluate(o, depth + 1)),
            _ => true
        };
    }
}
