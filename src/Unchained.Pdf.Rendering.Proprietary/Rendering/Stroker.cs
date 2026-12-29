using Unchained.Drawing.Primitives;
using Unchained.Pdf.Content;

namespace Unchained.Pdf.Rendering.Proprietary.Rendering;

/// <summary>
///     Outlines the strokes of a path (§8.4.3, §8.5.3.2). The pen is round in user space, so the matrix may make it
///     wider in one direction. The result has to be filled with the nonzero winding rule.
/// </summary>
internal sealed class Stroker
{
    // A dash pattern far below one pixel looks like a solid line and would take forever.
    private const int MaxDashes = 100_000;

    private readonly double[] _circle;
    private readonly GraphicsState _gs;
    private readonly double _half;
    private readonly double[] _matrix;
    private readonly List<(double X, double Y)[]> _result = [];

    private Stroker(GraphicsState gs, double width, double[] matrix)
    {
        _gs = gs;
        _matrix = matrix;
        // The thinnest line is one pixel wide (§8.4.3.2).
        var scale = Math.Sqrt(Math.Abs((matrix[0] * matrix[3]) - (matrix[1] * matrix[2])));
        _half = Math.Max(Math.Abs(width), scale > 0 ? 1 / scale : 0) / 2;
        var steps = (int)Math.Clamp(Math.Ceiling(Math.PI / Math.Acos(1 - Math.Min(0.5, 0.1 / Math.Max(0.1, _half * scale)))), 8, 200);
        _circle = [.. Enumerable.Range(0, steps).Select(i => 2 * Math.PI * i / steps)];
    }

    internal static List<(double X, double Y)[]> Stroke(VectorPath path, GraphicsState gs, double width, double[] matrix)
    {
        var stroker = new Stroker(gs, width, matrix);
        foreach (var subpath in path.Subpaths)
        {
            var points = subpath.Points.Where((p, i) => i == 0 || p != subpath.Points[i - 1]).ToList();
            var isClosed = subpath.IsClosed;
            if (isClosed && points.Count > 1 && points[^1] == points[0])
                points.RemoveAt(points.Count - 1);

            if (points.Count == 1)
            {
                // A lone moveto paints nothing; a line without length is a dot when caps are round.
                if ((isClosed || subpath.Points.Count > 1) && gs.LineCap == 1)
                    stroker.AddCircle(points[0]);
            }
            else if (gs.Dashes.Sum() > 0)
                stroker.AddDashes(isClosed ? [.. points, points[0]] : points);
            else
                stroker.AddLine(points, isClosed);
        }

        return stroker._result;
    }

    private void AddDashes(List<(double X, double Y)> points)
    {
        var dashes = _gs.Dashes;
        var length = 0.0;
        for (var i = 1; i < points.Count; i++)
            length += Vector2D.Distance(points[i - 1].X, points[i - 1].Y, points[i].X, points[i].Y);
        if (length / dashes.Sum() * dashes.Length > MaxDashes)
        {
            AddLine(points, false);
            return;
        }

        var period = dashes.Sum() * (dashes.Length % 2 == 0 ? 1 : 2);
        var phase = ((_gs.DashPhase % period) + period) % period;
        var index = 0;
        while (phase >= dashes[index % dashes.Length] && index < 2 * dashes.Length)
            phase -= dashes[index++ % dashes.Length];

        var remaining = dashes[index % dashes.Length] - phase;
        var current = new List<(double X, double Y)> { points[0] };
        for (var i = 1; i < points.Count; i++)
        {
            var (from, to) = (points[i - 1], points[i]);
            var segment = Vector2D.Distance(from.X, from.Y, to.X, to.Y);
            var done = 0.0;
            while (segment - done > remaining)
            {
                // A dash without length still has a direction, which its caps need.
                done += Math.Max(remaining, segment * 1e-6);
                var point = (from.X + ((to.X - from.X) * done / segment), from.Y + ((to.Y - from.Y) * done / segment));
                if (index % 2 == 0)
                {
                    current.Add(point);
                    AddLine(current, false);
                }

                current = [point];
                remaining = dashes[++index % dashes.Length];
            }

            remaining -= segment - done;
            current.Add(to);
        }

        if (index % 2 == 0 && current.Count > 1)
            AddLine(current, false);
    }

