using FreeTypeSharp;
using HarfBuzzSharp;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Unchained.Drawing.Constants;
using Buffer = HarfBuzzSharp.Buffer;
using Face = HarfBuzzSharp.Face;

namespace Unchained.Drawing.Text;

/// <summary>
///     Owns the FreeType2 library handle, one HarfBuzz font per loaded typeface,
///     and the corresponding raw font bytes used to create both.
///     Standard 14 fonts are substituted with bundled DejaVu fonts (Bitstream Vera / SIL OFL).
///     Unrecognised fonts fall back to bundled NotoSans-Regular (SIL OFL).
///     Chinese, Japanese and Korean characters come from the bundled Noto Sans CJK (SIL OFL), on request.
/// </summary>
internal sealed class FontCache : IDisposable
{
    // Each entry: FreeType2 face + HarfBuzz font + the GCHandle that pins the font bytes.
    // FreeType's FT_New_Memory_Face keeps a raw pointer to the byte buffer for the face's
    // lifetime, so the array must stay pinned until the face is disposed — otherwise GC could
    // move it and leave FreeType with a dangling pointer.
    private readonly Dictionary<string, (GlyphFace Face, Font HbFont, GCHandle Pin)> _fonts =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly FreeTypeLibrary _ftLibrary;
    private readonly GlyphFace?[] _cjk = new GlyphFace?[4];
    private readonly Font?[] _cjkVertical = new Font?[4]; // HarfBuzz fonts, made only for vertical text

    private const string CjkResource = "NotoSansCJK-Regular.ttc";

    private static readonly Feature VerticalForms = new(Tag.Parse("vert"));

    // Without one, HarfBuzz takes the language of the computer.
    private static readonly Language NoLanguage = new("und");

    private bool _disposed;

    public FontCache() => _ftLibrary = new FreeTypeLibrary();

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        foreach (var (face, hbFont, pin) in _fonts.Values)
        {
            hbFont.Dispose();
            face.Dispose();
            if (pin.IsAllocated)
                pin.Free();
        }

