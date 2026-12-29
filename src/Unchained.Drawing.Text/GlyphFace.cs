using System.Text;
using FreeTypeSharp;
using static FreeTypeSharp.FT;
using static FreeTypeSharp.FT_LOAD;

namespace Unchained.Drawing.Text;

/// <summary>
///     Owns a FreeType2 face (created from in-memory font bytes) and exposes the narrow set
///     of operations the renderers need: sizing, glyph loading + rasterization, char-index
///     lookup, advance measurement, and access to the rendered bitmap and glyph outline.
///     This is the only type that touches the FreeType backend directly — consumers work
///     against <see cref="GlyphFace" /> so the backend can be swapped in one place.
/// </summary>
internal sealed unsafe class GlyphFace : IDisposable
{
    private bool _disposed;
    private FT_FaceRec_* _face;

    internal GlyphFace(FreeTypeLibrary library, nint fontData, int dataLength, int faceIndex = 0)
    {
        FT_FaceRec_* face;
        var error = FT_New_Memory_Face(library.Native, (byte*)fontData, dataLength, faceIndex, &face);
        if (error != FT_Error.FT_Err_Ok)
            throw new FreeTypeException(error);

        _face = face;
        Data = fontData;
    }

    /// <summary>The font file in memory that the face reads.</summary>
    internal nint Data { get; }

    /// <summary>Font units per em — used to scale the HarfBuzz font to match.</summary>
    public ushort UnitsPerEm => _face->units_per_EM;

    /// <summary>Whether a bundled font stands in for the font that was asked for.</summary>
    public bool IsSubstitute { get; internal set; }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (_face == null)
            return;

