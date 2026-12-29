using Unchained.Drawing.Primitives;
using Unchained.Pdf.Content;

namespace Unchained.Pdf.Engine;

using Point = (double X, double Y);

/// <summary>
///     Cuts regions out of vector paths, so that the parts of a shape inside a region are no longer in the file.
///     All paths are in the space of the regions; a stroke is measured in user space, where its pen is round.
/// </summary>
internal sealed class PathCutter
{
    // Everything within this distance of the edge counts as outside, so that a second pass finds nothing.
    private const double Edge = 1e-3;

    private readonly IReadOnlyList<ContentRedactor.Box> _regions;
    private readonly ContentState.Values _state;
    private readonly double[]? _toUser;
    private readonly double _scale;
    private readonly int _digits;

    internal PathCutter(IReadOnlyList<ContentRedactor.Box> regions, ContentState.Values state)
    {
        _regions = regions;
        _state = state;
        var m = state.Ctm;
        _scale = Math.Sqrt(Math.Abs((m[0] * m[3]) - (m[1] * m[2])));
        _toUser = _scale > 1e-9 ? Matrix2D.Invert(m) : null;
        _digits = _toUser is null ? 0 : (int)Math.Clamp(Math.Ceiling(Math.Log10(Math.Max(Vector2D.Magnitude(m[0], m[1]), Vector2D.Magnitude(m[2], m[3])))) + 5, 0, 12);
    }

    private static ContentRedactor.Box Inset(ContentRedactor.Box r) => new(r.Left + Edge, r.Bottom + Edge, r.Right - Edge, r.Top - Edge);

    // ── Fills (§8.5.3.3) ──────────────────────────────────────────────────────────

    /// <summary>Whether filling the subpaths paints anything in a region.</summary>
    internal bool FillTouches(IReadOnlyList<VectorPath.Subpath> subpaths, bool evenOdd) => _regions.Any(region =>
        {
            var winding = 0;
            foreach (var subpath in subpaths)
            {
                if (OutlineTouches(subpath.Points, region))
                    return true;
                winding += Winding(subpath.Points, region);
            }

            return evenOdd ? winding % 2 != 0 : winding != 0;
        }
    );

    /// <summary>Whether an edge of the shape runs through a region.</summary>
    internal bool OutlineTouches(VectorPath.Subpath subpath) => _regions.Any(r => OutlineTouches(subpath.Points, r));

    private static bool OutlineTouches(List<Point> points, ContentRedactor.Box region)
    {
        for (var i = 0; i < points.Count; i++)
        {
            var (a, b) = (points[i], points[(i + 1) % points.Count]);
            if ((a.X < region.Left && b.X < region.Left) || (a.X > region.Right && b.X > region.Right) || (a.Y < region.Bottom && b.Y < region.Bottom) || (a.Y > region.Top && b.Y > region.Top))
                continue;
            if (region.Touches([a, b]))
                return true;
        }

        return false;
    }

    // How often the outline goes around the middle of the region.
    private static int Winding(List<Point> points, ContentRedactor.Box region)
    {
        var (x, y) = ((region.Left + region.Right) / 2, (region.Bottom + region.Top) / 2);
        var winding = 0;
        for (var i = 0; i < points.Count; i++)
        {
            var (a, b) = (points[i], points[(i + 1) % points.Count]);
            if (a.Y <= y == b.Y <= y)
                continue;

            if (a.X + ((y - a.Y) / (b.Y - a.Y) * (b.X - a.X)) > x)
                winding += b.Y > a.Y ? 1 : -1;
        }

        return winding;
    }

    /// <summary>The points of a subpath in user space.</summary>
    internal List<Point> ToUser(VectorPath.Subpath subpath) => _toUser is null ? [] : subpath.Points.ConvertAll(q => Round(Matrix2D.Transform(_toUser, q.X, q.Y)));

    /// <summary>The parts of a filled subpath outside all regions in user space, or null when the subpath can stay as it is.</summary>
    internal List<List<Point>>? CutFill(VectorPath.Subpath subpath)
    {
        List<List<Point>> pieces = [subpath.Points];
        var changed = false;
        foreach (var region in _regions)
        {
            var next = new List<List<Point>>();
            foreach (var piece in pieces)
            {
                if (!OutlineTouches(piece, region) && Winding(piece, region) == 0)
                {
                    next.Add(piece);
                    continue;
                }

                changed = true;
                var middle = Clip(Clip(piece, 1, 0, region.Left), -1, 0, -region.Right);
                next.Add(Clip(piece, -1, 0, -region.Left));
                next.Add(Clip(piece, 1, 0, region.Right));
                next.Add(Clip(middle, 0, -1, -region.Bottom));
                next.Add(Clip(middle, 0, 1, region.Top));
            }

            pieces = [.. next.Where(static p => p.Count > 2)];
        }

        if (!changed)
            return null;

        return _toUser is null ? [] : [.. pieces.Select(p => p.ConvertAll(q => Round(Matrix2D.Transform(_toUser, q.X, q.Y))))];
    }

