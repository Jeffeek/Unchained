using System.Runtime.InteropServices;

namespace Unchained.Pdf.Rendering.Proprietary.Rendering;

/// <summary>
///     Turns polygons in device space into a coverage mask. Every pixel row is sampled at sixteen heights, and between
///     the edges at such a height the coverage is exact, so overlaps follow the winding rule precisely (§8.5.3.3).
/// </summary>
internal static class Rasterizer
{
    private const int SubRows = 16;

    /// <summary>The polygons are closed implicitly. Only the part inside the bounds of <paramref name="limit" /> is made.</summary>
    internal static Mask Fill(List<(double X, double Y)[]> polygons, bool evenOdd, Mask limit)
    {
        var (minX, minY, maxX, maxY) = (double.MaxValue, double.MaxValue, double.MinValue, double.MinValue);
        foreach (var polygon in polygons)
        {
            foreach (var (x, y) in polygon)
            {
                // Coordinates out of all proportion cannot be drawn in a meaningful way.
                if (!(Math.Abs(x) < 1e9 && Math.Abs(y) < 1e9))
                    return Mask.Empty;

                (minX, minY, maxX, maxY) = (Math.Min(minX, x), Math.Min(minY, y), Math.Max(maxX, x), Math.Max(maxY, y));
            }
        }

        if (minX > maxX)
            return Mask.Empty;

        var bounds = limit.Bounds(new Mask((int)Math.Floor(minX), (int)Math.Floor(minY), (int)Math.Ceiling(maxX), (int)Math.Ceiling(maxY)));
        if (bounds.IsEmpty)
            return bounds;

        var edges = CollectEdges(polygons, bounds);
        var coverage = new byte[bounds.Width * bounds.Height];
        var active = new List<Edge>();
        var next = 0;
        // The change of coverage from one pixel to the next.
        var delta = new float[bounds.Width + 2];
        for (var row = 0; row < bounds.Height; row++)
        {
            var isTouched = false;
            for (var sub = row * SubRows; sub < (row + 1) * SubRows; sub++)
            {
                _ = active.RemoveAll(e => e.End <= sub);
                var known = active.Count;
                for (; next < edges.Length && edges[next].Start <= sub; next++)
                    active.Add(edges[next]);
                // Many new edges at once would be slow to insert one by one.
                if (active.Count - known > 16)
                    active.Sort((a, b) => (a.Origin + (sub * a.Slope)).CompareTo(b.Origin + (sub * b.Slope)));
                if (active.Count == 0)
                    continue;

                isTouched = true;
                SortByPosition(active, sub);
                AddSpans(active, evenOdd, bounds.Width, delta);
            }

            if (!isTouched)
                continue;

            var sum = 0f;
            for (var x = 0; x < bounds.Width; x++)
            {
                sum += delta[x];
                coverage[(row * bounds.Width) + x] = (byte)Math.Clamp((sum * 255) + 0.5f, 0, 255);
            }

            Array.Clear(delta);
        }

        return bounds with { Coverage = coverage };
    }

    private static Edge[] CollectEdges(List<(double X, double Y)[]> polygons, Mask bounds)
    {
        var edges = new List<Edge>();
        foreach (var polygon in polygons)
        {
            // What lies completely to one side cannot change the coverage.
            if (Array.TrueForAll(polygon, p => p.X <= bounds.Left) || Array.TrueForAll(polygon, p => p.X >= bounds.Right))
                continue;

            var from = polygon[^1];
            foreach (var to in polygon)
            {
                var (top, bottom) = from.Y < to.Y ? (from, to) : (to, from);
                var start = (int)Math.Max(0, Math.Ceiling(((top.Y - bounds.Top) * SubRows) - 0.5));
                var end = (int)Math.Min(bounds.Height * SubRows, Math.Ceiling(((bottom.Y - bounds.Top) * SubRows) - 0.5));
                if (start < end)
                {
                    var slope = (bottom.X - top.X) / (bottom.Y - top.Y) / SubRows;
                    var x = top.X - bounds.Left + ((((start + 0.5) / SubRows) + bounds.Top - top.Y) * slope * SubRows);
                    edges.Add(new Edge(start, end, x - (start * slope), slope, from.Y < to.Y ? 1 : -1));
                }

                from = to;
            }
        }

        return [.. edges.OrderBy(static e => e.Start)];
    }

    // The order hardly changes between two heights, so insertion sort is the fastest.
    private static void SortByPosition(List<Edge> active, int sub)
    {
        var edges = CollectionsMarshal.AsSpan(active);
        for (var i = 0; i < edges.Length; i++)
        {
            edges[i].X = edges[i].Origin + (sub * edges[i].Slope);
            var edge = edges[i];
            var j = i;
            for (; j > 0 && edges[j - 1].X > edge.X; j--)
                edges[j] = edges[j - 1];
            edges[j] = edge;
        }
    }

    private static void AddSpans(List<Edge> active, bool evenOdd, int width, IList<float> delta)
    {
        var winding = 0;
        foreach (ref readonly var edge in CollectionsMarshal.AsSpan(active))
        {
            var wasInside = evenOdd ? (winding & 1) != 0 : winding != 0;
            winding += edge.Direction;
            var isInside = evenOdd ? (winding & 1) != 0 : winding != 0;
            if (wasInside == isInside)
                continue;

            var x = (float)Math.Clamp(edge.X, 0, width);
            var column = (int)x;
            var weight = isInside ? 1f / SubRows : -1f / SubRows;
            delta[column] += weight * (column + 1 - x);
            delta[column + 1] += weight * (x - column);
        }
    }

    private struct Edge(int start, int end, double origin, double slope, int direction)
    {
        internal readonly int Start = start;
        internal readonly int End = end;
        internal readonly double Origin = origin;
        internal readonly double Slope = slope;
        internal readonly int Direction = direction;
        internal double X;
    }
}
