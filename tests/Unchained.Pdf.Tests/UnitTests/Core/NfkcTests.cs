using System.Text;
using Shouldly;
using Unchained.Pdf.Core;
using Xunit;

namespace Unchained.Pdf.Tests.UnitTests.Core;

/// <summary>Unicode normalization of passwords (RFC 4013, RFC 3454).</summary>
public sealed class NfkcTests
{
    // The library brings its own tables, because the framework normalizes nothing in invariant globalization mode.
    [Fact]
    public void Nfkc_AgreesWithTheFramework()
    {
        for (var c = 0x20; c < 0x3400; c++)
        {
            // Unicode 3.2 is what RFC 3454 asks for; the characters it lacks are left alone.
            var text = ((char)c).ToString();
            var result = Nfkc.Normalize(text);
            if (result != text)
                result.ShouldBe(text.Normalize(NormalizationForm.FormKC), $"U+{c:X4}");
        }

        foreach (var text in (string[])["Å\u0327", "q\u0307\u0323", "\u1100\u1161\u11A8", "\uAC00\u11A8", "ﬃ①Ⅸ㎏", "\u0344", "가각", "\uD87E\uDC00", "e\u0301\u0301", "\u0301e"])
            Nfkc.Normalize(text).ShouldBe(text.Normalize(NormalizationForm.FormKC), text);
    }
}
