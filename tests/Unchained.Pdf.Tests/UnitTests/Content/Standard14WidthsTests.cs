using Shouldly;
using Unchained.Pdf.Content;
using Xunit;

namespace Unchained.Pdf.Tests.UnitTests.Content;

/// <summary>Widths of the standard fonts (Adobe Core 14 AFM files).</summary>
public sealed class Standard14WidthsTests
{
    [
        Theory,
        InlineData("ZapfDingbats", 161, 732),
        InlineData("ZapfDingbats", 214, 1016),
        InlineData("ZapfDingbats", 254, 918),
        InlineData("ZapfDingbats", 240, 0),
        InlineData("Times-Italic", 'F', 611),
        InlineData("Times-Italic", 'W', 833),
        InlineData("Times-BoldItalic", 'b', 500),
        InlineData("Times-BoldItalic", 'w', 667),
        InlineData("Helvetica", '\'', 191),
        InlineData("Times-Roman", '\'', 180)
    ]
    public void StandardFont_WidthsComeFromTheMetricsFiles(string font, int code, int width) => Standard14Widths.Get(font, code).ShouldBe(width);
}