    // Sutherland-Hodgman: the part of a polygon where nx * x + ny * y is at least `limit`.
    private static List<Point> Clip(List<Point> polygon, double nx, double ny, double limit)
    {
        var result = new List<Point>(polygon.Count + 4);
        for (var i = 0; i < polygon.Count; i++)
        {
            var (a, b) = (polygon[i], polygon[(i + 1) % polygon.Count]);
            var (da, db) = ((a.X * nx) + (a.Y * ny) - limit, (b.X * nx) + (b.Y * ny) - limit);
            if (da >= 0)
                result.Add(a);
            if (da >= 0 != db >= 0)
                result.Add((a.X + (da / (da - db) * (b.X - a.X)), a.Y + (da / (da - db) * (b.Y - a.Y))));
        }

        return result;
    }

    // ── Strokes (§8.4.3, §8.5.3.2) ────────────────────────────────────────────────

    /// <summary>A piece of a stroked subpath in user space. <c>Start</c> is its distance from the start of the subpath.</summary>
    internal sealed record Line(List<Point> Points, double Start);

    /// <summary>The parts of a stroked subpath that paint outside all regions, or null when the subpath can stay as it is.</summary>
    internal List<Line>? CutStroke(VectorPath.Subpath subpath)
    {
        if (_toUser is null)
            return _regions.Any(r => r.Touches(ContentRedactor.Box.Around(subpath.Points).Corners)) ? [] : null;

        // The thinnest line is one device pixel wide.
        var half = Math.Max(Math.Abs(_state.LineWidth) / 2, 0.1 / _scale);
        var reach = half * Math.Max(2, _state.MiterLimit) * Math.Max(Vector2D.Magnitude(_state.Ctm[0], _state.Ctm[2]), Vector2D.Magnitude(_state.Ctm[1], _state.Ctm[3]));
        var bounds = ContentRedactor.Box.Around(subpath.Points);
        if (!_regions.Any(r => bounds.Left - reach < r.Right && bounds.Right + reach > r.Left && bounds.Bottom - reach < r.Top && bounds.Top + reach > r.Bottom))
            return null;

        var points = new List<Point>(subpath.Points.Count);
        foreach (var p in subpath.Points)
        {
            var user = Matrix2D.Transform(_toUser, p.X, p.Y);
            if (points.Count == 0 || Vector2D.Distance(points[^1].X, points[^1].Y, user.X, user.Y) > 1e-9)
                points.Add(user);
        }

        var closed = subpath.IsClosed;
        if (points.Count == 1)
            return _regions.Any(r => Reaches(points[0], _state.LineCap == 2 ? half * Math.Sqrt(2) : half, Inset(r))) ? [] : null; // a dot
        if (closed && Vector2D.Distance(points[^1].X, points[^1].Y, points[0].X, points[0].Y) > 1e-9)
            points.Add(points[0]);

        var changed = false;
        var result = new List<Line>();
        List<Point>? current = [points[0]];
        var (start, walked) = (0.0, 0.0);
        for (var i = 1; i < points.Count; i++)
        {
            var (a, b) = (points[i - 1], points[i]);
            var length = Vector2D.Distance(a.X, a.Y, b.X, b.Y);
            var position = 0.0;
            foreach (var (from, to) in Covered(a, b, length, half))
            {
                changed = true;
                if (from > position)
                    Extend(position, from);
                Finish();
                position = Math.Max(position, to);
            }

            if (position < length)
                Extend(position, length);

            var next = i + 1 < points.Count ? points[i + 1] : closed ? points[1] : ((double, double)?)null;
            if (next is { } after && JoinTouches(a, b, after, half))
            {
                changed = true;
                Finish();
            }

            walked += length;
            continue;

            void Extend(double from, double to)
            {
                if (current is null)
                    start = walked + from;
                current ??= [At(from)];
                current.Add(At(to));
            }

            Point At(double distance) => distance <= 0 ? a : distance >= length ? b : (a.X + ((b.X - a.X) * distance / length), a.Y + ((b.Y - a.Y) * distance / length));
        }

        if (!changed)
            return null;

        // The end of a closed path goes on with its first piece.
        if (closed && current is { Count: > 1 } && result.Count > 0 && result[0].Start == 0)
        {
            current.AddRange(result[0].Points.Skip(1));
            result.RemoveAt(0);
        }

        Finish();
        return [.. result.Select(line => line with { Points = line.Points.ConvertAll(Round) })];

        void Finish()
        {
            if (current is { Count: > 1 })
                result.Add(new Line(current, start));
            current = null;
        }
    }