    private void AddLine(List<(double X, double Y)> points, bool isClosed)
    {
        var count = isClosed ? points.Count : points.Count - 1;
        for (var i = 0; i < count; i++)
        {
            var (a, b) = (points[i], points[(i + 1) % points.Count]);
            var direction = Direction(a, b);
            var (nx, ny) = (-direction.Y * _half, direction.X * _half);
            // Projecting square caps make the first and the last segment longer.
            if (_gs.LineCap == 2 && !isClosed)
            {
                if (i == 0)
                    a = (a.X - (direction.X * _half), a.Y - (direction.Y * _half));
                if (i == count - 1)
                    b = (b.X + (direction.X * _half), b.Y + (direction.Y * _half));
            }

            Add([(a.X + nx, a.Y + ny), (b.X + nx, b.Y + ny), (b.X - nx, b.Y - ny), (a.X - nx, a.Y - ny)]);
            if (i > 0 || isClosed)
                AddJoin(Direction(points[(i + points.Count - 1) % points.Count], points[i]), points[i], direction);
        }

        if (_gs.LineCap != 1 || isClosed)
            return;

        AddCircle(points[0]);
        AddCircle(points[^1]);
    }

    private void AddJoin((double X, double Y) before, (double X, double Y) point, (double X, double Y) after)
    {
        var cross = (before.X * after.Y) - (before.Y * after.X);
        var dot = (before.X * after.X) + (before.Y * after.Y);
        if (Math.Abs(cross) < 1e-9 && dot > 0)
            return;

        if (_gs.LineJoin == 1)
        {
            AddCircle(point);
            return;
        }

        // The gap is on the outside of the turn.
        var side = cross > 0 ? -_half : _half;
        var a = (X: point.X - (before.Y * side), Y: point.Y + (before.X * side));
        var b = (X: point.X - (after.Y * side), Y: point.Y + (after.X * side));
        // 1 / sin(angle / 2) of the angle between the segments (§8.4.3.5).
        var ratio = 1 / Math.Sqrt(Math.Max(1e-12, (1 + dot) / 2));
        if (_gs.LineJoin == 0 && ratio <= _gs.MiterLimit)
        {
            var (mx, my) = (((a.X + b.X) / 2) - point.X, ((a.Y + b.Y) / 2) - point.Y);
            var tip = _half * ratio / Math.Max(1e-12, Vector2D.Magnitude(mx, my));
            Add([point, a, (point.X + (mx * tip), point.Y + (my * tip)), b]);
        }
        else
            Add([point, a, b]);
    }

    private void AddCircle((double X, double Y) center) => Add([.. _circle.Select(a => (center.X + (_half * Math.Cos(a)), center.Y + (_half * Math.Sin(a))))]);

    // All pieces turn the same way, so that overlapping pieces do not cancel out.
    private void Add((double X, double Y)[] polygon)
    {
        var area = 0.0;
        for (var i = 0; i < polygon.Length; i++)
            polygon[i] = Matrix2D.Transform(_matrix, polygon[i].X, polygon[i].Y);
        for (var i = 0; i < polygon.Length; i++)
        {
            var (a, b) = (polygon[i], polygon[(i + 1) % polygon.Length]);
            area += (a.X * b.Y) - (b.X * a.Y);
        }

        if (area < 0)
            Array.Reverse(polygon);
        _result.Add(polygon);
    }

    private static (double X, double Y) Direction((double X, double Y) a, (double X, double Y) b)
    {
        var length = Vector2D.Distance(a.X, a.Y, b.X, b.Y);
        return ((b.X - a.X) / length, (b.Y - a.Y) / length);
    }
}
