using System.Security.Cryptography;
using System.Text;
using Unchained.Drawing.Primitives.Fonts;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;

namespace Unchained.Pdf.Engine;

/// <summary>
///     A TrueType or OpenType font that is embedded as a composite font with the characters that were used
///     (ISO 32000-1 §9.7, §9.9). The codes have two bytes and are the CIDs of the glyphs.
/// </summary>
internal sealed class EmbeddedFont
{
    private readonly byte[] _data;
    private readonly SfntFont _font;
    private readonly CffFont? _cff;
    private readonly Dictionary<uint, int> _glyphs;
    private readonly SortedDictionary<int, (int Cid, string Text)> _used = [];

    /// <exception cref="ArgumentException">The data is no such font.</exception>
    internal EmbeddedFont(ReadOnlyMemory<byte> data)
    {
        _data = data.ToArray();
        _font = SfntFont.TryRead(_data) ?? throw new ArgumentException("The data is no TrueType or OpenType font.", nameof(data));
        _cff = _font.CffProgram() is { } program ? CffFont.TryRead(program) : null;
        // Unicode tables; the one for all planes is the most complete (ISO/IEC 14496-22, "cmap").
        _glyphs = _font.Maps.Where(static m => m is { Platform: 0 } or { Platform: 3, Encoding: 1 or 10 }).MaxBy(static m => m.Glyphs.Count)?.Glyphs
                  ?? throw new ArgumentException("The font has no Unicode character map.", nameof(data));
    }

    internal bool IsUsed => _used.Count > 0;

    /// <summary>The codes of the text, or null if the font lacks one of its characters.</summary>
    internal byte[]? Encode(string text)
    {
        var result = new List<byte>(text.Length * 2);
        foreach (var rune in text.EnumerateRunes())
        {
            if (Glyph(rune) is not (> 0 and var glyph))
                return null;

            var cid = _cff is { IsCid: true } ? _cff.Cid(glyph) : glyph;
            result.AddRange([(byte)(cid >> 8), (byte)cid]);
        }

        return [.. result];
    }

    /// <summary>Marks the characters as shown, so that <see cref="Build" /> keeps them.</summary>
    internal void Use(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            var glyph = Glyph(rune);
            _ = _used.TryAdd(glyph, (_cff is { IsCid: true } ? _cff.Cid(glyph) : glyph, Rune.IsControl(rune) ? " " : rune.ToString()));
        }
    }

    internal double Measure(string text) => text.EnumerateRunes().Sum(r => _font.Advance(Glyph(r)));

    private int Glyph(Rune rune) => _glyphs.GetValueOrDefault(Rune.IsControl(rune) ? ' ' : (uint)rune.Value);

    /// <summary>The name of a part of a font: six letters that depend on the content, then the name of the font (§9.6.4).</summary>
    internal static PdfName SubsetName(SfntFont font, byte[] program)
    {
        var tag = string.Concat(SHA256.HashData(program).Take(6).Select(static b => (char)('A' + (b % 26))));
        return PdfName.Get($"{tag}+{font.PostScriptName()?.Replace(" ", string.Empty) ?? "Font"}");
    }

    internal static PdfDictionary Descriptor(byte[] font, PdfName name, byte[] program, bool isCff, Func<PdfObject, PdfIndirectReference> add)
    {
        var metrics = TrueTypeMetrics.Read(font) ?? TrueTypeMetrics.HelveticaFallback;
        return new PdfDictionary(
            new Dictionary<string, PdfObject>
            {
                [PdfName.Type.Value] = PdfName.FontDescriptor,
                [PdfName.FontName.Value] = name,
                [PdfName.Flags.Value] = new PdfInteger(4), // symbolic: more than the standard Latin characters
                [PdfName.FontBBox.Value] = new PdfArray([.. new[] { metrics.XMin, metrics.YMin, metrics.XMax, metrics.YMax }.Select(static v => new PdfInteger(v))]),
                [PdfName.ItalicAngle.Value] = new PdfInteger(0),
                [PdfName.Ascent.Value] = new PdfInteger(metrics.Ascent),
                [PdfName.Descent.Value] = new PdfInteger(metrics.Descent),
                ["CapHeight"] = new PdfInteger(metrics.CapHeight),
                ["StemV"] = new PdfInteger(metrics.StemV),
                [isCff ? "FontFile3" : PdfName.FontFile2.Value] = add(
                    ContentRedactor.Compress(new PdfDictionary(new Dictionary<string, PdfObject> { [isCff ? PdfName.Subtype.Value : "Length1"] = isCff ? PdfName.Get("CIDFontType0C") : new PdfInteger(program.Length) }), program)
                )
            }
        );
    }

    /// <summary>The font dictionary, with a program that has no more than the used characters.</summary>
    internal PdfDictionary Build(Func<PdfObject, PdfIndirectReference> add)
    {
        var glyphs = _used.Keys.ToHashSet();
        var program = _cff?.Keep(glyphs) ?? _font.Keep(glyphs);
        var name = SubsetName(_font, program);
        var descriptor = Descriptor(_data, name, program, _cff is not null, add);
        var descendant = new Dictionary<string, PdfObject>
        {
            [PdfName.Type.Value] = PdfName.Font,
            [PdfName.Subtype.Value] = PdfName.Get(_cff is null ? "CIDFontType2" : "CIDFontType0"),
            [PdfName.BaseFont.Value] = name,
            ["CIDSystemInfo"] = new PdfDictionary(new Dictionary<string, PdfObject> { ["Registry"] = PdfString.FromText("Adobe"), ["Ordering"] = PdfString.FromText("Identity"), ["Supplement"] = new PdfInteger(0) }),
            ["W"] = new PdfArray([.. _used.SelectMany(u => (PdfObject[])[new PdfInteger(u.Value.Cid), new PdfArray([new PdfReal(Math.Round(_font.Advance(u.Key) * 1000, 3))])])]),
            [PdfName.FontDescriptor.Value] = add(descriptor)
        };
        if (_cff is null)
            descendant["CIDToGIDMap"] = PdfName.Get("Identity");

        var toUnicode = FontCleaner.WriteToUnicode(_used.Values.Select(static u => ((uint)u.Cid, 2, (string?)u.Text)));
        return new PdfDictionary(
            new Dictionary<string, PdfObject>
            {
                [PdfName.Type.Value] = PdfName.Font,
                [PdfName.Subtype.Value] = PdfName.Get("Type0"),
                [PdfName.BaseFont.Value] = _cff is null ? name : PdfName.Get($"{name.Value}-Identity-H"),
                [PdfName.Encoding.Value] = PdfName.Get("Identity-H"),
                [PdfName.DescendantFonts.Value] = new PdfArray([add(new PdfDictionary(descendant))]),
                [PdfName.ToUnicode.Value] = add(ContentRedactor.Compress(new PdfDictionary(new Dictionary<string, PdfObject>()), toUnicode))
            }
        );
    }
}
