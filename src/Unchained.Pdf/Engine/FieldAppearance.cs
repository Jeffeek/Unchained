using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;

namespace Unchained.Pdf.Engine;

/// <summary>Creates the appearance of text and choice fields (ISO 32000-1 §12.7.3.3).</summary>
internal sealed partial class FieldAppearance
{
    private const int Multiline = 1 << 12;
    private const int Password = 1 << 13;
    private const int Combo = 1 << 17;
    private const int Comb = 1 << 24;

    private const double Leading = 1.15;
    private const double CapHeight = 0.72; // of Helvetica, which most forms use
    private const double MinFontSize = 4;
    private const double DefaultFontSize = 12;

    // The accented Latin letters of the standard text fonts that WinAnsiEncoding lacks.
    private const string MoreLatin = "ĂăĀāĄąĆćČčĎďĐđĒēĖėĘęĚěĞğĢģĪīĮįİıĶķĹĺĻļĽľŁłŃńŅņŇňŌōŐőŔŕŖŗŘřŚśŞşȘșŤťŢţŪūŮůŰűŲųŹźŻż";

    private readonly PdfDocumentCore _core;
    private readonly PdfObject _font;
    private readonly string _fontKey;
    private readonly EmbeddedFont? _embedded;
    private readonly TextFont _metrics;

    private FieldAppearance(PdfDocumentCore core, string fontKey, PdfObject font, EmbeddedFont? embedded = null)
    {
        _core = core;
        _fontKey = fontKey;
        _font = font;
        _embedded = embedded;
        _metrics = TextFont.Create(core, embedded is null ? core.ResolveDict(font) : null);
    }

    /// <summary>
    ///     The new normal appearance of a widget, or null when no font can show the text. <paramref name="spare" /> is
    ///     used when neither the font of the form nor Helvetica has every character.
    /// </summary>
    internal static PdfStream? Create(PdfDocumentCore core, FormFieldNode field, PdfDictionary widget, IReadOnlyList<string> values, (EmbeddedFont Font, PdfIndirectReference Reference)? spare)
    {
        var text = values.Count > 0 ? values[0] : string.Empty;
        var form = core.ResolveDict(core.Catalog[PdfName.AcroForm]);
        var flags = core.GetInherited(field.Dict, PdfName.Get("Ff")).ReadInt();
        var isChoice = (core.GetInherited(field.Dict, PdfName.FT) as PdfName)?.Value == "Ch";
        var old = core.ResolveStream(AnnotationAppearance.GetNormal(core, widget));
        var oldResources = core.ResolveDict(old?.Dictionary[PdfName.Resources]);

        // "/Helv 12 Tf 0 g": the font, its size, and whatever else the text needs.
        var (key, size, style) = ReadStyle((core.GetInherited(widget, PdfName.Get("DA")) as PdfString ?? core.ResolveAny(form?[PdfName.Get("DA")]) as PdfString)?.ToText() ?? string.Empty);

        IReadOnlyList<string> lines = isChoice && (flags & Combo) == 0 ? [.. field.GetOptions(core).Select(static o => o.Display)]
            : (flags & Password) != 0 && !isChoice ? [new string('*', text.Length)]
            : (flags & Multiline) != 0 && !isChoice ? text.ReplaceLineEndings("\n").Split('\n')
            : [text];

        var formFont = core.ResolveDict(core.ResolveDict(form?["DR"])?[PdfName.Font])?[key] ?? core.ResolveDict(oldResources?[PdfName.Font])?[key];
        if (Select(core, key, formFont, lines, spare) is not { } writer)
            return null;

        var rect = AnnotationAppearance.GetRect(core, widget) ?? [0, 0, 0, 0];
        var (width, height) = (rect[2] - rect[0], rect[3] - rect[1]);
        var decoration = core.ResolveDict(widget["MK"]);
        var rotation = (((core.ResolveAny(decoration?["R"]).ReadInt() % 360) + 360) % 360) / 90;
        if (rotation % 2 == 1)
            (width, height) = (height, width);
        double[] matrix = rotation switch { 1 => [0, 1, -1, 0, height, 0], 2 => [-1, 0, 0, -1, width, height], 3 => [0, -1, 1, 0, 0, width], _ => [1, 0, 0, 1, 0, 0] };
        double[] box = [0, 0, width, height];

        // §12.7.3.3: only the marked part of an existing appearance changes.
        var content = new ArrayBufferWriter<byte>();
        var oldContent = old is null ? default : core.DecodeStream(old).Span;
        var (start, end) = FindText(oldContent);
        if (end > 0)
        {
            (box, matrix) = (old!.GetFormBBox(), old!.GetFormMatrix());
            content.Write(oldContent[..start]);
        }
        else
            WriteDecoration(new ContentStreamWriter(content), core, widget, decoration, width, height);

        var selected = isChoice && (flags & Combo) == 0 ? values : null;
        var maxLength = (flags & Comb) != 0 && (flags & (Multiline | Password)) == 0 && !isChoice ? core.GetInherited(field.Dict, PdfName.Get("MaxLen")).ReadInt() : 0;
        var align = (core.GetInherited(field.Dict, PdfName.Get("Q")) ?? core.ResolveAny(form?["Q"])).ReadInt();
        writer.Write(content, box, lines, style, size, align, maxLength, (flags & Multiline) != 0 && !isChoice, selected);
        if (end > 0)
            content.Write(oldContent[end..]);

        return new PdfStream(
            new PdfDictionary(
                new Dictionary<string, PdfObject>
                {
                    [PdfName.Type.Value] = PdfName.XObject,
                    [PdfName.Subtype.Value] = PdfName.Get(PdfConstants.XObjectForm),
                    [PdfName.BBox.Value] = Numbers(box),
                    [PdfName.Matrix.Value] = Numbers(matrix),
                    [PdfName.Resources.Value] = writer.AddFont(end > 0 ? oldResources : null),
                    [PdfName.Length.Value] = new PdfInteger(content.WrittenCount)
                }
            ),
            content.WrittenMemory.ToArray()
        );
    }

