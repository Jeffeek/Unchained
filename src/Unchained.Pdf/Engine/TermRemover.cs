using System.Text;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Engine;

/// <summary>Finds terms in the whole document: on pages, in appearances, strings, metadata and attached files. On request it removes them.</summary>
internal sealed class TermRemover
{
    private const int MaxContext = 120;

    // Other objects refer to these values, so a change would break the file.
    private static readonly HashSet<string> Names = [PdfName.T.Value, "Dest", "D", "Names", "Limits", "IDS", "URLS"];

    // Binary values and font settings.
    private static readonly HashSet<string> NoText = [PdfName.ID.Value, "O", "U", "OE", "UE", "Perms", "DA", "Cert", "ByteRange", "CheckSum", "Panose"];

    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

    private readonly ObjectGraphBuilder _builder;
    private readonly Dictionary<int, PdfObject> _changed = [];
    private readonly PdfDocumentCore _core;
    private readonly IReadOnlyList<PdfIndirectObject> _existing;
    private readonly Dictionary<PdfDictionary, int> _pageOf = new(ReferenceEqualityComparer.Instance);
    private readonly bool _remove;
    private readonly IReadOnlyList<string> _terms;
    private readonly Dictionary<int, (RedactionPlace Place, string Name)> _textStreams = [];

    /// <param name="document">The document after the regions were redacted.</param>
    /// <param name="terms">The words or phrases.</param>
    /// <param name="covered">Pages whose second content stream is the cover, which has to stay separate.</param>
    /// <param name="remove">Whether to remove what is found.</param>
    internal TermRemover(PdfDocumentAdapter document, IReadOnlyList<string> terms, ICollection<int> covered, bool remove)
    {
        _core = document.Core;
        _terms = terms;
        _remove = remove;
        (_existing, var max) = MutationHelper.CollectWithMax(document);
        _builder = new ObjectGraphBuilder(max + 1);

        for (var number = 1; number <= _core.PageCount; number++)
            SearchPage(number, covered.Contains(number));
        FindTextStreams();
        foreach (var o in _existing.Where(static o => o.Value is PdfDictionary d && d[PdfName.AP] is not null))
            SearchAppearance(((PdfDictionary)o.Value)[PdfName.AP], PlaceOf(o, (PdfDictionary)o.Value), PageOf((PdfDictionary)o.Value));
        foreach (var o in _existing)
            SearchObject(o);
    }

    internal List<RedactionOccurrence> Occurrences { get; } = [];
    internal List<string> NotSearched { get; } = [];
    internal HashSet<int> Replaced { get; } = [];
    internal bool HasChanges => _changed.Count > 0;

    internal List<PdfIndirectObject> Objects =>
    [
        .. _existing.Select(o => _changed.TryGetValue(o.ObjectNumber, out var value) ? new PdfIndirectObject(o.ObjectNumber, 0, value) : o),
        .. _builder.Objects
    ];

    // ── Drawn text ────────────────────────────────────────────────────────────────

    private void SearchPage(int number, bool isCovered)
    {
        var page = _core.GetPage(number);
        foreach (var annotation in _core.ResolveAnnots(page)?.Elements.Select(_core.ResolveDict).OfType<PdfDictionary>() ?? [])
            _pageOf[annotation] = number;

        var contents = isCovered ? page[PdfName.Contents] as PdfArray : null;
        var source = contents is null ? page[PdfName.Contents] : contents[0];
        var picked = Pick(redactor => redactor.RewritePage(page, source), RedactionPlace.Page, number, $"text on page {number}");
        if (picked is not var (redactor, (content, resources)) || _existing.FirstOrDefault(o => ReferenceEquals(o.Value, page)) is not { } pageObject)
            return;

        Replaced.UnionWith(redactor.Replaced);
        var stream = _builder.Add(ContentRedactor.Compress(new PdfDictionary(), content)).ToReference();
        _changed[pageObject.ObjectNumber] = new PdfDictionary(
            new Dictionary<string, PdfObject>((ContentRedactor.Without(page, "Thumb", "PieceInfo") ?? page).Entries)
            {
                [PdfName.Resources.Value] = resources,
                [PdfName.Contents.Value] = contents is null ? stream : new PdfArray([stream, contents[1]])
            }
        );
    }

