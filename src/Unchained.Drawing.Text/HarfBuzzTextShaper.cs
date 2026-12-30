using System.Text;
using HarfBuzzSharp;
using Buffer = HarfBuzzSharp.Buffer;

namespace Unchained.Drawing.Text;

/// <summary><see cref="ITextShaper" /> with HarfBuzz. One instance may be used from several threads.</summary>
public sealed class HarfBuzzTextShaper : ITextShaper, IDisposable
{
    // Without one, HarfBuzz takes the language of the computer, and the glyphs could differ from one to the next.
    private static readonly Language NoLanguage = new("und");

    private readonly Lock _lock = new();

    // The latest font: callers shape many runs with one.
    private ReadOnlyMemory<byte> _data;
    private Font? _font;
    private int _unitsPerEm;

    /// <inheritdoc />
    public IReadOnlyList<ShapedGlyph> Shape(ReadOnlyMemory<byte> font, string text, bool isRightToLeft)
    {
        ArgumentNullException.ThrowIfNull(text);
        lock (_lock)
        {
            var shaper = Load(font);
            var scale = 1000.0 / _unitsPerEm;
            var result = new List<ShapedGlyph>(text.Length);
            var parts = SplitScripts(text);
            if (isRightToLeft)
                parts.Reverse();

            foreach (var (start, length) in parts)
            {
                using var buffer = new Buffer();
                buffer.AddUtf16(text, start, length);
                buffer.Direction = isRightToLeft ? Direction.RightToLeft : Direction.LeftToRight;
                buffer.Language = NoLanguage;
                buffer.GuessSegmentProperties(); // the script
                shaper.Shape(buffer);

                var glyphs = buffer.GetGlyphInfoSpan();
                var positions = buffer.GetGlyphPositionSpan();
                for (var i = 0; i < glyphs.Length; i++)
                    result.Add(new ShapedGlyph((int)glyphs[i].Codepoint, positions[i].XAdvance * scale, positions[i].XOffset * scale, positions[i].YOffset * scale, (int)glyphs[i].Cluster));
            }

            return result;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _font?.Dispose();
        _font = null;
    }

    // HarfBuzz shapes one script at a time. Punctuation, spaces and marks go with the letters before them.
    private static List<(int Start, int Length)> SplitScripts(string text)
    {
        var parts = new List<(int, int)>(1);
        var (start, at) = (0, 0);
        Script? current = null;
        foreach (var rune in text.EnumerateRunes())
        {
            var script = UnicodeFunctions.Default.GetScript((uint)rune.Value);
            if (script != Script.Common && script != Script.Inherited && script != Script.Unknown)
            {
                if (current is { } previous && previous != script)
                {
                    parts.Add((start, at - start));
                    start = at;
                }

                current = script;
            }

            at += rune.Utf16SequenceLength;
        }

        parts.Add((start, at - start));
        return parts;
    }

    private unsafe Font Load(ReadOnlyMemory<byte> data)
    {
        if (_font is not null && data.Equals(_data))
            return _font;

        _font?.Dispose();
        using var pin = data.Pin();
        using var blob = new Blob((IntPtr)pin.Pointer, data.Length, MemoryMode.Duplicate);
        using var face = new Face(blob, 0);
        _unitsPerEm = face.UnitsPerEm;
        _font = new Font(face);
        _font.SetScale(_unitsPerEm, _unitsPerEm);
        _data = data;
        return _font;
    }
}
