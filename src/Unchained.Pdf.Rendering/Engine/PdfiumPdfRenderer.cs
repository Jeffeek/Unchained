using PDFiumCore;
using System.Runtime.InteropServices;
using Unchained.Drawing;
using Unchained.Drawing.Encoders;
using Unchained.Pdf.Abstractions;
using Unchained.Pdf.Engine;
using Unchained.Pdf.Models;
using Unchained.Pdf.Rendering.Abstractions;

namespace Unchained.Pdf.Rendering.Engine;

/// <summary>
///     <see cref="IPdfRenderer" /> implementation backed by Pdfium (via PDFiumCore).
///     <para>
///         Pdfium is the C++ rendering engine used by Chrome, Android, and iOS WebView.
///         Reference the <c>Unchained.Pdf.Rendering</c> package to use this class.
///     </para>
/// </summary>
internal sealed class PdfiumPdfRenderer : IPdfRenderer
{
    // ReSharper disable once ChangeFieldTypeToSystemThreadingLock
    private static readonly object InitLock = new();
    // global render lock — PDFium native state not thread-safe on ARM64
    // ReSharper disable once ChangeFieldTypeToSystemThreadingLock
    private static readonly object RenderLock = new();
    private static bool _initialized;
    private static bool _available;

    private static bool EnsureInit()
    {
        if (_initialized)
            return _available;

        lock (InitLock)
        {
            if (_initialized)
                return _available;

            try
            {
                fpdfview.FPDF_InitLibrary();
                _available = true;
            }
            catch
            {
                _available = false;
            }

            _initialized = true;

            return _available;
        }
    }

    public async Task<byte[]> RenderPageAsync(IPdfPage page, RenderOptions options, CancellationToken ct = default)
    {
        if (page.PageNumber < 1 || page.PageNumber > page.Document.PageCount)
            throw new ArgumentOutOfRangeException(nameof(page.PageNumber));

        return (await RenderAsync(page.Document, page.PageNumber, page.PageNumber, options, ct).ConfigureAwait(false))[0];
    }

    public Task<IReadOnlyList<byte[]>> RenderDocumentAsync(IPdfDocument document, RenderOptions options, CancellationToken ct = default) =>
        RenderAsync(document, 1, document.PageCount, options, ct);

    public void Dispose()
    {
        // Pdfium uses process-wide state; no per-instance resources to release.
    }

    // ── Core render path ──────────────────────────────────────────────────────

    private static Task<IReadOnlyList<byte[]>> RenderAsync(IPdfDocument document, int first, int last, RenderOptions options, CancellationToken ct)
    {
        if (!EnsureInit())
            throw new InvalidOperationException("Pdfium native library not available.");

        return Task.Run(
            IReadOnlyList<byte[]> () =>
            {
                // The document is already open, so Pdfium gets a copy without encryption instead of the password.
                var bytes = document is PdfDocumentAdapter { IsEncrypted: true } encrypted ? encrypted.Serialize(null) : document.Bytes.ToArray();
                var results = new List<byte[]>(last - first + 1);

                // Pdfium keeps reading the bytes until the document is closed.
                var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                try
                {
                    // One page at a time, so that other threads get their turn.
                    for (var page = first; page <= last; page++)
                    {
                        ct.ThrowIfCancellationRequested();
                        results.Add(Encode(RenderPage(pin.AddrOfPinnedObject(), bytes.Length, page, options), options));
                    }
                }
                finally
                {
                    pin.Free();
                }

                return results;
            },
            ct
        );
    }

    private static byte[] Encode(RasterBuffer image, RenderOptions options) => options.Format switch
    {
        OutputFormat.Jpeg => JpegEncoder.Encode(image, options.JpegQuality),
        OutputFormat.Bmp => BmpEncoder.Encode(image),
        _ => PngEncoder.Encode(image)
    };

    private static RasterBuffer RenderPage(IntPtr pdf, int length, int pageNumber, RenderOptions options)
    {
        lock (RenderLock)
        {
            FpdfDocumentT? doc = null;
            FpdfPageT? fpage = null;
            FpdfBitmapT? bitmap = null;
            try
            {
                doc = fpdfview.FPDF_LoadMemDocument(pdf, length, null) ?? throw new InvalidOperationException("Failed to load PDF document.");

                var pageCount = fpdfview.FPDF_GetPageCount(doc);
                if (pageNumber < 1 || pageNumber > pageCount)
                    throw new ArgumentOutOfRangeException(nameof(pageNumber));

                // Load page (0-based index)
                fpage = fpdfview.FPDF_LoadPage(doc, pageNumber - 1) ?? throw new InvalidOperationException("Failed to load PDF page.");

                // Compute pixel dimensions
                var widthPt = fpdfview.FPDF_GetPageWidthF(fpage);
                var heightPt = fpdfview.FPDF_GetPageHeightF(fpage);
                var scale = options.Dpi / 72.0;
                var pixW = Math.Max(1, (int)Math.Ceiling(widthPt * scale));
                var pixH = Math.Max(1, (int)Math.Ceiling(heightPt * scale));

                // Create BGRA bitmap, fill with white, render
                bitmap = fpdfview.FPDFBitmapCreate(pixW, pixH, 0 /* no alpha */) ?? throw new InvalidOperationException("Failed to create bitmap.");

                // ReSharper disable once BadListLineBreaks
                _ = fpdfview.FPDFBitmapFillRect(bitmap, 0, 0, pixW, pixH, 0xFFFFFFFF);

                // FPDF_ANNOT = 0x01 — also render annotations (matches Chrome's default view)
                // ReSharper disable BadListLineBreaks
                fpdfview.FPDF_RenderPageBitmap(bitmap, fpage, 0, 0, pixW, pixH, 0, options.DrawAnnotations ? 0x01 : 0);
                // ReSharper restore BadListLineBreaks

                return ToRaster(fpdfview.FPDFBitmapGetBuffer(bitmap), fpdfview.FPDFBitmapGetStride(bitmap), pixW, pixH);
            }
            finally
            {
                if (bitmap is not null)
                    fpdfview.FPDFBitmapDestroy(bitmap);
                if (fpage is not null)
                    fpdfview.FPDF_ClosePage(fpage);
                if (doc is not null)
                    fpdfview.FPDF_CloseDocument(doc);
            }
        }
    }

    // Pdfium stores B, G, R and an unused byte.
    private static RasterBuffer ToRaster(IntPtr scan0, int stride, int width, int height)
    {
        var raster = new RasterBuffer(width, height);
        var rgba = raster.ToArgbBytes();
        for (var row = 0; row < height; row++)
            Marshal.Copy(scan0 + (row * stride), rgba, row * width * 4, width * 4);
        for (var i = 0; i < rgba.Length; i += 4)
            (rgba[i], rgba[i + 2], rgba[i + 3]) = (rgba[i + 2], rgba[i], 255);
        return raster;
    }
}