    private void SearchAppearance(PdfObject? value, RedactionPlace place, int? page)
    {
        var entry = _core.ResolveAny(value);
        if (entry is PdfDictionary states)
        {
            foreach (var state in states.Entries.Values)
                SearchAppearance(state, place, page);
        }

        if (entry is not PdfStream form || value is not PdfIndirectReference reference || _changed.ContainsKey(reference.ObjectNumber))
            return;

        var picked = Pick(redactor => redactor.RewriteAppearance(form), place, page, page is null ? "an appearance" : $"an appearance on page {page}");
        if (picked is not var (redactor, copy) || copy is null)
            return;

        Replaced.UnionWith(redactor.Replaced);
        _changed[reference.ObjectNumber] = copy;
    }

    // Reads all glyphs first, and then writes the content again without those of the terms.
    private (ContentRedactor Redactor, T Result)? Pick<T>(Func<ContentRedactor, T> rewrite, RedactionPlace place, int? page, string name)
    {
        var reader = new ContentRedactor(_core, _builder, []);
        try
        {
            _ = rewrite(reader);
        }
        catch (Exception e) when (e is PdfException or InvalidDataException or NotSupportedException)
        {
            NotSearched.Add($"{name}: {e.Message}");
            return null;
        }

        if (reader.HasUnknownText)
            NotSearched.Add($"{name}: some of it is in an encoding that is not supported");

        var (text, glyphs) = ShownText.Join(reader.Shown);
        var picked = new HashSet<int>();
        foreach (var (start, end) in Report(text, place, page, _remove))
            picked.UnionWith(glyphs[start..end]);
        if (!_remove || picked.Count == 0)
            return null;

        var writer = new ContentRedactor(_core, _builder, []) { Picked = picked };
        return (writer, rewrite(writer));
    }

    // ── Strings and text streams ──────────────────────────────────────────────────

    private void FindTextStreams()
    {
        foreach (var dict in _existing.Select(o => _core.ResolveDictOrStreamDict(o.Value)).OfType<PdfDictionary>())
        {
            foreach (var file in _core.ResolveDict(dict[PdfName.EF])?.Entries.Values.OfType<PdfIndirectReference>() ?? [])
                _textStreams[file.ObjectNumber] = (RedactionPlace.Attachment, (_core.ResolveAny(dict[PdfName.UF] ?? dict[PdfName.F]) as PdfString)?.ToText() ?? "without a name");
            if (dict["JS"] is PdfIndirectReference script)
                _textStreams[script.ObjectNumber] = (RedactionPlace.Other, "a script");
        }

        foreach (var o in _existing.Where(static o => o.Value is PdfStream s && s.Dictionary.IsType(PdfName.Metadata.Value)))
            _textStreams[o.ObjectNumber] = (RedactionPlace.Metadata, "metadata");
    }

    private void SearchObject(PdfIndirectObject o)
    {
        var dict = _core.ResolveDictOrStreamDict(o.Value);
        var place = PlaceOf(o, dict);
        var page = PageOf(dict);
        var value = _changed.GetValueOrDefault(o.ObjectNumber, o.Value);
        var edited = Edit(value, null, place, page);
        if (value is PdfStream stream && _textStreams.TryGetValue(o.ObjectNumber, out var kind) && EditText(stream, kind) is { } data)
            edited = data;
        if (!ReferenceEquals(edited, value))
            _changed[o.ObjectNumber] = edited;
    }

    private int? PageOf(PdfDictionary? annotation) => annotation is not null && _pageOf.TryGetValue(annotation, out var number) ? number : null;

    private RedactionPlace PlaceOf(PdfIndirectObject o, PdfDictionary? dict) => dict switch
    {
        _ when _core.Trailer[PdfName.Info] is PdfIndirectReference info && info.ObjectNumber == o.ObjectNumber => RedactionPlace.Metadata,
        null => RedactionPlace.Other,
        _ when dict.IsSubtype(PdfName.Widget.Value) || dict[PdfName.FT] is not null || (dict[PdfName.T] is not null && dict[PdfName.S] is null && dict[PdfName.Rect] is null) => RedactionPlace.FormField,
        _ when dict[PdfName.Rect] is not null && dict[PdfName.Subtype] is not null => RedactionPlace.Annotation,
        _ when dict[PdfName.Title] is not null && dict[PdfName.Parent] is not null => RedactionPlace.Bookmark,
        _ when dict[PdfName.EF] is not null || dict.IsType("EmbeddedFile") => RedactionPlace.Attachment,
        _ => RedactionPlace.Other
    };

