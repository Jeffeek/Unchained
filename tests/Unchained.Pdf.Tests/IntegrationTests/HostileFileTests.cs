using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Shouldly;
using Unchained.Pdf.Content;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Parsing.Filters;
using Unchained.Pdf.Tests.Shared;
using Xunit;

namespace Unchained.Pdf.Tests.IntegrationTests;

/// <summary>Predictors (ISO 32000-1 §7.4.4.4) and files built to hang or crash a reader.</summary>
public sealed class HostileFileTests : PdfTestBase
{
    private const string Catalog = "<< /Type /Catalog /Pages 2 0 R >>";
    private const string Pages = "<< /Type /Pages /Kids [3 0 R] /Count 1 >>";
    private const string Page = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>";

    private static byte[] Deflate(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, true))
            z.Write(data);
        return ms.ToArray();
    }

    private static byte[] Decode(byte[] encoded, params (string Key, int Value)[] parms) =>
        StreamFilters.Decode(
                new PdfStream(
                    new PdfDictionary(
                        new Dictionary<string, PdfObject>
                        {
                            ["Filter"] = PdfName.Get("FlateDecode"),
                            ["DecodeParms"] = new PdfDictionary(parms.ToDictionary(static p => p.Key, static PdfObject (p) => new PdfInteger(p.Value)))
                        }
                    ),
                    Deflate(encoded)
                )
            )
            .ToArray();

    [Fact]
    public void PngPredictor_AllFiveRowFilters_AreReversed()
    {
        byte[] rows =
        [
            0, 10, 20, 30, // none
            1, 10, 10, 10, // sub:     10 20 30
            2, 1, 1, 1,    // up:      11 21 31
            3, 5, 5, 5,    // average: 10 20 30 (halves of 11, 10+21, 20+31)
            4, 1, 1, 1     // paeth:   11 21 31
        ];

        Decode(rows, ("Predictor", 15), ("Columns", 3))
            .ShouldBe([10, 20, 30, 10, 20, 30, 11, 21, 31, 10, 20, 30, 11, 21, 31]);
    }

    [Fact]
    public void PngPredictor_IncompleteLastRow_KeepsWhatIsThere() =>
        Decode([0, 1, 2, 3, 0, 4, 5], ("Predictor", 12), ("Columns", 3)).ShouldBe([1, 2, 3, 4, 5]);

    [
        Theory,
        InlineData(8, 1, new byte[] { 1, 1, 1, 5, 1, 1 }, new byte[] { 1, 2, 3, 5, 6, 7 }),
        InlineData(8, 3, new byte[] { 1, 2, 3, 1, 1, 1, 1, 1, 1 }, new byte[] { 1, 2, 3, 2, 3, 4, 3, 4, 5 }),
        InlineData(16, 1, new byte[] { 0, 255, 0, 1, 0, 1 }, new byte[] { 0, 255, 1, 0, 1, 1 }),
        InlineData(4, 1, new byte[] { 0x11, 0x10 }, new byte[] { 0x12, 0x30 }),
        InlineData(1, 1, new byte[] { 0b1010_0000 }, new byte[] { 0b1100_0000 })
    ]
    public void TiffPredictor_AddsTheLeftNeighbour(int bits, int colors, byte[] encoded, byte[] expected) =>
        Decode(encoded, ("Predictor", 2), ("Columns", 3), ("Colors", colors), ("BitsPerComponent", bits)).ShouldBe(expected);

    [
        Theory,
        InlineData(12, 0, 1, 8),
        InlineData(12, int.MaxValue, 32, 16),
        InlineData(12, 3, 1, 7),
        InlineData(12, 3, 0, 8),
        InlineData(7, 3, 1, 8)
    ]
    public void Predictor_ImpossibleParameters_AreAClearError(int predictor, int columns, int colors, int bits) =>
        Should.Throw<PdfException>(() => Decode(
                [0, 1, 2, 3],
                ("Predictor", predictor),
                ("Columns", columns),
                ("Colors", colors),
                ("BitsPerComponent", bits)
            )
        );

    [Fact]
    public async Task XrefStream_WithPngPredictor_Opens()
    {
        var sb = new StringBuilder("%PDF-1.7\n");
        var rows = new List<byte[]> { new byte[] { 0, 0, 0, 255 } };
        foreach (var (body, index) in new[] { Catalog, Pages, Page }.Select(static (body, index) => (body, index)))
        {
            rows.Add([1, (byte)(sb.Length >> 8), (byte)sb.Length, 0]);
            sb.Append($"{index + 1} 0 obj\n{body}\nendobj\n");
        }

        var start = sb.Length;
        rows.Add([1, (byte)(start >> 8), (byte)start, 0]);
        var predicted = rows.SelectMany((row, r) => new byte[] { 2 }.Concat(row.Select((b, i) => (byte)(b - (r == 0 ? 0 : rows[r - 1][i]))))).ToArray();
        var data = Encoding.Latin1.GetString(Deflate(predicted));
        sb.Append($"4 0 obj\n<< /Type /XRef /Size 5 /Root 1 0 R /W [1 2 1] /Filter /FlateDecode /DecodeParms << /Predictor 12 /Columns 4 >> /Length {data.Length} >>\nstream\n{data}\nendstream\nendobj\nstartxref\n{start}\n%%EOF");

        await using var doc = await LoadAsync(Encoding.Latin1.GetBytes(sb.ToString()), TestContext.Current.CancellationToken);

        doc.PageCount.ShouldBe(1);
        doc.Pages[1].Width.ShouldBe(200);
    }

    [Fact]
    public void PrevPointingAtItsOwnSection_Terminates()
    {
        var text = Encoding.Latin1.GetString(RawPdfBuilder.Build([Catalog, Pages, Page]));
        var xref = text[(text.LastIndexOf("startxref\n", StringComparison.Ordinal) + 10)..text.LastIndexOf('\n')];

        RunWithinSeconds(() =>
            {
                using var core = PdfDocumentCore.Parse(Encoding.Latin1.GetBytes(text.Replace("/Size 4", $"/Size 4 /Prev {xref}")));
                core.PageCount.ShouldBe(1);
            }
        );
    }

    [
        Theory,
        InlineData("[", "]"),
        InlineData("<</A ", ">>")
    ]
    public void DeeplyNestedObject_IsRejectedWithoutEndingTheProcess(string open, string close)
    {
        var deep = string.Concat(Enumerable.Repeat(open, 60_000)) + "null" + string.Concat(Enumerable.Repeat(close, 60_000));
        using var core = PdfDocumentCore.Parse(RawPdfBuilder.Build([Catalog, Pages, Page, deep]));

        core.PageCount.ShouldBe(1);
        Should.Throw<PdfException>(() => core.ResolveIndirect(4)).Message.ShouldContain("nested");
    }

    [
        Theory,
        InlineData("} ) { > ] >> BT"),
        InlineData("BT \n "),
        InlineData("<< /A ] >> BT"),
        InlineData("[ 1 2 > 3 ] TJ BT")
    ]
    public void StrayDelimitersInContent_DoNotStopTheParser(string content) =>
        RunWithinSeconds(() => ContentStreamParser.Parse(Encoding.Latin1.GetBytes(content)).ShouldContain(static o => o.Name == "BT"));

    private static void RunWithinSeconds(Action action)
    {
        var task = Task.Run(action);
        var clock = Stopwatch.StartNew();
        task.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken).ShouldBeTrue($"still running after {clock.Elapsed}");
        task.GetAwaiter().GetResult();
    }
}