    /// <summary>
    ///     Writes text in the default appearance <paramref name="appearance" /> into <paramref name="box" />. A font size
    ///     of 0 fits it into the box. Returns the resources that it needs, or null when no font can show it.
    /// </summary>
    internal static PdfDictionary? WriteText(PdfDocumentCore core, ArrayBufferWriter<byte> content, double[] box, string text, string appearance, int align, bool wraps)
    {
        var (key, size, style) = ReadStyle(appearance);
        IReadOnlyList<string> lines = wraps ? text.ReplaceLineEndings("\n").Split('\n') : [text];
        var form = core.ResolveDict(core.Catalog[PdfName.AcroForm]);
        if (Select(core, key, core.ResolveDict(core.ResolveDict(form?["DR"])?[PdfName.Font])?[key], lines) is not { } writer)
            return null;

        writer.Write(content, box, lines, style, size, align, 0, wraps, null);
        return writer.AddFont(null);
    }

    private static (string Key, double Size, string Style) ReadStyle(string appearance)
    {
        var match = FontOperator().Match(appearance);
        _ = double.TryParse(match.Groups[2].ValueSpan, NumberStyles.Float, CultureInfo.InvariantCulture, out var size);
        return match.Success ? (match.Groups[1].Value, size, appearance.Remove(match.Index, match.Length)) : ("Helv", size, appearance);
    }

    [GeneratedRegex(@"/(\S+)\s+([-+]?[\d.]+)\s+Tf\b")]
    private static partial Regex FontOperator();

    private static PdfArray Numbers(double[] values) => new([.. values.Select(static v => new PdfReal(v))]);

    // The font of the form if it has every character, then Helvetica, then Helvetica with more accented letters, then the spare font.
    private static FieldAppearance? Select(PdfDocumentCore core, string key, PdfObject? formFont, IReadOnlyList<string> lines, (EmbeddedFont Font, PdfIndirectReference Reference)? spare = null)
    {
        var text = string.Concat(lines);
        if (text.EnumerateRunes().Any(NeedsShaping))
            return null;

        var dict = core.ResolveDict(formFont);
        if (dict is not null)
        {
            var own = new FieldAppearance(core, key, formFont!);
            if (!own._metrics.Vertical && own._metrics.Encode(text) is { } codes && FontGlyphs.HasAll(core, own._metrics, codes))
                return own;
        }

        var fallbackKey = dict is null ? key : key + "Text";
        var helvetica = StandardFont.Create(PdfConstants.FontHelvetica);
        var fallback = new FieldAppearance(core, fallbackKey, helvetica);
        if (fallback.Encode(text) is not null)
            return fallback;

        // The missing letters take the codes of WinAnsi characters that the text does not use.
        var differences = new List<PdfObject>();
        var code = 161;
        foreach (var letter in text.Distinct().Where(static c => MoreLatin.Contains(c)))
        {
            while (code < 256 && text.Contains((char)code))
                code++;
            differences.AddRange([new PdfInteger(code++), PdfName.Get(GlyphNames.ToName(letter)!)]);
        }

        if (code > 256)
            return WithSpare();

        var encoding = new Dictionary<string, PdfObject>
        {
            [PdfName.Type.Value] = PdfName.Encoding,
            ["BaseEncoding"] = PdfName.Get("WinAnsiEncoding"),
            [PdfName.Differences.Value] = new PdfArray([.. differences])
        };
        fallback = new FieldAppearance(core, fallbackKey, new PdfDictionary(new Dictionary<string, PdfObject>(helvetica.Entries) { [PdfName.Encoding.Value] = new PdfDictionary(encoding) }));
        return fallback.Encode(text) is null ? WithSpare() : fallback;

        FieldAppearance? WithSpare()
        {
            if (spare is not { } s || s.Font.Encode(text) is null)
                return null;

            s.Font.Use(text);
            return new FieldAppearance(core, key + "Spare", s.Reference, s.Font);
        }
    }