    // Returns the same object when nothing changes.
    private PdfObject Edit(PdfObject value, string? key, RedactionPlace place, int? page)
    {
        switch (value)
        {
            case PdfString text:
            {
                var plain = text.ToText();
                var canChange = _remove && (key is null || !Names.Contains(key));
                var found = Report(plain, place, page, canChange);
                return found.Count > 0 && canChange ? PdfString.FromText(Cut(plain, found)) : value;
            }
            case PdfArray array:
            {
                var items = array.Elements.Select(e => Edit(e, key, place, page)).ToList();
                return items.Where((item, i) => !ReferenceEquals(item, array[i])).Any() ? new PdfArray(items) : value;
            }
            case PdfDictionary dict:
            {
                Dictionary<string, PdfObject>? changed = null;
                foreach (var (name, entry) in dict.Entries)
                {
                    if (NoText.Contains(name) || (name == PdfName.Contents.Value && dict[PdfName.ByteRange] is not null))
                        continue;

                    var edited = Edit(entry, name, place, page);
                    if (!ReferenceEquals(edited, entry))
                        (changed ??= new Dictionary<string, PdfObject>(dict.Entries))[name] = edited;
                }

                return changed is null ? value : new PdfDictionary(changed);
            }
            case PdfStream stream when Edit(stream.Dictionary, null, place, page) is PdfDictionary edited && !ReferenceEquals(edited, stream.Dictionary):
                return new PdfStream(edited, stream.Data);
            default:
                return value;
        }
    }

    private PdfStream? EditText(PdfStream stream, (RedactionPlace Place, string Name) kind)
    {
        string text;
        Encoding encoding;
        try
        {
            var data = _core.DecodeStream(stream).Span;
            encoding = data is [0xFE, 0xFF, ..] ? Encoding.BigEndianUnicode : data is [0xFF, 0xFE, ..] ? Encoding.Unicode : StrictUtf8;
            text = encoding.GetString(data);
            if (text.Contains('\0') || data.StartsWith("%PDF"u8))
                throw new InvalidDataException("it is not a text file");
        }
        catch (Exception e) when (e is PdfException or InvalidDataException or NotSupportedException or DecoderFallbackException)
        {
            NotSearched.Add($"{(kind.Place == RedactionPlace.Attachment ? "attached file " : string.Empty)}{kind.Name}: {(e is DecoderFallbackException ? "it is not a text file" : e.Message)}");
            return null;
        }

        var found = Report(text, kind.Place, null, _remove);
        if (!_remove || found.Count == 0)
            return null;

        // The size and the checksum are about the old text (§7.11.4, Table 46).
        var entries = new Dictionary<string, PdfObject>((ContentRedactor.Without(stream.Dictionary, PdfName.Filter.Value, PdfName.DecodeParms.Value, PdfName.Length.Value) ?? stream.Dictionary).Entries);
        var result = encoding.GetBytes(Cut(text, found));
        if (_core.ResolveDict(entries.GetValueOrDefault(PdfName.Params.Value)) is { } parameters)
            entries[PdfName.Params.Value] = new PdfDictionary(new Dictionary<string, PdfObject>((ContentRedactor.Without(parameters, "CheckSum") ?? parameters).Entries) { [PdfName.Size.Value] = new PdfInteger(result.Length) });
        // Metadata stays readable for programs that do not know PDF (§14.3.2).
        return kind.Place == RedactionPlace.Metadata ? new PdfStream(new PdfDictionary(entries), result) : ContentRedactor.Compress(new PdfDictionary(entries), result);
    }

    private List<(int Start, int End)> Report(string text, RedactionPlace place, int? page, bool isRemoved)
    {
        var result = new List<(int Start, int End)>();
        foreach (var term in _terms)
        {
            foreach (var (start, end) in ShownText.Find(text, term))
            {
                result.Add((start, end));
                var from = Math.Max(0, start - (MaxContext / 2));
                Occurrences.Add(new RedactionOccurrence(term, place, page, text[from..Math.Min(text.Length, from + MaxContext)], isRemoved));
            }
        }

        return result;
    }

    private static string Cut(string text, List<(int Start, int End)> ranges)
    {
        var result = new StringBuilder();
        var at = 0;
        foreach (var (start, end) in ranges.Order())
        {
            if (start > at)
                _ = result.Append(text, at, start - at);
            at = Math.Max(at, end);
        }

        return result.Append(text, at, text.Length - at).ToString();
    }
}
