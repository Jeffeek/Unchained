# Unchained.Pdf.Rendering

PDF page rasterization for .NET. Renders the pages of a document that `Unchained.Pdf` has loaded to PNG, JPEG or BMP images. The renderer is written in .NET for this suite; fonts are drawn with [FreeType2](https://freetype.org).

**Targets:** `net11.0` · `net10.0`  
**License:** MIT

---

## Installation

```xml
<PackageReference Include="Unchained.Pdf.Rendering" Version="0.1.0" />
```

This single package reference pulls everything needed:
- `Unchained.Pdf` — the core PDF engine
- `Unchained.Drawing.Text` — fonts, FreeType2 and image decoders, with native binaries for Windows, Linux and macOS

---

## Usage

```csharp
using Unchained.Pdf.Engine;
using Unchained.Pdf.Models;
using Unchained.Pdf.Rendering;

using var processor = new DocumentProcessor();
using var renderer = PdfRendererFactory.CreateRenderer();

await using var doc = await processor.LoadAsync("document.pdf");

// One page
byte[] png = await renderer.RenderPageAsync(doc.Pages[1], new RenderOptions(Dpi: 150));
await File.WriteAllBytesAsync("page1.png", png);

// All pages, in document order
IReadOnlyList<byte[]> pages = await renderer.RenderDocumentAsync(doc, new RenderOptions(Dpi: 72));
for (var i = 0; i < pages.Count; i++)
    await File.WriteAllBytesAsync($"page{i + 1}.png", pages[i]);
```

The renderer draws the document as it is in memory, including edits that are not saved yet. A document that was opened with a password needs nothing more.

### RenderOptions

| Option | Default | Meaning |
|---|---|---|
| `Dpi` | 150 | Resolution. 72 gives one pixel per point |
| `Format` | `OutputFormat.Png` | `Png`, `Jpeg` or `Bmp` |
| `JpegQuality` | 85 | 1 to 100, only for JPEG |
| `DrawAnnotations` | `true` | Whether annotations and form fields are drawn |

```csharp
new RenderOptions(Dpi: 300)
new RenderOptions(Dpi: 150, Format: OutputFormat.Jpeg, JpegQuality: 70)
new RenderOptions(Dpi: 150) { DrawAnnotations = false }
```

---

## Notes

- A renderer draws one page at a time. Calls from several threads are safe; to draw pages at the same time, create one renderer per thread.
- When FreeType2 cannot be loaded, `CreateRenderer` throws an `InvalidOperationException`.
- A renderer that has been disposed throws an `ObjectDisposedException`.
- A page that is too large for the chosen resolution throws a `PdfException`.
- The image size is rounded down to whole pixels.
- Images are opaque, on a white background.

---

## License

MIT. The licenses of the bundled components are in `THIRD_PARTY_NOTICES.md` in the package.

[GitHub](https://github.com/Jeffeek/Unchained) · [Report an issue](https://github.com/Jeffeek/Unchained/issues)