    // shortcut: letters that join, move or run from right to left (Hebrew, Arabic, the Indic scripts and their neighbours) are left to the viewer; needs a text shaper
    private static bool NeedsShaping(Rune rune) =>
        rune.Value is (>= 0x0590 and < 0x0E00) or (>= 0x0F00 and < 0x10A0) or (>= 0x1780 and < 0x1800) or (>= 0xFB1D and < 0xFE00) or (>= 0xFE70 and < 0xFEFF) or (>= 0x10800 and < 0x11FFF) or (>= 0x1E800 and < 0x1F000);

    private byte[]? Encode(string text) => _embedded is null ? _metrics.Encode(text) : _embedded.Encode(text);

    // From "/Tx BMC" to the last "EMC"; (0, 0) without one.
    private static (int Start, int End) FindText(ReadOnlySpan<byte> content)
    {
        var start = content.IndexOf("/Tx BMC"u8);
        var end = content.LastIndexOf("EMC"u8);
        return start >= 0 && end > start ? (start, end + 3) : (0, 0);
    }

    // §12.5.6.19 — background and border.
    private static void WriteDecoration(ContentStreamWriter w, PdfDocumentCore core, PdfDictionary widget, PdfDictionary? decoration, double width, double height)
    {
        if (WriteColor(w, core, decoration?["BG"], false))
        {
            WriteRect(w, 0, 0, width, height);
            w.Op("f"u8);
        }

        var line = ReadBorderWidth(core, widget);
        if (line <= 0 || !WriteColor(w, core, decoration?["BC"], true))
            return;

        w.Float((float)line);
        w.Op("w"u8);
        WriteRect(w, line / 2, line / 2, width - line, height - line);
        w.Op("S"u8);
    }

    internal static double ReadBorderWidth(PdfDocumentCore core, PdfDictionary annotation) =>
        (core.ResolveDict(annotation["BS"])?["W"] ?? (core.ResolveAny(annotation["Border"]) as PdfArray is { Count: >= 3 } b ? b[2] : null)).ReadIntOrReal(1);

    internal static bool WriteColor(ContentStreamWriter w, PdfDocumentCore core, PdfObject? value, bool isStroke)
    {
        var color = core.ResolveAny(value).ReadFloatArray() ?? [];
        if (color.Length is not (1 or 3 or 4))
            return false;

        foreach (var component in color)
            w.Float(component);
        w.Op((color.Length, isStroke) switch { (1, false) => "g"u8, (1, true) => "G"u8, (3, false) => "rg"u8, (3, true) => "RG"u8, (_, false) => "k"u8, _ => "K"u8 });
        return true;
    }

    internal static void WriteRect(ContentStreamWriter w, double x, double y, double width, double height)
    {
        w.Float((float)x);
        w.Float((float)y);
        w.Float((float)width);
        w.Float((float)height);
        w.Op("re"u8);
    }

    private PdfDictionary AddFont(PdfDictionary? resources)
    {
        var fonts = new Dictionary<string, PdfObject>(_core.ResolveDict(resources?[PdfName.Font])?.Entries ?? new Dictionary<string, PdfObject>()) { [_fontKey] = _font };
        return new PdfDictionary(new Dictionary<string, PdfObject>(resources?.Entries ?? new Dictionary<string, PdfObject>()) { [PdfName.Font.Value] = new PdfDictionary(fonts) });
    }

