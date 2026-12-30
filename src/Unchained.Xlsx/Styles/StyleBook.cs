using Unchained.Xlsx.Formatting;
using Unchained.Xlsx.Models;

namespace Unchained.Xlsx.Styles;

/// <summary>
///     The workbook's central style registry, owning every table in <c>xl/styles.xml</c>: fonts,
///     fills, borders, number formats, the <c>cellXfs</c> and <c>cellStyleXfs</c> format tables, and
///     the named cell styles. All mutators use get-or-add deduplication so applying the same style to
///     many cells produces a single shared entry rather than thousands of duplicates.
/// </summary>
public sealed class StyleBook
{
    private readonly Dictionary<CellBorder, int> _borderLookup = [];
    private readonly List<CellBorder> _borders = [];
    private readonly List<CellXf> _cellStyleXfs = [];
    private readonly Dictionary<CellXf, int> _cellXfLookup = [];
    private readonly List<CellXf> _cellXfs = [];
    private readonly Dictionary<CellFill, int> _fillLookup = [];
    private readonly List<CellFill> _fills = [];

    private readonly Dictionary<CellFont, int> _fontLookup = [];
    private readonly List<CellFont> _fonts = [];
    private readonly List<NamedCellStyle> _namedStyles = [];
    private readonly Dictionary<string, int> _numberFormatLookup = new(StringComparer.Ordinal);
    private readonly List<NumberFormat> _numberFormats = [];

    private int _nextCustomFormatId = NumberFormat.FirstCustomId;

    internal StyleBook() { }

    /// <summary>The font table.</summary>
    public IReadOnlyList<CellFont> Fonts => _fonts;

    /// <summary>The fill table.</summary>
    public IReadOnlyList<CellFill> Fills => _fills;

    /// <summary>The border table.</summary>
    public IReadOnlyList<CellBorder> Borders => _borders;

    /// <summary>The number-format table (custom formats only; built-ins are implicit).</summary>
    public IReadOnlyList<NumberFormat> NumberFormats => _numberFormats;

    /// <summary>The <c>cellXfs</c> table — the table a cell's <see cref="Unchained.Xlsx.Cell.Cell.StyleIndex" /> points into.</summary>
    public IReadOnlyList<CellXf> CellXfs => _cellXfs;

    /// <summary>The <c>cellStyleXfs</c> table — the base formats referenced by named styles.</summary>
    public IReadOnlyList<CellXf> CellStyleXfs => _cellStyleXfs;

    /// <summary>The named cell styles (e.g. "Normal").</summary>
    public IReadOnlyList<NamedCellStyle> NamedStyles => _namedStyles;

    /// <summary><see langword="true" /> once any table changed and the part must be rewritten on save.</summary>
    internal bool IsDirty { get; private set; }

    // ── Creation ────────────────────────────────────────────────────────────────

    /// <summary>
    ///     Builds a minimal valid style book: the default font, the two required placeholder fills
    ///     (<c>none</c> + <c>gray125</c>), an empty border, and a single "Normal" cell style at index 0.
    /// </summary>
    internal static StyleBook CreateDefault()
    {
        var book = new StyleBook();
        book._fonts.Add(new CellFont());
        book._fills.Add(new CellFill { PatternType = FillPattern.None });
        book._fills.Add(new CellFill { PatternType = FillPattern.Gray125 });
        book._borders.Add(new CellBorder());
        book._cellStyleXfs.Add(new CellXf());
        book._cellXfs.Add(new CellXf());
        book._namedStyles.Add(new NamedCellStyle("Normal", 0, 0));
        book.RebuildLookups();
        return book;
    }

    // ── Get-or-add table entries ─────────────────────────────────────────────

    /// <summary>Returns the index of an equal font, or appends <paramref name="font" /> and returns the new index.</summary>
    public int GetOrAddFont(CellFont font)
    {
        ArgumentNullException.ThrowIfNull(font);
        return _fontLookup.TryGetValue(font, out var index) ? index : Append(_fonts, _fontLookup, font.Clone());
    }

    /// <summary>Returns the index of an equal fill, or appends <paramref name="fill" /> and returns the new index.</summary>
    public int GetOrAddFill(CellFill fill)
    {
        ArgumentNullException.ThrowIfNull(fill);
        return _fillLookup.TryGetValue(fill, out var index) ? index : Append(_fills, _fillLookup, fill.Clone());
    }

    /// <summary>Returns the index of an equal border, or appends <paramref name="border" /> and returns the new index.</summary>
    public int GetOrAddBorder(CellBorder border)
    {
        ArgumentNullException.ThrowIfNull(border);
        return _borderLookup.TryGetValue(border, out var index) ? index : Append(_borders, _borderLookup, border.Clone());
    }