        _ = FT_Done_Face(_face);
        _face = null;
    }

    /// <summary>Sets the rasterization size in whole pixels.</summary>
    public void SetPixelSize(uint pixelSize) => FT_Set_Pixel_Sizes(_face, 0, pixelSize);

    /// <summary>Maps a Unicode character code to a glyph index via the font's charmap.</summary>
    public uint GetCharIndex(uint charCode) => FT_Get_Char_Index(_face, charCode);

    /// <summary>
    ///     Loads and rasterizes the glyph at <paramref name="glyphIndex" />.
    ///     Returns <see langword="false" /> when FreeType rejects the glyph (caller skips it).
    /// </summary>
    public bool TryLoadGlyph(uint glyphIndex, bool hinting = false)
    {
        // FT_LOAD_DEFAULT triggers auto-hinting (afmodule.c) which can fail on embedded
        // subset fonts (their bytecode tables may be truncated/missing). We disable the
        // auto-hinter so the native hinter (ttinterp.c) handles it directly.
        // ReSharper disable once BitwiseOperatorOnEnumWithoutFlags
        var flags = FT_LOAD_RENDER | (hinting ? FT_LOAD_DEFAULT : FT_LOAD_NO_HINTING);
        return FT_Load_Glyph(_face, glyphIndex, flags) == FT_Error.FT_Err_Ok;
    }

    /// <summary>
    ///     Loads the glyph outline without rasterizing (for stroke/clip text render modes).
    ///     Returns <see langword="false" /> when FreeType rejects the glyph.
    /// </summary>
    public bool TryLoadGlyphOutline(uint glyphIndex)
    {
        // ReSharper disable once BitwiseOperatorOnEnumWithoutFlags
        const FT_LOAD flags = FT_LOAD_NO_BITMAP | FT_LOAD_NO_HINTING;
        return FT_Load_Glyph(_face, glyphIndex, flags) == FT_Error.FT_Err_Ok;
    }

    /// <summary>
    ///     Horizontal advance of <paramref name="glyphIndex" /> in 16.16 fixed-point pixels at
    ///     the current size. Returns 0 when FreeType cannot measure it.
    /// </summary>
    public long GetAdvance(uint glyphIndex)
    {
        nint advance;
        return FT_Get_Advance(_face, glyphIndex, FT_LOAD_DEFAULT, &advance) == FT_Error.FT_Err_Ok
            ? advance
            : 0;
    }

    /// <summary>
    ///     Reads the rasterized glyph bitmap of the last loaded glyph. Fields come straight
    ///     from the correctly-marshaled FreeType structs — no hand-coded offsets.
    /// </summary>
    public GlyphBitmap GetGlyphBitmap()
    {
        var slot = _face->glyph;
        var bitmap = slot->bitmap;
        return new GlyphBitmap(
            (int)bitmap.width,
            (int)bitmap.rows,
            bitmap.pitch,
            (nint)bitmap.buffer,
            (int)bitmap.pixel_mode,
            slot->bitmap_left,
            slot->bitmap_top
        );
    }

    /// <summary>Finds a glyph through one character map, or returns 0. An <paramref name="encoding" /> of -1 takes any.</summary>
    public uint GetCharIndex(int platform, int encoding, uint charCode)
    {
        for (var i = 0; i < _face->num_charmaps; i++)
        {
            var map = _face->charmaps[i];
            if (map->platform_id != platform || (encoding >= 0 && map->encoding_id != encoding))
                continue;

            var selected = _face->charmap;
            if (FT_Set_Charmap(_face, map) != FT_Error.FT_Err_Ok)
                continue;

            var glyph = FT_Get_Char_Index(_face, charCode);
            _ = FT_Set_Charmap(_face, selected);
            if (glyph != 0)
                return glyph;
        }

        return 0;
    }

    /// <summary>Finds a glyph by its PostScript name, or returns 0.</summary>
    public uint GetNameIndex(string glyphName)
    {
        fixed (byte* p = Encoding.UTF8.GetBytes(glyphName + '\0'))
            return FT_Get_Name_Index(_face, p);
    }

    /// <summary>
    ///     Reads a glyph as cubic curves in em units, y up: a start point followed by three points per curve for every
    ///     contour. Null when the glyph does not exist or is damaged. <paramref name="emboldening" />, in em units, makes
    ///     every line that much thicker without changing the advance.
    /// </summary>
    public GlyphOutline? GetOutline(uint glyphIndex, double emboldening = 0)
    {
        // ReSharper disable BitwiseOperatorOnEnumWithoutFlags
        const FT_LOAD flags = FT_LOAD_NO_BITMAP | FT_LOAD_NO_HINTING | FT_LOAD_NO_SCALE;
        // ReSharper restore BitwiseOperatorOnEnumWithoutFlags
        if (FT_Load_Glyph(_face, glyphIndex, flags) != FT_Error.FT_Err_Ok)
            return null;

        var em = Math.Max(1.0, UnitsPerEm);
        if (emboldening > 0)
        {
            // The outline grows to the right and upward; half of it back keeps the glyph in its place.
            var strength = (int)Math.Round(emboldening * em);
            _ = FT_Outline_EmboldenXY(&_face->glyph->outline, strength, strength);
            FT_Outline_Translate(&_face->glyph->outline, -strength / 2, -strength / 2);
        }

        var outline = _face->glyph->outline;
        var contours = new List<(double X, double Y)[]>();
        for (int c = 0, first = 0; c < outline.n_contours && outline.points != null; c++)
        {
            int last = outline.contours[c];
            if (last - first >= 2)
                contours.Add(ReadContour(outline, first, last, em));
            first = last + 1;
        }

        return new GlyphOutline(contours, _face->glyph->metrics.horiAdvance / em);
    }

    private static (double X, double Y)[] ReadContour(FT_Outline_ outline, int first, int last, double em)
    {
        // Start at a point on the curve. A TrueType contour may have none; then the middle of two control points is one.
        var count = last - first + 1;
        var start = 0;
        while (start < count && !IsOn(start))
            start++;
        var begin = start < count ? At(start) : Middle(At(0), At(count - 1));
        var from = start < count ? start + 1 : 0;
        var remaining = start < count ? count - 1 : count;

        var result = new List<(double X, double Y)>((3 * count) + 1) { begin };
        for (var i = 0; i < remaining; i++)
        {
            var point = At(from + i);
            var current = result[^1];
            var next = i + 1 < remaining ? At(from + i + 1) : begin;
            if (IsOn(from + i))
                AddQuadratic(current, Middle(current, point), point);
            else if (IsCubic(from + i))
            {
                result.AddRange([point, next, i + 2 < remaining ? At(from + i + 2) : begin]);
                i += 2;
            }
            else if (i + 1 >= remaining || IsOn(from + i + 1))
            {
                AddQuadratic(current, point, next);
                i++;
            }
            else
                AddQuadratic(current, point, Middle(point, next));
        }

        if (result[^1] != begin)
            AddQuadratic(result[^1], Middle(result[^1], begin), begin);
        return [.. result];

        bool IsOn(int i) => (outline.tags[first + (i % count)] & 1) != 0;

        bool IsCubic(int i) => (outline.tags[first + (i % count)] & 2) != 0;

        (double X, double Y) At(int i) => (outline.points[first + (i % count)].x / em, outline.points[first + (i % count)].y / em);

        void AddQuadratic((double X, double Y) a, (double X, double Y) control, (double X, double Y) b) => result.AddRange(
            [
                ((a.X + (2 * control.X)) / 3, (a.Y + (2 * control.Y)) / 3),
                ((b.X + (2 * control.X)) / 3, (b.Y + (2 * control.Y)) / 3),
                b
            ]
        );
    }

    private static (double X, double Y) Middle((double X, double Y) a, (double X, double Y) b) => ((a.X + b.X) / 2, (a.Y + b.Y) / 2);

    /// <summary>
    ///     Returns the outline of the last loaded glyph as one polyline per contour, in
    ///     26.6 fixed-point font pixels (X right, Y up). Off-curve control points are kept
    ///     as-is; callers approximate them as line segments. Empty when the glyph has no
    ///     outline (e.g. a bitmap-only or empty glyph).
    /// </summary>
    public IReadOnlyList<(double X, double Y)[]> GetGlyphContours()
    {
        var outline = _face->glyph->outline;
        var pointCount = outline.n_points;
        var contourCount = outline.n_contours;
        if (pointCount <= 0 || contourCount <= 0 || outline.points == null || outline.contours == null)
            return [];

        var result = new List<(double X, double Y)[]>(contourCount);
        var start = 0;
        for (var c = 0; c < contourCount; c++)
        {
            int end = outline.contours[c];
            var count = end - start + 1;
            if (count > 0)
            {
                var poly = new (double X, double Y)[count];
                for (var j = 0; j < count; j++)
                {
                    var point = outline.points[start + j];
                    poly[j] = (point.x / 64.0, point.y / 64.0);
                }

                result.Add(poly);
            }

            start = end + 1;
        }

        return result;
    }
}

/// <summary>
///     Snapshot of a rendered FreeType glyph bitmap. <see cref="Buffer" /> points into native
///     memory owned by the face and is only valid until the next glyph is loaded.
/// </summary>
/// <param name="Width">Bitmap width in pixels.</param>
/// <param name="Rows">Bitmap height in pixels.</param>
/// <param name="Pitch">Bytes per row; negative when rows run bottom-up.</param>
/// <param name="Buffer">Pointer to the first byte of pixel data.</param>
/// <param name="PixelMode">FreeType pixel mode (1 = mono, 2 = gray).</param>
/// <param name="Left">Horizontal bearing — pixels from the pen X to the bitmap's left edge.</param>
/// <param name="Top">Vertical bearing — pixels from the baseline up to the bitmap's top edge.</param>
internal readonly record struct GlyphBitmap(
    int Width,
    int Rows,
    int Pitch,
    nint Buffer,
    int PixelMode,
    int Left,
    int Top
);

/// <summary>The contours of a glyph as cubic curves, and its advance width, in em units.</summary>
internal sealed record GlyphOutline(IReadOnlyList<(double X, double Y)[]> Contours, double Advance);