    private void Write(
        ArrayBufferWriter<byte> content,
        double[] box,
        IReadOnlyList<string> lines,
        string style,
        double size,
        int align,
        int combCells,
        bool wraps,
        IReadOnlyList<string>? selected
    )
    {
        const double margin = 2;
        var (left, bottom, width, height) = (box[0], box[1], box[2] - box[0], box[3] - box[1]);
        var room = Math.Max(1, width - (2 * margin));
        var isList = selected is not null;
        IReadOnlyList<string> source = lines;
        if (size <= 0)
        {
            // Automatic size: as large as the field allows, and the usual size in a field with several lines.
            size = wraps || isList ? DefaultFontSize : (height - margin) / Leading;
            if (combCells == 0 && !wraps && !isList && Measure(lines[0], size) is var needed && needed > room)
                size *= room / needed;
            while (wraps && size > MinFontSize && Wrap(source, size, room).Count * size * Leading > height - (2 * margin))
                size -= 0.5;
            size = Math.Max(MinFontSize, size);
        }

        if (wraps)
            lines = Wrap(source, size, room);

        var w = new ContentStreamWriter(content);
        w.Op("/Tx BMC"u8);
        w.Op("q"u8);
        WriteRect(w, left + 1, bottom + 1, Math.Max(0, width - 2), Math.Max(0, height - 2));
        w.Op("W n"u8);

        var y = wraps || isList ? bottom + height - margin - (size * 0.9) : bottom + ((height - (size * CapHeight)) / 2);
        for (var row = 0; isList && row < lines.Count; row++)
        {
            if (!selected!.Contains(lines[row]))
                continue;
            foreach (var component in (ReadOnlySpan<float>)[0.6f, 0.757f, 0.855f])
                w.Float(component);
            w.Op("rg"u8);
            WriteRect(w, left + 1, y - (row * size * Leading) - (size * 0.25), Math.Max(0, width - 2), size * Leading);
            w.Op("f"u8);
        }

        w.Op("BT"u8);
        w.Op(Encoding.Latin1.GetBytes(style));
        w.Name(_fontKey);
        w.Float((float)size);
        w.Op("Tf"u8);
        var (lastX, lastY) = (0.0, 0.0);
        foreach (var line in lines)
        {
            if (combCells > 0)
            {
                // §12.7.4.3 — one character in the middle of each cell.
                var cell = width / combCells;
                var characters = line.EnumerateRunes().Select(static r => r.ToString()).ToList();
                var first = align switch { 1 => (combCells - characters.Count) / 2, 2 => combCells - characters.Count, _ => 0 };
                for (var i = 0; i < characters.Count; i++)
                    Show(characters[i], left + ((first + i + 0.5) * cell) - (Measure(characters[i], size) / 2));
            }
            else
                Show(line, left + margin + (align switch { 1 => 0.5, 2 => 1, _ => 0 } * (room - Measure(line, size))));

            y -= size * Leading;
        }

        w.Op("ET"u8);
        w.Op("Q"u8);
        w.Op("EMC"u8);

        void Show(string text, double x)
        {
            w.Float((float)(x - lastX));
            w.Float((float)(y - lastY));
            w.Op("Td"u8);
            w.LiteralString(Encode(text));
            w.Op("Tj"u8);
            (lastX, lastY) = (x, y);
        }
    }

    private double Measure(string text, double size)
    {
        if (_embedded is not null)
            return _embedded.Measure(text) * size;

        var width = 0.0;
        ReadOnlySpan<byte> codes = _metrics.Encode(text);
        while (!codes.IsEmpty)
        {
            var glyph = _metrics.Next(codes);
            width += glyph.Advance;
            codes = codes[glyph.Length..];
        }

        return width * size;
    }

    private List<string> Wrap(IReadOnlyList<string> paragraphs, double size, double room)
    {
        var result = new List<string>();
        foreach (var paragraph in paragraphs)
        {
            var line = string.Empty;
            foreach (var word in paragraph.Split(' '))
            {
                var longer = line.Length == 0 ? word : $"{line} {word}";
                if (line.Length > 0 && Measure(longer, size) > room)
                {
                    result.Add(line);
                    longer = word;
                }

                // Text without spaces, such as Chinese, breaks where the line is full.
                while (longer.Length > 1 && Measure(longer, size) > room)
                {
                    var fits = 1;
                    while (fits < longer.Length - 1 && Measure(longer[..(fits + 1)], size) <= room)
                        fits++;
                    fits += char.IsHighSurrogate(longer[fits - 1]) ? 1 : 0;
                    result.Add(longer[..fits]);
                    longer = longer[fits..];
                }

                line = longer;
            }

            result.Add(line);
        }

        return result;
    }
}
