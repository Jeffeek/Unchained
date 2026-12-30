using Unchained.Drawing.Primitives.Extensions;
using Unchained.Pdf.Core;
using Unchained.Pdf.Document;
using Unchained.Pdf.Engine.PageResources;
using Unchained.Pdf.Models;

namespace Unchained.Pdf.Content;

/// <summary>
///     Decodes mesh shadings (ISO 32000-1 §8.7.4.5.5–.8) into a flat list of Gouraud-shaded triangles:
///     type 4 (free-form triangles), type 5 (lattice) and types 6 and 7 (Coons and tensor-product patches).
/// </summary>
internal static class MeshShadingDecoder
{
    // The boundary of a tensor-product patch in stream order, as (row, column) of the control point grid (§8.7.4.5.8).
    private static readonly (int I, int J)[] PatchOrder =
        [(0, 0), (0, 1), (0, 2), (0, 3), (1, 3), (2, 3), (3, 3), (3, 2), (3, 1), (3, 0), (2, 0), (1, 0), (1, 1), (1, 2), (2, 2), (2, 1)];

    /// <param name="stream">The shading.</param>
    /// <param name="core">Resolves references.</param>
    /// <param name="shadingType">4 to 7.</param>
    /// <param name="space">The colour space; null when it follows from the number of components.</param>
    /// <param name="cmyk">Replaces the plain DeviceCMYK conversion.</param>
    /// <param name="divisions">How finely patches, and triangles coloured by a function, are divided in both directions.</param>
    internal static List<ShadingTriangle> Decode(
        PdfStream stream,
        PdfDocumentCore core,
        int shadingType,
        ColorSpaceInfo? space = null,
        Func<double, double, double, double, (double R, double G, double B)>? cmyk = null,
        int divisions = 1
    )
    {
        var dict = stream.Dictionary;
        var bitsPerCoordinate = core.ResolveAny(dict[PdfName.BitsPerCoordinate]).ReadInt();
        var bitsPerComponent = core.ResolveAny(dict[PdfName.BitsPerComponent]).ReadInt();
        var decode = core.ResolveAny(dict[PdfName.Decode]).ReadDoubleArray();
        if (bitsPerCoordinate is < 1 or > 32 || bitsPerComponent is < 1 or > 16 || decode is null || decode.Length < 6)
            return [];

        var function = PdfFunction.Build(dict[PdfName.Function], core);
        // With a function there is one parameter, otherwise as many components as /Decode describes.
        var components = function is not null ? 1 : (decode.Length - 4) / 2;
        space ??= components switch { 1 => ColorSpaceInfo.Device(PdfConstants.DeviceGray), >= 4 => ColorSpaceInfo.Device(PdfConstants.DeviceCmyk), _ => ColorSpaceInfo.Device(PdfConstants.DeviceRgb) };
        ReadOnlyMemory<byte> data;
        try
        {
            data = core.DecodeStream(stream);
        }
        catch (Exception e) when (e is PdfException or NotSupportedException or InvalidOperationException)
        {
            return [];
        }

        var mesh = new Mesh(
            new BitCursor(data),
            bitsPerCoordinate,
            bitsPerComponent,
            shadingType == 5 ? 0 : core.ResolveAny(dict[PdfName.BitsPerFlag]).ReadInt(),
            decode,
            components,
            values => space.ToRgb(function is null ? values : function.Eval(values), null, cmyk),
            shadingType >= 6 || function is not null ? divisions : 1
        );
        switch (shadingType)
        {
            case 4:
                mesh.ReadTriangles();
            break;
            case 5:
                mesh.ReadLattice(core.ResolveAny(dict[PdfName.VerticesPerRow]).ReadInt());
            break;
            case 6 or 7:
                mesh.ReadPatches(shadingType == 6 ? 12 : 16);
            break;
        }

        return mesh.Triangles;
    }

    private sealed record Vertex(double X, double Y, double[] Color);

