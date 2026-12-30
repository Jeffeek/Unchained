using Shouldly;
using Unchained.Pdf.Models;
using Unchained.Pdf.Tests.Shared;
using Unchained.Drawing.Primitives;
using Unchained.Pdf.Core;
using Unchained.Pdf.Engine.PageResources;
using Xunit;

namespace Unchained.Pdf.Tests.IntegrationTests.FormatConversion;

public sealed class SvgToPdfTests : PdfTestBase
{
    private const string SimpleSvg = """
                                     <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 200 100">
                                       <rect x="10" y="10" width="80" height="60" fill="#3399ff" stroke="black" stroke-width="2"/>
                                       <circle cx="150" cy="50" r="30" fill="red"/>
                                       <text x="20" y="90" font-size="14">Hello SVG</text>
                                     </svg>
                                     """;

    private const string PathSvg = """
                                   <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100">
                                     <path d="M 10 10 L 90 10 L 90 90 L 10 90 Z" fill="none" stroke="black"/>
                                     <path d="M 50 10 C 90 10 90 90 50 90 C 10 90 10 10 50 10 Z" fill="#ccffcc"/>
                                   </svg>
                                   """;

    [Fact]
    public async Task LoadFromSvg_SimpleShapes_ProducesOnePage()
    {
        await using var doc = await Processor.LoadFromSvgAsync(SimpleSvg, cancellationToken: TestContext.Current.CancellationToken);
        doc.PageCount.ShouldBe(1);
        doc.Pages[1].Width.ShouldBeGreaterThan(0);
        doc.Pages[1].Height.ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task LoadFromSvg_WithPaths_ProducesValidPdf()
    {
        await using var doc = await Processor.LoadFromSvgAsync(PathSvg, cancellationToken: TestContext.Current.CancellationToken);
        doc.PageCount.ShouldBe(1);
    }

    [Fact]
    public async Task LoadFromSvg_FitToPage_PageMatchesOptions()
    {
        var opts = new SvgLoadOptions(400f, 300f);
        await using var doc = await Processor.LoadFromSvgAsync(SimpleSvg, opts, TestContext.Current.CancellationToken);
        doc.Pages[1].Width.ShouldBe(400, 1.0);
        doc.Pages[1].Height.ShouldBe(300, 1.0);
    }

    [Fact]
    public async Task LoadFromSvg_NoViewBox_FallsBackToDimensions()
    {
        const string svg = """
                           <svg xmlns="http://www.w3.org/2000/svg" width="300" height="200">
                             <rect x="0" y="0" width="300" height="200" fill="lightblue"/>
                           </svg>
                           """;
        await using var doc = await Processor.LoadFromSvgAsync(svg, cancellationToken: TestContext.Current.CancellationToken);
        doc.PageCount.ShouldBe(1);
    }

    [Fact]
    public async Task LoadFromSvg_GroupWithTransform_ProducesValidPdf()
    {
        const string svg = """
                           <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100">
                             <g transform="translate(10,10)">
                               <rect width="50" height="50" fill="green"/>
                             </g>
                           </svg>
                           """;
        await using var doc = await Processor.LoadFromSvgAsync(svg, cancellationToken: TestContext.Current.CancellationToken);
        doc.PageCount.ShouldBe(1);
    }

    [Fact]
    public async Task LoadFromSvg_RoundTrip_PreservesPageCount()
    {
        await using var doc = await Processor.LoadFromSvgAsync(SimpleSvg, cancellationToken: TestContext.Current.CancellationToken);
        await using var reloaded = await SaveAndReloadAsync(doc, TestContext.Current.CancellationToken);
        reloaded.PageCount.ShouldBe(doc.PageCount);
    }

    [Fact]
    public async Task LoadFromSvg_Ellipse_ProducesValidPdf()
    {
        const string svg = """
                           <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100">
                             <ellipse cx="50" cy="50" rx="40" ry="25" fill="purple"/>
                           </svg>
                           """;
        await using var doc = await Processor.LoadFromSvgAsync(svg, cancellationToken: TestContext.Current.CancellationToken);
        doc.PageCount.ShouldBe(1);
    }

    [
        Theory,
        InlineData("scale(2)", 20, 40),
        InlineData("scale(2 3)", 20, 60),
        InlineData("scale(2,3)", 20, 60),
        InlineData("rotate(90)", -20, 10),
        InlineData("rotate(90 10 10)", 0, 10),
        InlineData("skewX(45)", 30, 20),
        InlineData("skewY(45)", 10, 30),
        InlineData("translate(5) scale(2)", 25, 40),
        InlineData("scale(2), translate(5,1)", 30, 42),
        InlineData("translate( -1.5e1 , 2 )", -5, 22),
        InlineData("matrix(1 0 0 1 3 4)", 13, 24),
        InlineData("nonsense(3)", 10, 20)
    ]
    public async Task Svg_TransformsApplyToGroupsAndShapes(string transform, double x, double y)
    {
        foreach (var svg in (string[])[$"<g transform='{transform}'><line x1='10' y1='20' x2='0' y2='0' stroke='red'/></g>", $"<line transform='{transform}' x1='10' y1='20' x2='0' y2='0' stroke='red'/>"])
        {
            await using var doc = await Processor.LoadFromSvgAsync($"<svg xmlns='http://www.w3.org/2000/svg' width='200' height='100'>{svg}</svg>", cancellationToken: TestContext.Current.CancellationToken);
            double[] matrix = [1, 0, 0, 1, 0, 0];
            var operators = doc.Pages[1].GetContentOperators().SkipWhile(static o => o.Name != "cm").Skip(1); // the page's own transform
            foreach (var op in operators.TakeWhile(static o => o.Name != "l"))
            {
                var n = op.Operands.Select(static o => o.ReadIntOrReal()).ToArray();
                if (op.Name == "cm")
                    matrix = Matrix2D.Multiply(n, matrix);
                if (op.Name != "m")
                    continue;
                var (px, py) = Matrix2D.Transform(matrix, n[0], n[1]);
                px.ShouldBe(x, 0.01);
                py.ShouldBe(y, 0.01);
            }
        }
    }
}