    /// <summary>
    ///     Returns the number-format id for <paramref name="formatCode" />, reusing a built-in id when
    ///     the code matches one, an existing custom id when already registered, or allocating a new
    ///     custom id (≥ 164) otherwise.
    /// </summary>
    public int GetOrAddNumberFormat(string formatCode)
    {
        ArgumentNullException.ThrowIfNull(formatCode);

        foreach (var (id, code) in BuiltInNumberFormats.Codes)
        {
            if (string.Equals(code, formatCode, StringComparison.Ordinal))
                return id;
        }

        if (_numberFormatLookup.TryGetValue(formatCode, out var existing))
            return existing;

        var newId = _nextCustomFormatId++;
        _numberFormats.Add(new NumberFormat(newId, formatCode));
        _numberFormatLookup[formatCode] = newId;
        IsDirty = true;
        return newId;
    }

    /// <summary>Returns the index of an equal cell format, or appends <paramref name="xf" /> and returns the new index.</summary>
    public int GetOrAddCellXf(CellXf xf)
    {
        ArgumentNullException.ThrowIfNull(xf);
        return _cellXfLookup.TryGetValue(xf, out var index) ? index : Append(_cellXfs, _cellXfLookup, xf.Clone());
    }

    private int Append<T>(List<T> table, Dictionary<T, int> lookup, T stored) where T : notnull
    {
        var index = table.Count;
        table.Add(stored);
        lookup[stored] = index;
        IsDirty = true;
        return index;
    }

    // ── Resolution ──────────────────────────────────────────────────────────────

    /// <summary>Returns the cell format at <paramref name="styleIndex" />, or the default format when out of range.</summary>
    public CellXf GetCellXf(int styleIndex) => ItemOrNew(_cellXfs, styleIndex);

    /// <summary>Returns the font referenced by the format at <paramref name="styleIndex" />.</summary>
    public CellFont GetFont(int styleIndex) => ItemOrNew(_fonts, GetCellXf(styleIndex).FontId);

    /// <summary>Returns the fill referenced by the format at <paramref name="styleIndex" />.</summary>
    public CellFill GetFill(int styleIndex) => ItemOrNew(_fills, GetCellXf(styleIndex).FillId);

    /// <summary>Returns the border referenced by the format at <paramref name="styleIndex" />.</summary>
    public CellBorder GetBorder(int styleIndex) => ItemOrNew(_borders, GetCellXf(styleIndex).BorderId);

    /// <summary>Returns the effective format code for the format at <paramref name="styleIndex" />.</summary>
    public string GetNumberFormatCode(int styleIndex)
    {
        var id = GetCellXf(styleIndex).NumberFormatId;
        var builtIn = BuiltInNumberFormats.GetCode(id);
        return builtIn ?? _numberFormats.FirstOrDefault(f => f.FormatId == id)?.FormatCode ?? "General";
    }

    /// <summary>Returns the named style with the given name, or <see langword="null" /> if none.</summary>
    public NamedCellStyle? FindNamedStyle(string name) =>
        _namedStyles.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static T ItemOrNew<T>(List<T> table, int index) where T : new() =>
        index >= 0 && index < table.Count ? table[index] : new T();

    // ── Internal loader access ───────────────────────────────────────────────

    internal void AddFontRaw(CellFont font) => _fonts.Add(font);
    internal void AddFillRaw(CellFill fill) => _fills.Add(fill);
    internal void AddBorderRaw(CellBorder border) => _borders.Add(border);
    internal void AddNumberFormatRaw(NumberFormat format) => _numberFormats.Add(format);
    internal void AddCellXfRaw(CellXf xf) => _cellXfs.Add(xf);
    internal void AddCellStyleXfRaw(CellXf xf) => _cellStyleXfs.Add(xf);
    internal void AddNamedStyleRaw(NamedCellStyle style) => _namedStyles.Add(style);

    internal void RebuildLookups()
    {
        Reindex(_fonts, _fontLookup);
        Reindex(_fills, _fillLookup);
        Reindex(_borders, _borderLookup);
        Reindex(_cellXfs, _cellXfLookup);
        _numberFormatLookup.Clear();

        foreach (var format in _numberFormats)
        {
            _ = _numberFormatLookup.TryAdd(format.FormatCode, format.FormatId);
            if (format.FormatId >= _nextCustomFormatId)
                _nextCustomFormatId = format.FormatId + 1;
        }

        // Guarantee the minimal required entries exist even for sparse loaded books.
        if (_fonts.Count == 0)
            _ = GetOrAddFont(new CellFont());
        if (_fills.Count < 2)
        {
            if (_fills.Count == 0)
                _fills.Add(new CellFill { PatternType = FillPattern.None });
            if (_fills.Count == 1)
                _fills.Add(new CellFill { PatternType = FillPattern.Gray125 });
            RebuildLookups();
        }

        if (_borders.Count == 0)
            _ = GetOrAddBorder(new CellBorder());
        if (_cellXfs.Count == 0)
            _cellXfs.Add(new CellXf());
    }

    // The first of equal entries wins.
    private static void Reindex<T>(List<T> table, Dictionary<T, int> lookup) where T : notnull
    {
        lookup.Clear();
        for (var i = 0; i < table.Count; i++)
            _ = lookup.TryAdd(table[i], i);
    }
}
