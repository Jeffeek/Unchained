using Unchained.Drawing;
using Unchained.Drawing.Encoders;
using Unchained.Drawing.Primitives;
using Unchained.Drawing.Text;
using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Core;
using Unchained.Pdf.Engine;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;
using Unchained.Pdf.Rendering.Abstractions;
using Unchained.Pdf.Rendering.Proprietary.Rendering;

namespace Unchained.Pdf.Rendering.Proprietary.Engine;

/// <summary>
///     <see cref="IPdfRenderer" /> implementation backed by FreeType2 (via FreeTypeSharp).
///     <para>
///         The FreeType2 native library ships with FreeTypeSharp for Windows, macOS, and
///         linux-x64; linux-arm64 is supplied by <c>Unchained.Drawing.Runtimes</c>. The
///         binding resolves the platform binary automatically and falls back to a
///         system-installed FreeType2 when no bundled copy is present.
///     </para>
///     <para>
///         Reference the <c>Unchained.Pdf.Rendering</c> package to use this class
///     </para>
/// </summary>
// ReSharper disable once MemberCanBeInternal
public sealed class UnchainedPdfRenderer : IPdfRenderer
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private int _disposed;

    // Four bytes per pixel have to fit into one array.
    private const long MaxPixels = int.MaxValue / 4;


    /// <summary>
    ///     Creates a new <see cref="UnchainedPdfRenderer" /> and initialises the FreeType2 library.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    ///     Thrown when the FreeType2 native library cannot be loaded.
    /// </exception>
    public UnchainedPdfRenderer()
    {
        try
        {
            FontsForDiagnostics = new FontCache();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new InvalidOperationException(
                "Could not initialise FreeType2. The native FreeType library should be " +
                "supplied automatically by FreeTypeSharp (Windows/macOS/linux-x64) or " +
                "Unchained.Drawing.Runtimes (linux-arm64); a system-installed FreeType2 also works. " +
                $"Inner: {ex.Message}",
                ex
            );
        }
    }

    /// <summary>
    ///     Number of text operators (Tj / TJ / ' / ") that threw an exception during
    ///     the most recent render. 0 = healthy. &gt;0 = font loading or shaping issue.
    ///     Set after every <see cref="RenderPageAsync" /> call; thread-safe because
    ///     renders are serialised by <c>_lock</c>.
    /// </summary>
    // ReSharper disable once MemberCanBePrivate.Global
    internal int LastTextErrors { get; private set; }

    /// <summary>Exposes the font cache for diagnostic tests.</summary>
    internal FontCache FontsForDiagnostics { get; }


    /// <summary>Glyph bitmaps successfully passed to BlitGlyphBitmap in the last render.</summary>
    internal int LastGlyphsAttempted { get; private set; }

    /// <summary>Glyph bitmaps skipped because LoadGlyph threw in the last render.</summary>
    internal int LastGlyphsSkipped { get; private set; }

    /// <inheritdoc />
    public async Task<byte[]> RenderPageAsync(
        IPdfPage page,
        RenderOptions options,
        CancellationToken ct = default
    )
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => RenderPage(page, options), ct).ConfigureAwait(false);
        }
        finally
        {
            _ = _lock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<byte[]>> RenderDocumentAsync(
        IPdfDocument document,
        RenderOptions options,
        CancellationToken ct = default
    )
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(
                    IReadOnlyList<byte[]> () =>
                    {
                        var results = new List<byte[]>(document.PageCount);
                        for (var i = 1; i <= document.PageCount; i++)
                        {
                            ct.ThrowIfCancellationRequested();
                            results.Add(RenderPage(document.Pages[i], options));
                        }

                        return results;
                    },
                    ct
                )
                .ConfigureAwait(false);
        }
        finally
        {
            _ = _lock.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        FontsForDiagnostics.Dispose();
        _lock.Dispose();
    }

    private byte[] RenderPage(IPdfPage page, RenderOptions options)
    {
        ObjectDisposedException.ThrowIf(_disposed == 1, this);

        var source = page as PdfPageAdapter;
        // One unit of the page may be larger than 1/72 inch (§14.11.2, Table 30).
        var unit = source is null ? 1 : source.Core.ResolveAny(source.Dictionary["UserUnit"]).ReadIntOrReal(1);
        var scale = options.Dpi / 72.0 * (unit > 0 && double.IsFinite(unit) ? unit : 1);
        // The size is cut to whole pixels, as PDFium does, but a rounding error must not cost a pixel.
        var width = Math.Max(1, Math.Floor((page.Width * scale) + 1e-6));
        var height = Math.Max(1, Math.Floor((page.Height * scale) + 1e-6));
        if (width * height > MaxPixels)
            throw new PdfException($"Page {page.PageNumber} would be {width} x {height} pixels, which is more than can be drawn. Use a lower resolution.");

        var buffer = new RasterBuffer((int)width, (int)height);
        buffer.Clear();

        // The visible box covers the image exactly, turned clockwise by /Rotate.
        var (x, y) = (page.CropOriginX, page.CropOriginY);
        var isTurned = page.Rotate is 90 or 270;
        var (scaleX, scaleY) = (width / page.Width, height / page.Height);
        var (boxWidth, boxHeight) = isTurned ? (page.Height, page.Width) : (page.Width, page.Height);
        double[] turn = page.Rotate switch
        {
            90 => [0, 1, 1, 0, 0, 0],
            180 => [-1, 0, 0, 1, boxWidth, 0],
            270 => [0, -1, -1, 0, boxHeight, boxWidth],
            _ => [1, 0, 0, -1, 0, boxHeight]
        };
        var matrix = Matrix2D.Multiply(Matrix2D.Multiply(Matrix2D.Translate(-x, -y), turn), [scaleX, 0, 0, scaleY, 0, 0]);

        var resources = source?.Core.ResolveDict(source.Core.GetInherited(source.Dictionary, PdfName.Resources));
        var renderer = new PageRenderer(buffer, FontsForDiagnostics, matrix, source?.Core, resources, source?.Core.ResolveDict(source.Dictionary["Group"]));
        renderer.Render(
            source is null ? page.GetContentOperators() : PageContentReader.GetPageOperators(source.Dictionary, source.Core),
            page.GetFontNameMap(),
            options.DrawAnnotations ? source?.Core.ResolveAnnots(source.Dictionary)?.Elements.Select(source.Core.ResolveDict).OfType<PdfDictionary>() : null
        );

        LastTextErrors = renderer.TextErrorCount;
        LastGlyphsAttempted = renderer.GlyphsAttempted;
        LastGlyphsSkipped = renderer.GlyphsSkipped;

        return options.Format switch
        {
            OutputFormat.Jpeg => JpegEncoder.Encode(buffer, options.JpegQuality),
            OutputFormat.Bmp => BmpEncoder.Encode(buffer),
            _ => PngEncoder.Encode(buffer)
        };
    }
}