    // The ranges of a segment whose stroke is in a region, in order.
    private List<(double From, double To)> Covered(Point a, Point b, double length, double half)
    {
        var (dx, dy) = ((b.X - a.X) / length, (b.Y - a.Y) / length);
        var (nx, ny) = (-dy, dx);
        var middle = (a.X * nx) + (a.Y * ny);
        var along = (a.X * dx) + (a.Y * dy);
        // Round and square caps reach over the end of a piece.
        var cap = _state.LineCap == 0 ? 0 : half;
        var result = new List<(double From, double To)>();
        foreach (var region in _regions)
        {
            if (Range(Inset(region)) is not { } seen || seen.From >= length || seen.To <= 0 || Range(region) is not { } range)
                continue;

            result.Add(range);
        }

        result.Sort();
        return result;

        (double From, double To)? Range(ContentRedactor.Box region)
        {
            var quad = Clip(Clip([.. region.Corners.Select(c => Matrix2D.Transform(_toUser!, c.X, c.Y))], nx, ny, middle - half), -nx, -ny, -middle - half);
            return quad.Count == 0 ? null : (quad.Min(p => (p.X * dx) + (p.Y * dy)) - along - cap, quad.Max(p => (p.X * dx) + (p.Y * dy)) - along + cap);
        }
    }

    // A join reaches past its corner, up to the miter limit (§8.4.3.5).
    private bool JoinTouches(Point before, Point corner, Point after, double half)
    {
        var (a, b) = (Vector2D.Distance(before.X, before.Y, corner.X, corner.Y), Vector2D.Distance(corner.X, corner.Y, after.X, after.Y));
        var (ux, uy) = ((corner.X - before.X) / a, (corner.Y - before.Y) / a);
        var (vx, vy) = ((after.X - corner.X) / b, (after.Y - corner.Y) / b);
        var dot = (ux * vx) + (uy * vy);
        if (dot > 1 - 1e-9)
            return false;

        var ratio = 1 / Math.Sqrt(Math.Max(1e-12, (1 + dot) / 2));
        var reach = _state.LineJoin == 0 && ratio <= _state.MiterLimit ? ratio * half : half;
        // The outside of the turn is where a join adds something.
        var side = (ux * vy) - (uy * vx) > 0 ? -half : half;
        Point[] shape = _state.LineJoin == 1
            ? []
            :
            [
                corner, (corner.X - (uy * side), corner.Y + (ux * side)), Tip(), (corner.X - (vy * side), corner.Y + (vx * side))
            ];
        var ctm = _state.Ctm;
        return shape.Length == 0
            ? _regions.Any(r => Reaches(corner, half, Inset(r)))
            : _regions.Any(r => Inset(r).Touches([.. shape.Select(p => Matrix2D.Transform(ctm, p.X, p.Y))]));

        Point Tip()
        {
            var (mx, my) = (-(uy + vy) * side, (ux + vx) * side);
            var size = Vector2D.Magnitude(mx, my);
            return reach > half && size > 1e-12 ? (corner.X + (mx / size * reach), corner.Y + (my / size * reach)) : (corner.X - (uy * side), corner.Y + (ux * side));
        }
    }

    // Whether a circle in user space reaches the region.
    private bool Reaches(Point center, double radius, ContentRedactor.Box region)
    {
        var quad = region.Corners.Select(c => Matrix2D.Transform(_toUser!, c.X, c.Y)).ToList();
        for (var i = 0; i < 4; i++)
        {
            var (a, b) = (quad[i], quad[(i + 1) % 4]);
            var (dx, dy) = (b.X - a.X, b.Y - a.Y);
            var t = Math.Clamp((((center.X - a.X) * dx) + ((center.Y - a.Y) * dy)) / Math.Max(1e-30, (dx * dx) + (dy * dy)), 0, 1);
            if (Vector2D.Distance(center.X, center.Y, a.X + (t * dx), a.Y + (t * dy)) < radius)
                return true;
        }

        var (x, y) = Matrix2D.Transform(_state.Ctm, center.X, center.Y);
        return x > region.Left && x < region.Right && y > region.Bottom && y < region.Top;
    }

    private Point Round(Point p) => (Math.Round(p.X, _digits), Math.Round(p.Y, _digits));
}