    private sealed class Mesh(
        BitCursor cursor,
        int bitsPerCoordinate,
        int bitsPerComponent,
        int bitsPerFlag,
        IReadOnlyList<double> decode,
        int components,
        Func<double[], (byte R, byte G, byte B)> toRgb,
        int divisions
    )
    {
        internal List<ShadingTriangle> Triangles { get; } = [];

        // A flag above 0 continues at side bc (1) or ac (2) of the last triangle (§8.7.4.5.5, Table 84).
        internal void ReadTriangles()
        {
            Vertex? a = null, b = null, c = null;
            while (ReadVertex(out var flag) is { } vertex)
            {
                switch (flag)
                {
                    case 1 or 2 when c is not null:
                        (a, b, c) = (flag == 1 ? b : a, c, vertex);
                    break;
                    case 0:
                        (a, b, c) = (vertex, ReadVertex(out _), ReadVertex(out _));
                    break;
                    default:
                        continue;
                }

                // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
                if (a is null || b is null || c is null)
                    return;

                AddTriangle(a, b, c);
            }
        }

        internal void ReadLattice(int columns)
        {
            if (columns < 2)
                return;

            Vertex[]? last = null;
            while (true)
            {
                var row = new Vertex[columns];
                for (var i = 0; i < columns; i++)
                {
                    if (ReadVertex(out _) is not { } vertex)
                        return;

                    row[i] = vertex;
                }

                for (var i = 0; last is not null && i + 1 < columns; i++)
                {
                    AddTriangle(last[i], last[i + 1], row[i]);
                    AddTriangle(last[i + 1], row[i + 1], row[i]);
                }

                last = row;
            }
        }

        // A flag above 0 takes one side of the last patch with its two colours (§8.7.4.5.7, Table 85).
        internal void ReadPatches(int pointCount)
        {
            var points = new (double X, double Y)[16];
            var colors = new double[4][];
            var hasLast = false;
            while (cursor.HasBits(bitsPerFlag))
            {
                var flag = (int)cursor.Read(bitsPerFlag) & 3;
                if (flag > 0)
                {
                    if (!hasLast)
                        return;

                    var side = 3 * flag;
                    (points[0], points[1], points[2], points[3]) = (points[side], points[side + 1], points[side + 2], points[(side + 3) % 12]);
                    (colors[0], colors[1]) = (colors[flag], colors[(flag + 1) % 4]);
                }

                var firstPoint = flag > 0 ? 4 : 0;
                var firstColor = flag > 0 ? 2 : 0;
                if (!cursor.HasBits(((pointCount - firstPoint) * 2 * bitsPerCoordinate) + ((4 - firstColor) * components * bitsPerComponent)))
                    return;

                for (var i = firstPoint; i < pointCount; i++)
                    points[i] = ReadPoint();
                for (var i = firstColor; i < 4; i++)
                    colors[i] = ReadColor();
                cursor.AlignToByte();
                hasLast = true;
                AddPatch(points, colors, pointCount == 16);
            }
        }

        private void AddPatch(IReadOnlyList<(double X, double Y)> points, IReadOnlyList<double[]> colors, bool isTensor)
        {
            var x = new double[4, 4];
            var y = new double[4, 4];
            for (var i = 0; i < (isTensor ? 16 : 12); i++)
                (x[PatchOrder[i].I, PatchOrder[i].J], y[PatchOrder[i].I, PatchOrder[i].J]) = points[i];
            if (!isTensor)
            {
                AddInnerPoints(x);
                AddInnerPoints(y);
            }

            var grid = new Vertex[divisions + 1, divisions + 1];
            for (var i = 0; i <= divisions; i++)
            {
                for (var j = 0; j <= divisions; j++)
                {
                    var (u, v) = ((double)i / divisions, (double)j / divisions);
                    var color = new double[components];
                    for (var k = 0; k < components; k++)
                        color[k] = ((1 - u) * (((1 - v) * colors[0][k]) + (v * colors[1][k]))) + (u * (((1 - v) * colors[3][k]) + (v * colors[2][k])));
                    grid[i, j] = new Vertex(Evaluate(x, u, v), Evaluate(y, u, v), color);
                }
            }

            for (var i = 0; i < divisions; i++)
            {
                for (var j = 0; j < divisions; j++)
                {
                    AddFlat(grid[i, j], grid[i, j + 1], grid[i + 1, j + 1]);
                    AddFlat(grid[i, j], grid[i + 1, j + 1], grid[i + 1, j]);
                }
            }
        }

        // The inner points that make a tensor-product patch equal to the Coons patch (§8.7.4.5.8).
        private static void AddInnerPoints(double[,] p)
        {
            p[1, 1] = ((-4 * p[0, 0]) + (6 * (p[0, 1] + p[1, 0])) - (2 * (p[0, 3] + p[3, 0])) + (3 * (p[3, 1] + p[1, 3])) - p[3, 3]) / 9;
            p[1, 2] = ((-4 * p[0, 3]) + (6 * (p[0, 2] + p[1, 3])) - (2 * (p[0, 0] + p[3, 3])) + (3 * (p[3, 2] + p[1, 0])) - p[3, 0]) / 9;
            p[2, 1] = ((-4 * p[3, 0]) + (6 * (p[3, 1] + p[2, 0])) - (2 * (p[3, 3] + p[0, 0])) + (3 * (p[0, 1] + p[2, 3])) - p[0, 3]) / 9;
            p[2, 2] = ((-4 * p[3, 3]) + (6 * (p[3, 2] + p[2, 3])) - (2 * (p[3, 0] + p[0, 3])) + (3 * (p[0, 2] + p[2, 0])) - p[0, 0]) / 9;
        }

        private static double Evaluate(double[,] p, double u, double v)
        {
            Span<double> bu = [(1 - u) * (1 - u) * (1 - u), 3 * u * (1 - u) * (1 - u), 3 * u * u * (1 - u), u * u * u];
            Span<double> bv = [(1 - v) * (1 - v) * (1 - v), 3 * v * (1 - v) * (1 - v), 3 * v * v * (1 - v), v * v * v];
            var sum = 0.0;
            for (var i = 0; i < 4; i++)
            {
                for (var j = 0; j < 4; j++)
                    sum += p[i, j] * bu[i] * bv[j];
            }

            return sum;
        }

        // The parameter of a function varies evenly over the triangle, but the colours need not.
        private void AddTriangle(Vertex a, Vertex b, Vertex c)
        {
            for (var i = 0; i < divisions; i++)
            {
                for (var j = 0; i + j < divisions; j++)
                {
                    AddFlat(At(i, j), At(i + 1, j), At(i, j + 1));
                    if (i + j + 1 < divisions)
                        AddFlat(At(i + 1, j), At(i + 1, j + 1), At(i, j + 1));
                }
            }

            return;

            Vertex At(int i, int j)
            {
                var (u, v) = ((double)i / divisions, (double)j / divisions);
                return new Vertex(Mix(a.X, b.X, c.X), Mix(a.Y, b.Y, c.Y), [.. a.Color.Select((_, k) => Mix(a.Color[k], b.Color[k], c.Color[k]))]);

                double Mix(double first, double second, double third) => ((1 - u - v) * first) + (u * second) + (v * third);
            }
        }

        private void AddFlat(Vertex a, Vertex b, Vertex c)
        {
            var (ra, ga, ba) = toRgb(a.Color);
            var (rb, gb, bb) = toRgb(b.Color);
            var (rc, gc, bc) = toRgb(c.Color);
            // ReSharper disable BadListLineBreaks
            Triangles.Add(new ShadingTriangle(a.X, a.Y, ra, ga, ba, b.X, b.Y, rb, gb, bb, c.X, c.Y, rc, gc, bc));
            // ReSharper restore BadListLineBreaks
        }

        // Every vertex takes a whole number of bytes. Null at the end of the data.
        private Vertex? ReadVertex(out int flag)
        {
            flag = 0;
            if (!cursor.HasBits(bitsPerFlag + (2 * bitsPerCoordinate) + (components * bitsPerComponent)))
                return null;

            flag = (int)cursor.Read(bitsPerFlag) & 3;
            var (x, y) = ReadPoint();
            var color = ReadColor();
            cursor.AlignToByte();
            return new Vertex(x, y, color);
        }

        private (double X, double Y) ReadPoint() => (ReadValue(bitsPerCoordinate, 0), ReadValue(bitsPerCoordinate, 1));

        private double[] ReadColor()
        {
            var color = new double[components];
            for (var i = 0; i < components; i++)
                color[i] = ReadValue(bitsPerComponent, i + 2);
            return color;
        }

        private double ReadValue(int bits, int index) =>
            decode[2 * index] + (cursor.Read(bits) / (double)((1UL << bits) - 1) * (decode[(2 * index) + 1] - decode[2 * index]));
    }

    // MSB-first bit cursor over a byte span.
    internal sealed class BitCursor(ReadOnlyMemory<byte> data)
    {
        private int _bit;

        public bool HasBits(int n) => _bit + n <= data.Length * 8;

        public ulong Read(int count)
        {
            ulong v = 0;
            for (var i = 0; i < count; i++)
            {
                var byteIdx = _bit >> 3;
                var bit = byteIdx < data.Length ? data.Span[byteIdx].BitMsbFirst(_bit) : 0;
                v = (v << 1) | (uint)bit;
                _bit++;
            }

            return v;
        }

        public void AlignToByte() => _bit = (_bit + 7) & ~7;
    }
}