        _fonts.Clear();
        foreach (var font in _cjkVertical)
            font?.Dispose();
        foreach (var face in _cjk)
            face?.Dispose();
        _ftLibrary.Dispose();
    }

    /// <summary>
    ///     Returns the FreeType2 face and HarfBuzz font for the named typeface.
    ///     When <paramref name="embeddedBytes" /> are provided they are used directly;
    ///     otherwise a bundled substitute font is selected.
    /// </summary>
    public (GlyphFace Face, Font HbFont) GetFonts(string fontName, byte[]? embeddedBytes = null)
    {
        // Subsets of one font often share the /BaseFont name, and may even have the same length,
        // so the content itself has to be part of the key.
        var cacheKey = embeddedBytes is { Length: > 0 }
            ? $"{fontName}:{Convert.ToHexString(SHA256.HashData(embeddedBytes))}"
            : fontName;

        if (_fonts.TryGetValue(cacheKey, out var cached))
            return (cached.Face, cached.HbFont);

        var isSubstitute = embeddedBytes is not { Length: > 0 };
        var bytes = isSubstitute ? LoadSubstituteFont(fontName) : embeddedBytes!;

        // CreatePair may throw if the font bytes are malformed (truncated CFF, corrupt
        // TrueType, etc.). Fall back to the substitute font so glyph rendering continues.
        (GlyphFace Face, Font HbFont, GCHandle Pin) pair;
        try
        {
            pair = CreatePair(bytes);
        }
        catch
        {
            isSubstitute = true;
            pair = CreatePair(LoadSubstituteFont(fontName));
        }

        pair.Face.IsSubstitute = isSubstitute;

        _fonts[cacheKey] = pair;
        return (pair.Face, pair.HbFont);
    }

    public GlyphFace GetFace(string fontName, byte[]? embeddedBytes = null) =>
        GetFonts(fontName, embeddedBytes).Face;

    /// <summary>Returns the bundled CJK font for one language. It is a substitute font without a HarfBuzz font.</summary>
    public unsafe GlyphFace GetCjkFace(CjkFace language)
    {
        if (_cjk[(int)language] is { } cached)
            return cached;

        // A resource stream points into the loaded assembly, which outlives this cache: the faces share it without a copy.
        using var stream = (UnmanagedMemoryStream)OpenResource(CjkResource);
        return _cjk[(int)language] = new GlyphFace(_ftLibrary, (nint)stream.PositionPointer, (int)stream.Length, (int)language) { IsSubstitute = true };
    }

    /// <summary>
    ///     The glyph that the <c>vert</c> feature of the CJK font puts in place of a character in vertical text, or 0
    ///     when the character keeps its shape.
    /// </summary>
    public uint GetVerticalGlyph(CjkFace language, int codePoint)
    {
        var font = _cjkVertical[(int)language] ??= CreateVerticalFont(language);
        using var buffer = new Buffer();
        buffer.AddUtf32([codePoint]);
        buffer.Direction = Direction.TopToBottom;
        buffer.Language = NoLanguage;
        buffer.GuessSegmentProperties(); // the script
        font.Shape(buffer, VerticalForms);
        var shaped = buffer.GetGlyphInfoSpan();
        return shaped.Length == 1 && shaped[0].Codepoint != GetCjkFace(language).GetCharIndex((uint)codePoint) ? shaped[0].Codepoint : 0;
    }

    private static unsafe Font CreateVerticalFont(CjkFace language)
    {
        using var stream = (UnmanagedMemoryStream)OpenResource(CjkResource);
        using var blob = new Blob((nint)stream.PositionPointer, (int)stream.Length, MemoryMode.ReadOnly);
        using var face = new Face(blob, (int)language);
        return new Font(face);
    }

    private (GlyphFace Face, Font HbFont, GCHandle Pin) CreatePair(IReadOnlyCollection<byte> fontBytes)
    {
        // Pin fontBytes for the lifetime of the GlyphFace. FreeType's FT_New_Memory_Face keeps
        // a raw pointer into this buffer; if GC moves the array, FreeType reads stale memory and
        // bitmap data becomes corrupt. Freed in Dispose.
        var pin = GCHandle.Alloc(fontBytes, GCHandleType.Pinned);
        var face = new GlyphFace(_ftLibrary, pin.AddrOfPinnedObject(), fontBytes.Count);

        // HarfBuzz needs its own copy (MemoryMode.Duplicate); the temporary pin is released
        // immediately after the blob is built.
        var gch = GCHandle.Alloc(fontBytes, GCHandleType.Pinned);
        Font hbFont;
        try
        {
            using var blob = new Blob(gch.AddrOfPinnedObject(), fontBytes.Count, MemoryMode.Duplicate);
            using var hbFace = new Face(blob, 0);
            hbFont = new Font(hbFace);
            hbFont.SetScale(face.UnitsPerEm, face.UnitsPerEm);
        }
        finally
        {
            gch.Free();
        }

        return (face, hbFont, pin);
    }

    // ── Font selection ────────────────────────────────────────────────────────

    private static byte[] LoadSubstituteFont(string fontName) =>
        LoadEmbeddedFont(SelectResourceName(fontName));

    private static string SelectResourceName(string fontName) => fontName switch
    {
        FontFallbackNames.HelveticaBold or FontFallbackNames.FallbackArialBold => "DejaVuSans-Bold.ttf",
        FontFallbackNames.HelveticaBoldOblique or FontFallbackNames.FallbackArialBoldItalic => "DejaVuSans-BoldOblique.ttf",
        FontFallbackNames.HelveticaOblique or FontFallbackNames.FallbackArialItalic => "DejaVuSans-Oblique.ttf",
        FontFallbackNames.Helvetica or "Helvetica-Regular"
            or FontFallbackNames.FallbackArial or "Arial-Regular"
            or FontFallbackNames.FallbackCalibri or "Calibri-Regular" => "DejaVuSans-Regular.ttf",
        FontFallbackNames.TimesBold or FontFallbackNames.FallbackTimesBoldItalic => "DejaVuSerif-Bold.ttf",
        FontFallbackNames.TimesRoman or FontFallbackNames.FallbackTimesItalic => "DejaVuSerif-Regular.ttf",
        FontFallbackNames.CourierBold or FontFallbackNames.CourierBoldOblique => "DejaVuSansMono-Bold.ttf",
        FontFallbackNames.Courier or FontFallbackNames.CourierOblique => "DejaVuSansMono-Regular.ttf",
        _ when fontName.StartsWith("Liberation", StringComparison.Ordinal) => fontName + ".ttf",
        _ => "NotoSans-Regular.ttf"
    };

    private static byte[] LoadEmbeddedFont(string resourceFileName)
    {
        using var stream = OpenResource(resourceFileName);
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private static Stream OpenResource(string resourceFileName)
    {
        var asm = typeof(FontCache).Assembly;
        var resourceName = $"Unchained.Drawing.Text.Fonts.{resourceFileName}";
        return asm.GetManifestResourceStream(resourceName)
               ?? throw new InvalidOperationException(
                   $"Bundled font resource '{resourceName}' not found in " +
                   $"'{asm.GetName().Name}'. Ensure the font files are included " +
                   "as EmbeddedResource in the project."
               );
    }

    /// <summary>
    ///     Diagnostic helper used by tests. Shapes the character through HarfBuzz,
    ///     loads the glyph through FreeType2, and returns a human-readable summary.
    ///     Returns an error description instead of throwing.
    /// </summary>
    public string DiagnoseGlyphRender(
        string fontName,
        byte[]? embeddedBytes,
        char ch,
        int pixelSize
    )
    {
        try
        {
            var (face, hbFont) = GetFonts(fontName, embeddedBytes);

            face.SetPixelSize((uint)pixelSize);
            var hbScale = pixelSize * 64;
            hbFont.SetScale(hbScale, hbScale);

            using var buf = new Buffer();
            buf.AddUtf8(ch.ToString());
            buf.GuessSegmentProperties();
            hbFont.Shape(buf);

            var infos = buf.GlyphInfos;
            var positions = buf.GlyphPositions;

            if (infos.Length == 0)
                return $"FAIL: HarfBuzz produced 0 glyphs for '{ch}' in font '{fontName}'";

            var glyphId = infos[0].Codepoint;
            var xAdv = positions[0].XAdvance;

            if (!face.TryLoadGlyph(glyphId))
                return $"FAIL: LoadGlyph({glyphId}) failed for '{ch}' in font '{fontName}'";

            var bm = face.GetGlyphBitmap();

            var nonZero = -1;
            const int maxGlyphDim = 4096;
            if (bm.Buffer != IntPtr.Zero && bm is { Width: > 0 and <= maxGlyphDim, Rows: > 0 and <= maxGlyphDim })
            {
                var absPitch = Math.Abs(bm.Pitch);
                if (absPitch is > 0 and <= maxGlyphDim * 4)
                {
                    var rawBytes = new byte[absPitch * bm.Rows];
                    Marshal.Copy(bm.Buffer, rawBytes, 0, rawBytes.Length);
                    nonZero = rawBytes.Count(static b => b > 0);
                }
            }

            return $"OK: glyphId={glyphId}, xAdv={xAdv}, " +
                   $"bitmap={bm.Width}x{bm.Rows}, mode={bm.PixelMode}, " +
                   $"nonZeroAlpha={nonZero}, " +
                   $"bearingL={bm.Left}, bearingT={bm.Top}";
        }
        catch (Exception ex)
        {
            return $"EXCEPTION in DiagnoseGlyphRender: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}";
        }
    }
}

/// <summary>The faces of the bundled CJK collection; the values are their indices in the file.</summary>
internal enum CjkFace
{
    Japanese,
    Korean,
    SimplifiedChinese,
    TraditionalChinese
}
